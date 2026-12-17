using CommunityToolkit.Mvvm.ComponentModel;
using TranscribeCppSharp.Audio;

namespace TranscribeCppSharp.UI.ViewModels;

/// <summary>
/// One row of the review grid: a raw <see cref="MergedSegment"/> plus the
/// presentation state the grid shows (selection is tracked by the grid itself
/// and the view model; this row carries whether it is the one playing).
/// </summary>
/// <remarks>
/// The raw segment stays immutable and is exposed as <see cref="Segment"/>: the
/// row never edits it, and the export paths keep reading <c>Segments</c>. This
/// wrapper is the seam a later correction overlay can extend without changing
/// what the model returned.
/// </remarks>
public partial class SegmentReviewItem : ObservableObject
{
    public SegmentReviewItem(MergedSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        Segment = segment;
    }

    /// <summary>The untransformed segment as the model returned it.</summary>
    public MergedSegment Segment { get; }

    public TimeSpan Start => Segment.Start;

    public TimeSpan End => Segment.End;

    public int SpeakerId => Segment.SpeakerId;

    public string Text => Segment.Text;

    /// <summary>
    /// True while this row's excerpt is playing, as far as the player reports
    /// it. False when the player has no lifecycle control or when playback ended.
    /// </summary>
    [ObservableProperty]
    private bool _isPlaying;
}
