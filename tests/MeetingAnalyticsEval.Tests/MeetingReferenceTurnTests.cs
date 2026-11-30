namespace MeetingAnalyticsEval.Tests;

using System;
using MeetingAnalyticsEval;
using Xunit;

public sealed class MeetingReferenceTurnTests
{
    [Fact]
    public void ReferenceSegmentsBecomeStablePerSpeakerTurns()
    {
        var meeting = new MeetingEvalCase
        {
            Audio = "meeting.wav",
            ReferenceSegments =
            [
                new MeetingEvalReferenceSegment("B", 5, 6),
                new MeetingEvalReferenceSegment("A", 0, 1),
                new MeetingEvalReferenceSegment("B", 7, 8),
            ],
        };

        var turns = MeetingEvalRunner.BuildReferenceTurns(meeting);

        Assert.Equal(3, turns.Count);
        Assert.Equal(1, turns[0].SpeakerId);
        Assert.Equal(TimeSpan.Zero, turns[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(1), turns[0].End);
        Assert.Equal(2, turns[1].SpeakerId);
        Assert.Equal(TimeSpan.FromSeconds(5), turns[1].Start);
        Assert.Equal(2, turns[2].SpeakerId);
        Assert.Equal(TimeSpan.FromSeconds(7), turns[2].Start);
        Assert.All(turns, turn => Assert.Equal(1.0f, turn.Probability));
    }

    [Fact]
    public void AdjacentAndOverlappingSameSpeakerSegmentsAreMerged()
    {
        var meeting = new MeetingEvalCase
        {
            Audio = "meeting.wav",
            ReferenceSegments =
            [
                new MeetingEvalReferenceSegment("A", 0, 2),
                new MeetingEvalReferenceSegment("A", 1, 3),
                new MeetingEvalReferenceSegment("A", 3, 4),
                new MeetingEvalReferenceSegment("B", 5, 6),
            ],
        };

        var turns = MeetingEvalRunner.BuildReferenceTurns(meeting);

        Assert.Equal(2, turns.Count);
        Assert.Equal(1, turns[0].SpeakerId);
        Assert.Equal(TimeSpan.Zero, turns[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(4), turns[0].End);
        Assert.Equal(2, turns[1].SpeakerId);
    }

    [Fact]
    public void ReferenceTurnsRequireTemporalGroundTruth()
    {
        var meeting = new MeetingEvalCase { Audio = "meeting.wav" };

        Assert.Throws<InvalidOperationException>(() => MeetingEvalRunner.BuildReferenceTurns(meeting));
    }
}
