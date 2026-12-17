using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.UI.Services;

namespace TranscribeCppSharp.UI.ViewModels;

public partial class TranscriptionViewModel
{
    /// <summary>
    /// The raw segments wrapped for the review grid. Rebuilt whenever
    /// <see cref="Segments"/> changes, so the grid follows a new run, a restored
    /// history entry and the test seam that assigns <see cref="Segments"/>
    /// directly without ever modifying a <see cref="MergedSegment"/>.
    /// </summary>
    public ObservableCollection<SegmentReviewItem> ReviewSegments { get; } = new();

    /// <summary>The row selected in the review grid.</summary>
    [ObservableProperty]
    private SegmentReviewItem? _selectedReviewSegment;

    /// <summary>
    /// The row whose excerpt is currently playing, when the player reports a
    /// lifecycle (<see cref="ISegmentPlaybackControl"/>). Null otherwise.
    /// </summary>
    [ObservableProperty]
    private SegmentReviewItem? _playingReviewSegment;

    partial void OnSegmentsChanged(ObservableCollection<MergedSegment> value)
        => RebuildReviewSegments();

    /// <summary>
    /// Selects the row and plays its raw segment's interval through the existing
    /// <see cref="ISegmentPlayer"/>. The status line still carries the honest
    /// success or failure sentence from <see cref="PlaySpan"/>; this only adds
    /// selection and, when the player exposes a lifecycle, the playing mark.
    /// </summary>
    /// <returns>True when the player accepted the excerpt.</returns>
    public bool PlayReviewSegment(SegmentReviewItem? item)
    {
        if (item is null)
        {
            return false;
        }

        SelectedReviewSegment = item;

        if (!item.HasTiming)
        {
            // The model attributed words to a speaker but reported no interval:
            // the only time known is the window it came from, and playing from
            // there would be playing something else.
            StatusMessage = "Cannot play this segment: the model reported no timing for its words.";
            ClearPlayingReviewSegment();
            return false;
        }

        bool started = PlaySpan(
            item.Start,
            item.End,
            $"the segment {FormatClock(item.Start)}–{FormatClock(item.End)}");

        if (!started)
        {
            // A failed attempt can leave an earlier excerpt running: the ffplay
            // player validates the file and executable before stopping the old
            // process. Keep the old highlight only while it really is still
            // playing; otherwise clear it rather than pointing at the wrong row.
            if (_segmentPlayer is not ISegmentPlaybackControl stillPlaying || !stillPlaying.IsPlaying)
            {
                ClearPlayingReviewSegment();
            }

            return false;
        }

        if (_segmentPlayer is ISegmentPlaybackControl playback)
        {
            SetPlayingReviewSegment(item);

            // A very short excerpt can end inside TryPlay, before the row was
            // marked; do not leave a playing mark for an already-exited process.
            if (!playback.IsPlaying)
            {
                ClearPlayingReviewSegment(item);
            }
        }
        else
        {
            ClearPlayingReviewSegment();
        }

        return true;
    }

    private void RebuildReviewSegments()
    {
        ClearPlayingReviewSegment();
        IsAudioPlaying = false;
        SelectedReviewSegment = null;
        PlaybackPosition = TimeSpan.Zero;
        ReviewSegments.Clear();

        for (int i = 0; i < Segments.Count; i++)
        {
            ReviewSegments.Add(new SegmentReviewItem(Segments[i]));
        }

        _ = LoadWaveformAsync();
    }

    private void OnSegmentPlaybackEnded()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            ClearAfterPlaybackEnded();
        }
        else
        {
            // Process.Exited is raised on a worker thread; the row is bound to the
            // UI, so the clear has to run there.
            Dispatcher.UIThread.Post(ClearAfterPlaybackEnded);
        }
    }

    private void ClearAfterPlaybackEnded()
    {
        ClearPlayingReviewSegment();
        IsAudioPlaying = false;
    }

    private void OnSegmentPositionChanged(TimeSpan position)
    {
        TimeSpan clamped = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        if (Dispatcher.UIThread.CheckAccess())
        {
            PlaybackPosition = clamped;
        }
        else
        {
            Dispatcher.UIThread.Post(() => PlaybackPosition = clamped);
        }
    }

    private void SetPlayingReviewSegment(SegmentReviewItem item)
    {
        if (PlayingReviewSegment is { } previous && !ReferenceEquals(previous, item))
        {
            previous.IsPlaying = false;
        }

        PlayingReviewSegment = item;
        item.IsPlaying = true;
    }

    private void ClearPlayingReviewSegment(SegmentReviewItem? onlyIfCurrent = null)
    {
        if (onlyIfCurrent is not null && !ReferenceEquals(PlayingReviewSegment, onlyIfCurrent))
        {
            return;
        }

        if (PlayingReviewSegment is { } current)
        {
            current.IsPlaying = false;
        }

        PlayingReviewSegment = null;
    }
}
