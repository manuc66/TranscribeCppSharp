using TranscribeCppSharp.UI.Models;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// The display merge of speaker turns: one utterance split by a short pause is
/// shown as one row, and nothing else is joined.
/// </summary>
public class SpeakerTurnMergerTests
{
    private static SpeakerSegmentResult Turn(double start, double end, int speaker, float probability = float.NaN)
        => new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), speaker, probability);

    [Fact]
    public void Consecutive_Turns_Of_One_Speaker_With_A_Short_Gap_Become_One()
    {
        IReadOnlyList<SpeakerSegmentResult> merged = SpeakerTurnMerger.Merge(
        [
            Turn(1, 2, 1),
            Turn(2.4, 3.5, 1),
        ]);

        SpeakerSegmentResult row = Assert.Single(merged);
        Assert.Equal(TimeSpan.FromSeconds(1), row.Start);
        Assert.Equal(TimeSpan.FromSeconds(3.5), row.End);
        Assert.Equal(1, row.SpeakerId);
    }

    [Fact]
    public void A_Gap_Longer_Than_The_Threshold_Keeps_Two_Turns()
    {
        IReadOnlyList<SpeakerSegmentResult> merged = SpeakerTurnMerger.Merge(
        [
            Turn(1, 2, 1),
            Turn(2.6, 3.5, 1),
        ]);

        Assert.Equal(2, merged.Count);
    }

    [Fact]
    public void A_Speaker_Change_Is_Never_Joined()
    {
        IReadOnlyList<SpeakerSegmentResult> merged = SpeakerTurnMerger.Merge(
        [
            Turn(1, 2, 1),
            Turn(2.1, 3, 2),
            Turn(3.1, 4, 1),
        ]);

        Assert.Equal(3, merged.Count);
    }

    [Fact]
    public void Overlapping_Turns_Of_One_Speaker_Keep_The_Later_End()
    {
        IReadOnlyList<SpeakerSegmentResult> merged = SpeakerTurnMerger.Merge(
        [
            Turn(1, 5, 1),
            Turn(4, 7, 1),
        ]);

        SpeakerSegmentResult row = Assert.Single(merged);
        Assert.Equal(TimeSpan.FromSeconds(1), row.Start);
        Assert.Equal(TimeSpan.FromSeconds(7), row.End);
    }

    [Fact]
    public void Disagreeing_Probabilities_Merge_To_Unknown()
    {
        IReadOnlyList<SpeakerSegmentResult> merged = SpeakerTurnMerger.Merge(
        [
            Turn(1, 2, 1, 0.9f),
            Turn(2.2, 3, 1, 0.9f),
            Turn(3.2, 4, 1, 0.4f),
        ]);

        SpeakerSegmentResult row = Assert.Single(merged);
        Assert.True(float.IsNaN(row.Probability));
    }

    [Fact]
    public void An_Agreeing_Probability_Is_Kept()
    {
        IReadOnlyList<SpeakerSegmentResult> merged = SpeakerTurnMerger.Merge(
        [
            Turn(1, 2, 1, 0.9f),
            Turn(2.2, 3, 1, 0.9f),
        ]);

        Assert.Equal(0.9f, Assert.Single(merged).Probability);
    }

    [Fact]
    public void The_Input_Is_Not_Modified()
    {
        SpeakerSegmentResult first = Turn(1, 2, 1);
        SpeakerSegmentResult second = Turn(2.4, 3.5, 1);
        SpeakerSegmentResult[] turns = [first, second];

        SpeakerTurnMerger.Merge(turns);

        Assert.Equal(second, turns[1]);
    }
}
