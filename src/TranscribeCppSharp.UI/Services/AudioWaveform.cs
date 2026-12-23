using TranscribeCppSharp.Audio;

namespace TranscribeCppSharp.UI.Services;

/// <summary>
/// Mono peak amplitudes for the review waveform, plus the duration the existing
/// decoder reported. Peaks are the largest absolute sample in each bucket, in
/// the range 0..1; the control draws them, and the duration is what maps a click
/// on the control to a seek time.
/// </summary>
/// <param name="Peaks">One peak per bucket, or empty when there is no audio.</param>
/// <param name="Duration">The decoded audio's length.</param>
public sealed record AudioWaveform(IReadOnlyList<float> Peaks, TimeSpan Duration)
{
    public static AudioWaveform Empty { get; } = new([], TimeSpan.Zero);

    /// <summary>How many buckets the default provider builds.</summary>
    public const int DefaultBucketCount = 1000;

    private const int SampleRate = 16000;

    /// <summary>
    /// Builds the waveform from <paramref name="audioPath"/> using the same
    /// <see cref="AudioLoader"/> the transcription uses: a 16 kHz mono WAV is
    /// read directly, anything else is decoded by ffmpeg. No second decoder is
    /// introduced.
    /// </summary>
    public static AudioWaveform Build(
        string audioPath,
        int bucketCount = DefaultBucketCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audioPath);
        if (bucketCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bucketCount), bucketCount, "The bucket count must be positive.");
        }

        var file = new FileInfo(audioPath);
        if (!file.Exists)
        {
            throw new AudioLoadException($"the audio file is no longer there: {audioPath}");
        }

        if (file.Length == 0)
        {
            throw new AudioLoadException("the audio file is empty.");
        }

        using PcmSource source = AudioLoader.Open(audioPath);
        return BuildFromSource(source, bucketCount, cancellationToken);
    }

    /// <summary>Builds the waveform from an already opened PCM source.</summary>
    internal static AudioWaveform BuildFromSource(
        PcmSource source,
        int bucketCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (bucketCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bucketCount), bucketCount, "The bucket count must be positive.");
        }

        long length = source.LengthSamples;
        if (length <= 0)
        {
            return Empty;
        }

        var peaks = new float[bucketCount];
        var buffer = new float[Math.Min(65536, (int)Math.Min(length, 65536))];
        long index = 0;

        while (index < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int wanted = (int)Math.Min(buffer.Length, length - index);
            int read = source.ReadWindow(index, buffer.AsSpan(0, wanted));
            if (read <= 0)
            {
                break;
            }

            for (int i = 0; i < read; i++)
            {
                long sampleIndex = index + i;
                int bucket = (int)(sampleIndex * bucketCount / length);
                if (bucket >= bucketCount)
                {
                    bucket = bucketCount - 1;
                }

                float amplitude = Math.Abs(buffer[i]);
                if (amplitude > 1f)
                {
                    amplitude = 1f;
                }

                if (amplitude > peaks[bucket])
                {
                    peaks[bucket] = amplitude;
                }
            }

            index += read;
        }

        return new AudioWaveform(peaks, TimeSpan.FromSeconds(length / (double)SampleRate));
    }
}

/// <summary>Loads a review waveform without blocking the UI.</summary>
public interface IAudioWaveformProvider
{
    /// <summary>
    /// Builds the waveform for <paramref name="audioPath"/>; the task is
    /// cancelled when a new result replaces the current one.
    /// </summary>
    Task<AudioWaveform> LoadAsync(string audioPath, CancellationToken cancellationToken);
}

/// <summary>The default provider: runs <see cref="AudioWaveform.Build"/> off the UI thread.</summary>
/// <remarks>
/// The decoded peaks are kept in a small bounded in-memory cache keyed by the
/// audio file's full path, length and last-write time. Reopening a history entry
/// or rebuilding the review list for the same file therefore does not decode the
/// whole file again; a changed or replaced file misses the cache and is rebuilt.
/// Only peaks (a few kilobytes) are held, never the decoded audio.
/// </remarks>
public sealed class AudioWaveformProvider : IAudioWaveformProvider
{
    private const int DefaultCapacity = 4;

    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);
    private long _useCounter;
    private int _buildCount;

    /// <summary>Creates a provider with the default cache capacity.</summary>
    public AudioWaveformProvider()
        : this(DefaultCapacity)
    {
    }

    /// <summary>Creates a provider with a specific cache capacity; tests use a small one.</summary>
    internal AudioWaveformProvider(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    /// <summary>How many waveforms were actually decoded, for tests.</summary>
    internal int BuildCount => Volatile.Read(ref _buildCount);

    /// <inheritdoc/>
    public Task<AudioWaveform> LoadAsync(string audioPath, CancellationToken cancellationToken)
        => Task.Run(() => Load(audioPath, cancellationToken), cancellationToken);

    private AudioWaveform Load(string audioPath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(audioPath);
        string fullPath = Path.GetFullPath(audioPath);
        var file = new FileInfo(fullPath);
        if (!file.Exists || file.Length == 0)
        {
            // Let Build produce the documented AudioLoadException message.
            return AudioWaveform.Build(fullPath, cancellationToken: cancellationToken);
        }

        string fingerprint = $"{file.Length}:{file.LastWriteTimeUtc.Ticks}";
        lock (_gate)
        {
            if (_entries.TryGetValue(fullPath, out CacheEntry? cached)
                && cached.Fingerprint == fingerprint)
            {
                cached.LastUsed = ++_useCounter;
                return cached.Waveform;
            }
        }

        AudioWaveform waveform = AudioWaveform.Build(fullPath, cancellationToken: cancellationToken);
        Interlocked.Increment(ref _buildCount);
        lock (_gate)
        {
            _entries[fullPath] = new CacheEntry(waveform, fingerprint, ++_useCounter);
            if (_entries.Count > _capacity)
            {
                string oldest = _entries.MinBy(pair => pair.Value.LastUsed).Key;
                _entries.Remove(oldest);
            }
        }

        return waveform;
    }

    private sealed class CacheEntry(AudioWaveform waveform, string fingerprint, long lastUsed)
    {
        public AudioWaveform Waveform { get; } = waveform;

        public string Fingerprint { get; } = fingerprint;

        public long LastUsed { get; set; } = lastUsed;
    }
}
