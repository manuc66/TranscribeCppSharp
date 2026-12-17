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
public sealed class AudioWaveformProvider : IAudioWaveformProvider
{
    /// <inheritdoc/>
    public Task<AudioWaveform> LoadAsync(string audioPath, CancellationToken cancellationToken)
        => Task.Run(
            () => AudioWaveform.Build(audioPath, cancellationToken: cancellationToken),
            cancellationToken);
}
