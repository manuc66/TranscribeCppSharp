namespace MeetingAnalyticsEval.Tests;

using System;
using System.Collections.Generic;
using MeetingAnalyticsEval;
using TranscribeCppSharp;
using Xunit;

public sealed class MeetingDiarizationEvaluatorTests
{
    [Fact]
    public void PerfectSingleSpeakerHasZeroError()
    {
        var meeting = Meeting(Reference("A", 0, 10));
        var hypothesis = new[] { Turn(1, 0, 10) };

        MeetingEvalDiarizationResult result = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(10), hypothesis)!;

        Assert.Equal(1, result.ReferenceSpeakerCount);
        Assert.Equal(1, result.HypothesisSpeakerCount);
        Assert.Equal(0, result.MissedSpeakerCount);
        Assert.Equal(0, result.ExtraSpeakerCount);
        Assert.Equal(10, result.ReferenceSpeechSeconds, 6);
        Assert.Equal(10, result.CorrectSeconds, 6);
        Assert.Equal(0, result.Der, 6);
        Assert.Equal(0, result.Jer, 6);
    }

    [Fact]
    public void PartialSpeakerConfusionIsNotCorrectSpeech()
    {
        var meeting = Meeting(
            Reference("A", 0, 6),
            Reference("B", 6, 10));
        var hypothesis = new[]
        {
            Turn(1, 0, 8),
            Turn(2, 8, 10),
        };

        MeetingEvalDiarizationResult result = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(10), hypothesis)!;

        Assert.Equal(8, result.CorrectSeconds, 6);
        Assert.Equal(2, result.SpeakerConfusionSeconds, 6);
        Assert.Equal(0.2, result.Der, 6);
        Assert.Equal("A", Assert.Single(result.Mappings, m => m.RunSpeakerId == 1).ReferenceSpeakerId);
        Assert.Equal("B", Assert.Single(result.Mappings, m => m.RunSpeakerId == 2).ReferenceSpeakerId);
    }

    [Fact]
    public void MappingMaximizesTotalOverlapInsteadOfGreedyChoice()
    {
        var meeting = Meeting(
            Reference("A", 0, 10),
            Reference("B", 0, 4));
        var hypothesis = new[]
        {
            Turn(1, 0, 5),
            Turn(2, 5, 10),
        };

        MeetingEvalDiarizationResult result = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(10), hypothesis)!;

        Assert.Equal("B", Assert.Single(result.Mappings, m => m.RunSpeakerId == 1).ReferenceSpeakerId);
        Assert.Equal("A", Assert.Single(result.Mappings, m => m.RunSpeakerId == 2).ReferenceSpeakerId);
        Assert.Equal(5, result.CorrectSeconds, 6);
        Assert.Equal(5, result.SpeakerConfusionSeconds, 6);
    }

    [Fact]
    public void MissedAndFalseAlarmSpeechAreSeparate()
    {
        var meeting = Meeting(Reference("A", 2, 6));
        var hypothesis = new[] { Turn(1, 0, 2), Turn(1, 6, 10) };

        MeetingEvalDiarizationResult result = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(10), hypothesis)!;

        Assert.Equal(4, result.ReferenceSpeechSeconds, 6);
        Assert.Equal(4, result.MissedSpeechSeconds, 6);
        Assert.Equal(6, result.FalseAlarmSeconds, 6);
        Assert.Equal(2.5, result.Der, 6);
        Assert.Equal(1, result.MissedSpeakerCount);
        Assert.Equal(1, result.ExtraSpeakerCount);
    }

    [Fact]
    public void OverlapDenominatorCountsReferenceSpeechOnce()
    {
        var meeting = Meeting(
            Reference("A", 0, 10),
            Reference("B", 5, 10));
        var hypothesis = new[]
        {
            Turn(1, 0, 10),
            Turn(2, 5, 10),
        };

        MeetingEvalDiarizationResult result = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(10), hypothesis)!;

        Assert.Equal(10, result.ReferenceSpeechSeconds, 6);
        Assert.Equal(10, result.CorrectSeconds, 6);
        Assert.Equal(0, result.SpeakerConfusionSeconds, 6);
        Assert.Equal(0, result.Der, 6);
    }

    [Fact]
    public void CollarExcludesReferenceBoundaries()
    {
        var meeting = Meeting(Reference("A", 1, 9));
        var hypothesis = new[] { Turn(1, 0, 10) };

        MeetingEvalDiarizationResult result = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(10), hypothesis, collarMs: 250)!;

        Assert.Equal(7.5, result.ReferenceSpeechSeconds, 6);
        Assert.Equal(1.5, result.FalseAlarmSeconds, 6);
        Assert.Equal(0.2, result.Der, 6);
    }

    [Fact]
    public void MappingUsesUncollaredOverlap()
    {
        var meeting = Meeting(Reference("A", 1, 2));
        var hypothesis = new[] { Turn(1, 0.9, 1.1) };

        MeetingEvalDiarizationResult result = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(2), hypothesis, collarMs: 250)!;

        MeetingEvalSpeakerMapping mapping = Assert.Single(result.Mappings);
        Assert.Equal("A", mapping.ReferenceSpeakerId);
        Assert.Equal(0.1, mapping.OverlapSeconds, 6);
    }

    [Fact]
    public void ContiguousSameSpeakerSegmentsDoNotCreateExtraCollars()
    {
        var meeting = Meeting(Reference("A", 0, 1), Reference("A", 1, 2));
        var hypothesis = new[] { Turn(1, 0, 2) };

        MeetingEvalDiarizationResult result = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(2), hypothesis, collarMs: 250)!;

        Assert.Equal(1.5, result.ReferenceSpeechSeconds, 6);
        Assert.Equal(1.5, result.CorrectSeconds, 6);
        Assert.Equal(0, result.Der, 6);
    }

    [Fact]
    public void NoReferenceSegmentsReturnsNull()
    {
        var meeting = new MeetingEvalCase { Audio = "meeting.wav" };

        MeetingEvalDiarizationResult? result = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(10), [Turn(1, 0, 10)]);

        Assert.Null(result);
    }

    private static MeetingEvalCase Meeting(params MeetingEvalReferenceSegment[] segments) => new()
    {
        Audio = "meeting.wav",
        Language = "fr",
        Condition = "test",
        ReferenceSegments = [.. segments],
    };

    private static MeetingEvalReferenceSegment Reference(string speakerId, double start, double end)
        => new(speakerId, start, end);

    private static SpeakerSegmentResult Turn(int speakerId, double start, double end)
        => new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), speakerId, 1.0f);
}
