namespace TranscribeCppSharp.UI.Models;

/// <summary>
/// Joins consecutive turns of one speaker that a short pause split, for display.
/// </summary>
/// <remarks>
/// The native diarizer emits frame-level rows: one stretch of speech often
/// arrives as several turns of a second or less, which reads and plays as
/// fragments. The grid therefore shows the joined row. This is a display
/// decision: the run's own speaker rows are left untouched, and a merge whose
/// parts disagree on the reported probability carries <see cref="float.NaN"/>
/// (unknown) rather than picking one of them.
/// </remarks>
public static class SpeakerTurnMerger
{
    /// <summary>The pause a reader still hears as one turn.</summary>
    public static readonly TimeSpan DefaultMaxGap = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Merges consecutive rows with the same speaker id when the gap between
    /// them is at most <paramref name="maxGap"/>.
    /// </summary>
    /// <param name="turns">The rows, in time order.</param>
    /// <param name="maxGap">The largest gap still merged; the default is half a second.</param>
    /// <returns>The joined rows; the input is not modified.</returns>
    public static IReadOnlyList<SpeakerSegmentResult> Merge(
        IReadOnlyList<SpeakerSegmentResult> turns,
        TimeSpan? maxGap = null)
    {
        ArgumentNullException.ThrowIfNull(turns);
        TimeSpan gap = maxGap ?? DefaultMaxGap;
        if (gap < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maxGap), gap, "The gap cannot be negative.");
        }

        var merged = new List<SpeakerSegmentResult>(turns.Count);
        foreach (SpeakerSegmentResult turn in turns)
        {
            if (merged.Count > 0)
            {
                SpeakerSegmentResult last = merged[^1];
                if (last.SpeakerId == turn.SpeakerId
                    && turn.Start - last.End <= gap)
                {
                    float probability = last.Probability.Equals(turn.Probability)
                        ? last.Probability
                        : float.NaN;
                    merged[^1] = last with
                    {
                        End = turn.End > last.End ? turn.End : last.End,
                        Probability = probability,
                    };
                    continue;
                }
            }

            merged.Add(turn);
        }

        return merged;
    }
}
