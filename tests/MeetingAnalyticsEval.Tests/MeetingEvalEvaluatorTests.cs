namespace MeetingAnalyticsEval.Tests;

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeetingAnalyticsEval;
using TranscribeCppSharp;
using TranscribeCppSharp.MeetingAnalytics;
using TranscribeCppSharp.MeetingAnalytics.Voiceprint;
using TranscribeCppSharp.Voiceprint;
using Xunit;

public sealed class MeetingEvalEvaluatorTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    [Fact]
    public void EvaluatesKnownTargetAndUnknownNonTarget()
    {
        var meeting = new MeetingEvalCase
        {
            Audio = "meeting.wav",
            Language = "fr",
            Condition = "clean",
            ExpectedSpeakers = new Dictionary<int, string?> { [1] = "p1", [2] = null },
        };
        var speakers = new[] { Stats(1), Stats(2) };
        var labels = new[]
        {
            new MeetingSpeakerLabel(1, "p1", "Alice", MeetingSpeakerIdentityStatus.Known),
            new MeetingSpeakerLabel(2, null, "Unknown x", MeetingSpeakerIdentityStatus.Unknown, "unknown-x"),
        };
        var identities = new[]
        {
            new SpeakerIdentity(1, Known("p1", "Alice")),
            new SpeakerIdentity(2, SpeakerMatch.Unknown()),
        };
        var analytics = new MeetingAnalytics(
            new MeetingSummary(TimeSpan.FromSeconds(10), 2, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.Zero, 0, 1, 0.5, 1, 0, 0, 0),
            speakers,
            [],
            [],
            [],
            [],
            [],
            0,
            labels);
        var resolution = new MeetingSpeakerResolution(analytics, identities, [], new Dictionary<int, string> { [1] = "Alice" });

        MeetingEvalResult result = MeetingEvalEvaluator.Evaluate(
            meeting,
            "meeting-1",
            TimeSpan.FromSeconds(10),
            analytics,
            resolution,
            resolveWallMs: 10,
            resolveCpuMs: 12);

        Assert.Equal(2, result.EvaluatedSpeakerCount);
        Assert.Equal(1, result.TargetCount);
        Assert.Equal(1, result.NonTargetCount);
        Assert.Equal(1, result.UnknownCount);
        Assert.Equal(1, result.PersonCorrectCount);
        Assert.Equal(1, result.TrueAccept);
        Assert.Equal(0, result.FalseAccept);
        Assert.Equal(0, result.FalseReject);
        Assert.Equal(1, result.TrueReject);
        Assert.Equal(1, result.UnknownRejected);
        Assert.Equal("unknown-x", result.Speakers[1].UnknownId);
        Assert.Null(result.Diarization);
    }

    [Fact]
    public void TargetAcceptedAsWrongPersonIsIdentificationFailure()
    {
        var meeting = new MeetingEvalCase
        {
            Audio = "meeting.wav",
            ExpectedSpeakers = new Dictionary<int, string?> { [1] = "p1" },
        };
        var labels = new[] { new MeetingSpeakerLabel(1, "p2", "Bob", MeetingSpeakerIdentityStatus.Known) };
        var identities = new[] { new SpeakerIdentity(1, Known("p2", "Bob")) };
        var analytics = new MeetingAnalytics(
            new MeetingSummary(TimeSpan.FromSeconds(10), 1, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.Zero, 0, 1, 0.5, 1, 0, 0, 0),
            [Stats(1)],
            [],
            [],
            [],
            [],
            [],
            0,
            labels);
        var resolution = new MeetingSpeakerResolution(analytics, identities, [], new Dictionary<int, string> { [1] = "Bob" });

        MeetingEvalResult result = MeetingEvalEvaluator.Evaluate(
            meeting, "meeting-1", TimeSpan.FromSeconds(10), analytics, resolution, 10, 12);
        MeetingEvalSummary summary = MeetingEvalEvaluator.Summarize([result]);

        Assert.Equal(0, result.FalseAccept);
        Assert.Equal(1, result.FalseReject);
        Assert.Equal(1, result.TargetCount);
        Assert.Equal(1.0, summary.Frr, precision: 10);
        Assert.True(double.IsNaN(summary.Far));
        Assert.True(double.IsNaN(summary.BalancedErrorRate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissedReferenceSpeakersRemainInIdentityDenominators(bool missedTarget)
    {
        var meeting = new MeetingEvalCase
        {
            Audio = "meeting.wav",
            Language = "fr",
            Condition = "ecological",
            ReferenceSegments =
            [
                new MeetingEvalReferenceSegment("A", 0, 5),
                new MeetingEvalReferenceSegment("B", 5, 10),
            ],
            ExpectedPersonIds = new Dictionary<string, string?> { ["A"] = "p1", ["B"] = missedTarget ? "p2" : null },
        };
        var labels = new[] { new MeetingSpeakerLabel(1, "p1", "Alice", MeetingSpeakerIdentityStatus.Known) };
        var identities = new[] { new SpeakerIdentity(1, Known("p1", "Alice")) };
        var analytics = new MeetingAnalytics(
            new MeetingSummary(TimeSpan.FromSeconds(10), 1, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.Zero, 0, 1, 0.5, 1, 0, 0, 0),
            [Stats(1)],
            [],
            [],
            [],
            [],
            [],
            0,
            labels);
        var resolution = new MeetingSpeakerResolution(analytics, identities, [], new Dictionary<int, string> { [1] = "Alice" });
        var diarization = new MeetingEvalDiarizationResult(
            2, 1, 1, 0, 10, 5, 5, 0, 0, 0.5, 0.5,
            [new MeetingEvalSpeakerMapping(1, "A", 5)]);

        MeetingEvalResult result = MeetingEvalEvaluator.Evaluate(
            meeting,
            "meeting-1",
            TimeSpan.FromSeconds(10),
            analytics,
            resolution,
            resolveWallMs: 10,
            resolveCpuMs: 12,
            diarization);

        Assert.Equal(2, result.SpeakerCount);
        Assert.Equal(2, result.EvaluatedSpeakerCount);
        Assert.Equal(missedTarget ? 2 : 1, result.TargetCount);
        Assert.Equal(missedTarget ? 0 : 1, result.NonTargetCount);
        Assert.Equal(1, result.TrueAccept);
        Assert.Equal(missedTarget ? 1 : 0, result.FalseReject);
        Assert.Equal(missedTarget ? 0 : 1, result.TrueReject);
        MeetingEvalSpeakerResult missed = Assert.Single(result.Speakers, speaker => speaker.MissedByDiarization);
        Assert.Equal("B", missed.ReferenceSpeakerId);
        Assert.Equal(missedTarget, missed.Target);
    }

    [Fact]
    public void ReferenceSegmentsMapRunClustersBeforeIdentityEvaluation()
    {
        var meeting = new MeetingEvalCase
        {
            Audio = "meeting.wav",
            Language = "fr",
            Condition = "ecological",
            ReferenceSegments =
            [
                new MeetingEvalReferenceSegment("A", 0, 5),
                new MeetingEvalReferenceSegment("B", 5, 10),
            ],
            ExpectedPersonIds = new Dictionary<string, string?> { ["A"] = "p1", ["B"] = null },
        };
        var turns = new[]
        {
            new SpeakerSegmentResult(TimeSpan.Zero, TimeSpan.FromSeconds(5), 1, 1),
            new SpeakerSegmentResult(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), 2, 1),
        };
        MeetingEvalDiarizationResult diarization = MeetingDiarizationEvaluator.Evaluate(meeting, TimeSpan.FromSeconds(10), turns)!;
        var speakers = new[] { Stats(1), Stats(2) };
        var labels = new[]
        {
            new MeetingSpeakerLabel(1, "p1", "Alice", MeetingSpeakerIdentityStatus.Known),
            new MeetingSpeakerLabel(2, null, "Unknown x", MeetingSpeakerIdentityStatus.Unknown, "unknown-x"),
        };
        var identities = new[]
        {
            new SpeakerIdentity(1, Known("p1", "Alice")),
            new SpeakerIdentity(2, SpeakerMatch.Unknown()),
        };
        var analytics = new MeetingAnalytics(
            new MeetingSummary(TimeSpan.FromSeconds(10), 2, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.Zero, 0, 1, 0.5, 1, 0, 0, 0),
            speakers,
            [],
            [],
            [],
            [],
            [],
            0,
            labels);
        var diagnostic = new MeetingSpeakerSnippetDiagnostic(
            1,
            0,
            1,
            true,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(5),
            80_000,
            5000,
            0,
            float.NaN,
            null,
            Known("p1", "Alice"),
            true,
            null);
        var resolution = new MeetingSpeakerResolution(analytics, identities, [], new Dictionary<int, string> { [1] = "Alice" })
        {
            SnippetDiagnostics = [diagnostic],
        };

        MeetingEvalResult result = MeetingEvalEvaluator.Evaluate(
            meeting,
            "meeting-1",
            TimeSpan.FromSeconds(10),
            analytics,
            resolution,
            resolveWallMs: 10,
            resolveCpuMs: 12,
            diarization);

        Assert.Equal(2, result.EvaluatedSpeakerCount);
        Assert.Equal(1, result.TargetCount);
        Assert.Equal(1, result.NonTargetCount);
        Assert.Equal(1, result.TrueAccept);
        Assert.Equal(1, result.TrueReject);
        Assert.Equal("A", result.Speakers[0].ReferenceSpeakerId);
        Assert.Equal("B", result.Speakers[1].ReferenceSpeakerId);
        Assert.Same(diagnostic, Assert.Single(result.Speakers[0].SnippetDiagnostics));
        Assert.Same(diarization, result.Diarization);

        var ambiguousIdentity = new SpeakerIdentity(1, Known("p1", "Alice") with { Decision = SpeakerIdentityDecision.Ambiguous });
        var vetoedResolution = resolution with
        {
            Identities = [ambiguousIdentity, identities[1]],
            AcceptancePolicyRejectedSpeakerIds = new HashSet<int> { 1 },
        };
        MeetingEvalResult vetoed = MeetingEvalEvaluator.Evaluate(
            meeting,
            "meeting-1",
            TimeSpan.FromSeconds(10),
            analytics,
            vetoedResolution,
            resolveWallMs: 10,
            resolveCpuMs: 12,
            diarization);

        Assert.True(vetoed.Speakers[0].AcceptancePolicyRejected);
        Assert.Equal(1, vetoed.FalseReject);
        Assert.Equal(0, vetoed.TrueAccept);

        var swappedIdentityDiarization = diarization with
        {
            Mappings =
            [
                new MeetingEvalSpeakerMapping(1, "B", 5),
                new MeetingEvalSpeakerMapping(2, "A", 5),
            ],
        };
        MeetingEvalResult oracleMapped = MeetingEvalEvaluator.Evaluate(
            meeting,
            "meeting-1",
            TimeSpan.FromSeconds(10),
            analytics,
            resolution,
            resolveWallMs: 10,
            resolveCpuMs: 12,
            diarization,
            swappedIdentityDiarization);

        Assert.Equal("B", oracleMapped.Speakers[0].ReferenceSpeakerId);
        Assert.Equal("A", oracleMapped.Speakers[1].ReferenceSpeakerId);
        Assert.Same(diarization, oracleMapped.Diarization);
        Assert.Equal(1, oracleMapped.FalseAccept);
        Assert.Equal(1, oracleMapped.FalseReject);

        var normalizedMatch = Known("p1", "Alice") with
        {
            NormalizedBestScore = 0.8,
            CohortMean = 0.5,
            CohortStdDev = 0.2,
        };
        var normalizedResolution = resolution with { Identities = [new SpeakerIdentity(1, normalizedMatch), identities[1]] };
        MeetingEvalResult normalized = MeetingEvalEvaluator.Evaluate(
            meeting,
            "meeting-1",
            TimeSpan.FromSeconds(10),
            analytics,
            normalizedResolution,
            resolveWallMs: 10,
            resolveCpuMs: 12,
            diarization);

        Assert.Equal(0.8, normalized.Speakers[0].BestScore, precision: 6);
        Assert.Equal(0.9, normalized.Speakers[0].RawBestScore, precision: 6);
        Assert.Equal(0.5, normalized.Speakers[0].CohortMean!.Value, precision: 6);
        Assert.Equal(0.2, normalized.Speakers[0].CohortStdDev!.Value, precision: 6);
    }

    [Fact]
    public void ZeroReferenceMeetingDoesNotPoisonAggregateJer()
    {
        MeetingEvalDiarizationResult validDiarization = new(
            1, 1, 0, 0, 10, 10, 0, 0, 0, 0, 0, []);
        MeetingEvalResult valid = EmptyResult("valid", validDiarization);
        MeetingEvalResult invalid = EmptyResult("invalid", validDiarization with
        {
            ReferenceSpeakerCount = 0,
            HypothesisSpeakerCount = 0,
            ReferenceSpeechSeconds = 0,
            CorrectSeconds = 0,
            Jer = double.NaN,
        });

        MeetingEvalSummary summary = MeetingEvalEvaluator.Summarize([valid, invalid]);

        Assert.Equal(0, summary.DiarizationJer, precision: 10);
    }

    [Fact]
    public void SummaryArtifactsCarryRunContext()
    {
        MeetingEvalDiarizationResult diarization = new(
            1, 1, 0, 0, 10, 10, 0, 0, 0, 0, 0, []);
        MeetingEvalResult meeting = EmptyResult("valid", diarization);
        MeetingEvalSummary summary = MeetingEvalEvaluator.Summarize([meeting]) with { RunContext = RunContext() };

        string json = JsonSerializer.Serialize(summary, JsonOptions);
        string csv = MeetingEvalCsv.Write(summary);

        Assert.Contains("runContext", json);
        Assert.Contains("corpusSha256", json);
        Assert.Contains("identityMetricSemantics", json);
        Assert.Contains("CorpusSha256", csv);
        Assert.Contains(",true,0.5,0.05,Best,Max,None,true,0.5,tidy,modelsha,corpussha", csv);
    }

    private static MeetingEvalRunContext RunContext() => new(
        "corpus.json",
        "corpussha",
        OracleIdentity: true,
        MinScore: 0.5,
        MinMargin: 0.05,
        MaxRechecks: 1,
        MaxSnippetsPerSpeaker: 3,
        MinTurnMs: 1000,
        PaddingMs: 0,
        MaxSnippetMs: 30_000,
        MaxSnippetOverlapRatio: 0.5,
        RejectDuplicatePersonMatches: true,
        PersistUnknownSpeakers: true,
        NumThreads: 1,
        SpeakerQueryAggregation.Best,
        SpeakerEnrollmentAggregation.Max,
        VoiceprintScoreNormalization.None,
        "asr.bin",
        "diarizer.bin",
        "speaker.onnx",
        "tidy",
        "modelsha",
        "voiceprints.json",
        "unknowns.json",
        DateTimeOffset.UnixEpoch);

    private static MeetingEvalResult EmptyResult(string meetingId, MeetingEvalDiarizationResult diarization) => new(
        meetingId,
        "meeting.wav",
        "fr",
        "clean",
        10_000,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        [],
        diarization);

    private static SpeakerTalkStats Stats(int speakerId) => new(
        speakerId,
        TimeSpan.FromSeconds(5),
        0.5,
        1,
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(5),
        TimeSpan.Zero,
        TimeSpan.FromSeconds(5),
        0,
        0);

    private static SpeakerMatch Known(string personId, string displayName) => new(
        SpeakerIdentityDecision.Known,
        personId,
        displayName,
        BestScore: 0.9,
        SecondBestScore: 0.5,
        Margin: 0.4,
        ReverifiedCount: 0);
}
