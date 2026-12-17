using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.UI.Services;

namespace TranscribeCppSharp.UI.ViewModels;

public partial class TranscriptionViewModel
{
    private readonly IAudioWaveformProvider _waveformProvider;

    private CancellationTokenSource? _waveformCancellation;

    /// <summary>The precomputed waveform peaks, or null while none is loaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSeekWaveform))]
    private IReadOnlyList<float>? _waveformPeaks;

    /// <summary>The audio's length, when the waveform was built from it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSeekWaveform))]
    [NotifyPropertyChangedFor(nameof(PlaybackPositionText))]
    private TimeSpan _waveformDuration;

    /// <summary>
    /// The media-timeline position the player reported for the current
    /// playback. It comes from ffplay's status clock, not from an audio probe.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaybackPositionText))]
    private TimeSpan _playbackPosition;

    /// <summary>Why no waveform is shown, or empty while it is available/loading.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWaveformStatus))]
    private string _waveformStatus = string.Empty;

    /// <summary>Whether the player reports a playback lifecycle and is playing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStopPlayback))]
    private bool _isAudioPlaying;

    /// <summary>Whether clicking the waveform has a duration to seek within.</summary>
    public bool CanSeekWaveform => WaveformPeaks is { Count: > 0 } && WaveformDuration > TimeSpan.Zero;

    /// <summary>Whether the waveform area has something to say about availability.</summary>
    public bool HasWaveformStatus => WaveformStatus.Length > 0;

    /// <summary>Whether the Stop control has a player lifecycle to act on.</summary>
    public bool CanStopPlayback => IsAudioPlaying;

    /// <summary>Position and total as clocks, for the waveform header.</summary>
    public string PlaybackPositionText
    {
        get
        {
            TimeSpan position = PlaybackPosition;
            if (position < TimeSpan.Zero)
            {
                position = TimeSpan.Zero;
            }

            if (WaveformDuration > TimeSpan.Zero && position > WaveformDuration)
            {
                position = WaveformDuration;
            }

            return $"{FormatClock(position)} / {FormatClock(WaveformDuration)}";
        }
    }

    /// <summary>
    /// Seeks by restarting the existing excerpt player at
    /// <paramref name="position"/> and playing to the end of the file. ffplay has
    /// no seek/position API here, so each seek is a new process at that offset;
    /// the position label then follows the clock ffplay reports.
    /// </summary>
    /// <returns>True when the player accepted the excerpt.</returns>
    public bool SeekFromWaveform(TimeSpan position)
    {
        TimeSpan duration = WaveformDuration;
        if (duration <= TimeSpan.Zero)
        {
            StatusMessage = "Cannot seek: the audio waveform is not available.";
            return false;
        }

        TimeSpan clamped = position < TimeSpan.Zero
            ? TimeSpan.Zero
            : position > duration
                ? duration
                : position;

        SelectedReviewSegment = ReviewSegments
            .LastOrDefault(s => s.HasTiming && s.Start <= clamped && clamped < s.End)
            ?? SelectedReviewSegment;

        bool started = PlaySpan(clamped, duration, $"from {FormatClock(clamped)}");
        if (!started)
        {
            if (_segmentPlayer is not ISegmentPlaybackControl stillPlaying || !stillPlaying.IsPlaying)
            {
                ClearPlayingReviewSegment();
                IsAudioPlaying = false;
            }

            return false;
        }

        // The excerpt runs from the clicked point to the end of the file, not
        // to one segment's end, so no single review row is the playing row.
        ClearPlayingReviewSegment();
        return true;
    }

    /// <summary>Stops the current excerpt through the player lifecycle.</summary>
    [RelayCommand]
    private void StopReviewPlayback()
    {
        if (_segmentPlayer is ISegmentPlaybackControl playback)
        {
            playback.StopPlayback();
        }
        else
        {
            StatusMessage = "The current player cannot be stopped separately.";
        }
    }

    private async Task LoadWaveformAsync()
    {
        _waveformCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _waveformCancellation = cancellation;

        WaveformPeaks = null;
        WaveformDuration = TimeSpan.Zero;
        WaveformStatus = string.Empty;

        string audioPath = AudioPath;
        if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath))
        {
            WaveformStatus = "Waveform unavailable: the audio file is no longer there.";
            return;
        }

        WaveformStatus = "Loading waveform…";
        try
        {
            AudioWaveform waveform = await _waveformProvider.LoadAsync(audioPath, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            WaveformPeaks = waveform.Peaks.Count > 0 ? waveform.Peaks : null;
            WaveformDuration = waveform.Duration;
            WaveformStatus = waveform.Peaks.Count == 0
                ? "Waveform unavailable: the file contains no audio samples."
                : string.Empty;
        }
        catch (OperationCanceledException)
        {
            // A new result replaced this load; the new load owns the waveform.
        }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                WaveformDuration = Result?.Duration ?? TimeSpan.Zero;
                WaveformStatus = $"Waveform unavailable: {ex.Message}";
            }
        }
    }
}
