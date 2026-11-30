namespace MeetingAnalyticsEval.Tests;

using System;
using System.Collections.Generic;
using MeetingAnalyticsEval;
using TranscribeCppSharp.MeetingAnalytics.Voiceprint;
using TranscribeCppSharp.Voiceprint;
using Xunit;

public sealed class MeetingEvalCalibratorTests
{
    [Fact]
    public void FarAndFrrUseTargetNonTargetDenominators()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, "p1", "p1", 1.0, 1.0),
            Row("m", 1, "p1", "p1", 0.1, 0.0),
            Row("m", 1, "p1", "p2", 1.0, 1.0),
            Row("m", 1, null, "p1", 1.0, 1.0),
            Row("m", 1, null, null, double.NaN, double.NaN),
        };

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows);
        MeetingEvalCalibrationCandidate candidate = calibration.Candidates.Find(c => c.MinScore == 0.5 && c.MinMargin == 0.5)
            ?? throw new InvalidOperationException("missing candidate");

        Assert.Equal(1, candidate.TrueAccept);
        Assert.Equal(2, candidate.FalseReject);
        Assert.Equal(1, candidate.FalseAccept);
        Assert.Equal(1, candidate.TrueReject);
        Assert.Equal(1, candidate.UnknownRejected);
        Assert.Equal(2, candidate.NonTargetCount);
        Assert.Equal(3, candidate.TargetCount);
        Assert.Equal(0.5, candidate.Far, precision: 10);
        Assert.Equal(2.0 / 3.0, candidate.Frr, precision: 10);
        Assert.Equal((candidate.Far + candidate.Frr) / 2.0, candidate.BalancedErrorRate, precision: 10);
        Assert.Equal(candidate.FalseAccept + candidate.TrueReject, candidate.NonTargetCount);
        Assert.Equal(candidate.TrueAccept + candidate.FalseReject, candidate.TargetCount);
    }

    [Fact]
    public void TargetMisidentifiedAsAnotherKnownPersonIsFalseReject()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, "p1", "p2", 1.0, 1.0),
        };

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows);

        Assert.Equal(0, calibration.Best.FalseAccept);
        Assert.Equal(1, calibration.Best.FalseReject);
        Assert.Equal(1.0, calibration.Best.Frr, precision: 10);
        Assert.True(double.IsNaN(calibration.Best.Far));
    }

    [Fact]
    public void UnknownOnlyCorpusUsesUnknownDenominator()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, null, "p1", 1.0, 1.0),
        };

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows);
        MeetingEvalCalibrationCandidate candidate = calibration.Candidates.Find(c => c.MinScore == 0.5 && c.MinMargin == 0.5)
            ?? throw new InvalidOperationException("missing candidate");

        Assert.Equal(1, candidate.FalseAccept);
        Assert.Equal(1.0, candidate.Far, precision: 10);
        Assert.True(double.IsNaN(candidate.Frr));
    }

    [Fact]
    public void PositiveInfinityMarginPassesFiniteThresholds()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, "p1", "p1", 1.0, double.PositiveInfinity),
        };

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows);
        MeetingEvalCalibrationCandidate candidate = calibration.Candidates.Find(c => c.MinScore == 0.5 && c.MinMargin == 0.5)
            ?? throw new InvalidOperationException("missing candidate");

        Assert.Equal(1, candidate.TrueAccept);
        Assert.Equal(0, candidate.FalseReject);
    }

    [Fact]
    public void UnannotatedRowsAreIgnoredAndLowMarginIsAmbiguous()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, "p1", "p1", 0.9, 0.0),
            Row("m", 2, "p2", "p2", 1.0, 1.0, hasExpectation: false),
        };

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows);
        MeetingEvalCalibrationCandidate candidate = calibration.Candidates.Find(c => c.MinScore == 0.5 && c.MinMargin == 0.5)
            ?? throw new InvalidOperationException("missing candidate");

        Assert.Equal(1, candidate.Total);
        Assert.Equal(0, candidate.TrueAccept);
        Assert.Equal(1, candidate.FalseReject);
        Assert.Equal(1, candidate.AmbiguousCount);
    }


    [Fact]
    public void AcceptancePolicyVetoCannotBeUndoneByLowerThresholds()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, "p1", "p1", 0.95, 0.4, acceptancePolicyRejected: true),
        };

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows);

        Assert.Equal(0, calibration.Best.KnownCount);
        Assert.Equal(0, calibration.Best.TrueAccept);
        Assert.Equal(1, calibration.Best.FalseReject);
        Assert.Equal(0, calibration.Best.FalseAccept);
    }

    [Fact]
    public void BestSnippetCalibrationReplaysThresholdDependentRanking()
    {
        var row = Row("m", 1, "p1", "p1", 0.95, 0.2, snippetDiagnostics:
        [
            Snippet(0, Match("p1", 0.95, 0.2)),
            Snippet(1, Match("p2", 0.90, 0.5)),
        ]);

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate([row]);
        MeetingEvalCalibrationCandidate candidate = calibration.Candidates.Find(c => c.MinScore == 0.85 && c.MinMargin == 0.05)
            ?? throw new InvalidOperationException("missing candidate");

        Assert.Equal(1, candidate.TrueAccept);
        Assert.Equal(0, candidate.FalseAccept);
        Assert.Equal(0, candidate.FalseReject);
    }

    [Fact]
    public void DuplicateVetoCalibrationRecomputesKeeperAtEachThreshold()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, "p1", "p1", 0.95, 0.4, acceptancePolicyRejected: true),
            Row("m", 2, null, "p1", 0.80, 0.2),
        };
        var options = new MeetingEvalCalibrationOptions(SpeakerQueryAggregation.Mean, ReplayDuplicateVeto: true);

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows, options);
        MeetingEvalCalibrationCandidate candidate = calibration.Candidates.Find(c => c.MinScore == 0.75 && c.MinMargin == 0.0)
            ?? throw new InvalidOperationException("missing candidate");

        Assert.Equal(1, candidate.KnownCount);
        Assert.Equal(1, candidate.TrueAccept);
        Assert.Equal(1, candidate.TrueReject);
        Assert.Equal(0, candidate.FalseAccept);
        Assert.Equal(0, candidate.FalseReject);
    }

    [Fact]
    public void DuplicateVetoCalibrationIncludesUnlabeledCompetitors()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, "p1", "p1", 0.80, 0.2, acceptancePolicyRejected: true),
            Row("m", 2, null, "p1", 0.95, 0.4, hasExpectation: false),
        };
        var options = new MeetingEvalCalibrationOptions(SpeakerQueryAggregation.Mean, ReplayDuplicateVeto: true);

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows, options);
        MeetingEvalCalibrationCandidate candidate = calibration.Candidates.Find(c => c.MinScore == 0.75 && c.MinMargin == 0.0)
            ?? throw new InvalidOperationException("missing candidate");

        Assert.Equal(1, candidate.Total);
        Assert.Equal(0, candidate.TrueAccept);
        Assert.Equal(1, candidate.FalseReject);
        Assert.Equal(0, candidate.KnownCount);
    }

    [Fact]
    public void DuplicateVetoCalibrationUsesRawMarginForTies()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, "p1", "p1", 0.80, 0.3, rawMargin: 0.01),
            Row("m", 2, null, "p1", 0.80, 0.2, rawMargin: 0.90),
        };
        var options = new MeetingEvalCalibrationOptions(SpeakerQueryAggregation.Mean, ReplayDuplicateVeto: true);

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows, options);
        MeetingEvalCalibrationCandidate candidate = calibration.Candidates.Find(c => c.MinScore == 0.75 && c.MinMargin == 0.0)
            ?? throw new InvalidOperationException("missing candidate");

        Assert.Equal(0, candidate.TrueAccept);
        Assert.Equal(1, candidate.FalseReject);
        Assert.Equal(1, candidate.FalseAccept);
        Assert.Equal(0, candidate.TrueReject);
    }

    [Fact]
    public void ExactObservedBreakpointIsNotRoundedAway()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m", 1, "p1", "p1", 0.1234567, 0.2),
            Row("m", 2, null, null, 0.1, 0.2),
        };

        MeetingEvalCalibration calibration = MeetingEvalCalibrator.Calibrate(rows);
        MeetingEvalCalibrationCandidate candidate = calibration.Candidates.Find(c => c.MinScore == 0.1234567 && c.MinMargin == 0.0)
            ?? throw new InvalidOperationException("missing exact breakpoint");

        Assert.Equal(1, candidate.TrueAccept);
        Assert.Equal(1, candidate.TrueReject);
    }

    [Fact]
    public void CalibrationSetGroupsByLanguageAndCondition()
    {
        var rows = new List<MeetingEvalSpeakerResult>
        {
            Row("m1", 1, "p1", "p1", 0.9, 0.2),
            Row("m2", 1, null, "p1", 0.4, 0.1, language: "en", condition: "noisy"),
        };

        MeetingEvalCalibrationSet set = MeetingEvalCalibrator.CalibrateSet(rows);

        Assert.Equal(string.Empty, set.Global.Group);
        Assert.Equal(2, set.ByLanguage.Count);
        Assert.Contains(set.ByLanguage, c => c.Group == "fr");
        Assert.Contains(set.ByLanguage, c => c.Group == "en");
        Assert.Equal(2, set.ByCondition.Count);
        Assert.Contains(set.ByCondition, c => c.Group == "clean");
        Assert.Contains(set.ByCondition, c => c.Group == "noisy");
    }

    private static MeetingEvalSpeakerResult Row(
        string meetingId,
        int speakerId,
        string? expected,
        string? actual,
        double bestScore,
        double margin,
        bool hasExpectation = true,
        string language = "fr",
        string condition = "clean",
        bool acceptancePolicyRejected = false,
        IReadOnlyList<MeetingSpeakerSnippetDiagnostic>? snippetDiagnostics = null,
        double rawMargin = double.NaN)
    {
        bool target = hasExpectation && expected is not null;
        bool nonTarget = hasExpectation && !target;
        bool personCorrect = target && string.Equals(expected, actual, StringComparison.Ordinal);
        return new MeetingEvalSpeakerResult(
            meetingId,
            language,
            condition,
            speakerId,
            hasExpectation,
            expected,
            actual,
            personCorrect,
            target,
            nonTarget,
            SpeakerIdentityDecision.Unknown,
            bestScore,
            double.NaN,
            margin,
            ReverifiedCount: 0,
            UnknownId: null,
            ReferenceSpeakerId: null,
            ReferenceOverlapSeconds: 0,
            SnippetDiagnostics: snippetDiagnostics ?? [],
            AcceptancePolicyRejected: acceptancePolicyRejected,
            RawMargin: rawMargin);
    }

    private static MeetingSpeakerSnippetDiagnostic Snippet(int index, SpeakerMatch match) => new(
        1,
        index,
        2,
        true,
        TimeSpan.Zero,
        TimeSpan.FromSeconds(1),
        16_000,
        1000,
        0,
        float.NaN,
        null,
        match,
        false,
        null);

    private static SpeakerMatch Match(string personId, double score, double margin) => new(
        SpeakerIdentityDecision.Unknown,
        personId,
        personId,
        score,
        score - margin,
        margin,
        0);
}
