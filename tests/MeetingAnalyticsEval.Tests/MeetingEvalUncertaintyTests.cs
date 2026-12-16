namespace MeetingAnalyticsEval.Tests;

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeetingAnalyticsEval;
using Xunit;

public sealed class MeetingEvalUncertaintyTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    [Fact]
    public void SummaryCarriesDeterministicClusteredIntervals()
    {
        var meetings = new List<MeetingEvalResult>();
        for (int i = 0; i < 8; i++)
        {
            meetings.Add(Meeting(
                $"meeting-{i}",
                trueAccept: 2,
                falseAccept: i == 0 ? 1 : 0,
                falseReject: i == 1 ? 1 : 0,
                trueReject: 2,
                unknown: 1,
                unknownRejected: 1));
        }

        MeetingEvalSummary first = MeetingEvalEvaluator.Summarize(meetings);
        MeetingEvalSummary second = MeetingEvalEvaluator.Summarize(meetings);
        MeetingEvalUncertainty uncertainty = Assert.IsType<MeetingEvalUncertainty>(first.Uncertainty);

        Assert.Equal(uncertainty, second.Uncertainty);
        Assert.Equal(MeetingEvalIntervals.DefaultLevel, uncertainty.Level);
        Assert.Equal(8, uncertainty.MeetingCount);
        Assert.Equal(MeetingEvalIntervals.DefaultReplicates, uncertainty.BootstrapReplicates);
        Assert.Equal(MeetingEvalIntervals.DefaultSeed, uncertainty.BootstrapSeed);
        Assert.Equal("meeting", uncertainty.ClusterUnit);
        Assert.Contains("Cluster bootstrap", uncertainty.Method);

        Assert.True(uncertainty.Far.ClusterBootstrap.IsDefined);
        Assert.True(uncertainty.Frr.ClusterBootstrap.IsDefined);
        Assert.True(uncertainty.UnknownRejectionRate.ClusterBootstrap.IsDefined);
        Assert.True(uncertainty.Accuracy.ClusterBootstrap.IsDefined);
        Assert.InRange(first.Far, uncertainty.Far.ClusterBootstrap.Lower, uncertainty.Far.ClusterBootstrap.Upper);
        Assert.InRange(first.Frr, uncertainty.Frr.ClusterBootstrap.Lower, uncertainty.Frr.ClusterBootstrap.Upper);
        Assert.InRange(
            first.UnknownRejectionRate,
            uncertainty.UnknownRejectionRate.ClusterBootstrap.Lower,
            uncertainty.UnknownRejectionRate.ClusterBootstrap.Upper);
        Assert.InRange(first.Accuracy, uncertainty.Accuracy.ClusterBootstrap.Lower, uncertainty.Accuracy.ClusterBootstrap.Upper);
    }

    [Fact]
    public void NoObservedErrorStillHasNonZeroIndependentWilsonUpperBound()
    {
        var meetings = new List<MeetingEvalResult>();
        for (int i = 0; i < 8; i++)
        {
            meetings.Add(Meeting(
                $"meeting-{i}",
                trueAccept: 1,
                falseAccept: 0,
                falseReject: 0,
                trueReject: i == 7 ? 1 : 2));
        }

        MeetingEvalSummary summary = MeetingEvalEvaluator.Summarize(meetings);
        MeetingEvalUncertainty uncertainty = Assert.IsType<MeetingEvalUncertainty>(summary.Uncertainty);

        Assert.Equal(0, summary.Far);
        Assert.Equal(new MeetingEvalInterval(0, 0), uncertainty.Far.ClusterBootstrap);
        Assert.Equal(0, uncertainty.Far.IndependentWilson.Lower);
        Assert.InRange(uncertainty.Far.IndependentWilson.Upper, 0.20388, 0.20389);
    }

    [Fact]
    public void ClusterUnitIsMeetingNotIndividualTrial()
    {
        var spread = new List<MeetingEvalResult>();
        var concentrated = new List<MeetingEvalResult>();
        for (int i = 0; i < 8; i++)
        {
            spread.Add(Meeting(
                $"spread-{i}",
                trueAccept: 2,
                falseAccept: 1,
                falseReject: 0,
                trueReject: 9));
            int falseAccept = i < 2 ? 4 : 0;
            concentrated.Add(Meeting(
                $"concentrated-{i}",
                trueAccept: 2,
                falseAccept: falseAccept,
                falseReject: 0,
                trueReject: 10 - falseAccept));
        }

        MeetingEvalSummary spreadSummary = MeetingEvalEvaluator.Summarize(spread);
        MeetingEvalSummary concentratedSummary = MeetingEvalEvaluator.Summarize(concentrated);
        MeetingEvalRateUncertainty spreadFar = Assert.IsType<MeetingEvalUncertainty>(spreadSummary.Uncertainty).Far;
        MeetingEvalRateUncertainty concentratedFar = Assert.IsType<MeetingEvalUncertainty>(concentratedSummary.Uncertainty).Far;

        Assert.Equal(0.1, spreadSummary.Far, precision: 10);
        Assert.Equal(0.1, concentratedSummary.Far, precision: 10);
        Assert.Equal(0.1, spreadFar.ClusterBootstrap.Lower, precision: 10);
        Assert.Equal(0.1, spreadFar.ClusterBootstrap.Upper, precision: 10);
        Assert.True(concentratedFar.ClusterBootstrap.IsDefined);
        Assert.InRange(0.1, concentratedFar.ClusterBootstrap.Lower, concentratedFar.ClusterBootstrap.Upper);
        Assert.True(
            concentratedFar.ClusterBootstrap.Upper - concentratedFar.ClusterBootstrap.Lower > 0.05,
            "Concentrating the same errors in two meetings must widen the meeting-level interval.");
        Assert.Equal(spreadFar.IndependentWilson, concentratedFar.IndependentWilson);
    }

    [Fact]
    public void OneMeetingHasUndefinedClusterBootstrapButDefinedIndependentWilson()
    {
        MeetingEvalResult meeting = Meeting(
            "solo",
            trueAccept: 1,
            falseAccept: 0,
            falseReject: 1,
            trueReject: 1,
            unknown: 1,
            unknownRejected: 1);

        MeetingEvalSummary summary = MeetingEvalEvaluator.Summarize([meeting]);
        MeetingEvalUncertainty uncertainty = Assert.IsType<MeetingEvalUncertainty>(summary.Uncertainty);

        Assert.Equal(1, uncertainty.MeetingCount);
        Assert.False(uncertainty.Far.ClusterBootstrap.IsDefined);
        Assert.True(uncertainty.Far.IndependentWilson.IsDefined);
        Assert.False(uncertainty.Frr.ClusterBootstrap.IsDefined);
        Assert.False(uncertainty.DiarizationDer.IsDefined);
    }

    [Fact]
    public void EmptyCorpusProducesUndefinedIntervals()
    {
        MeetingEvalUncertainty uncertainty = MeetingEvalIntervals.Compute([]);

        Assert.Equal(0, uncertainty.MeetingCount);
        Assert.False(uncertainty.Far.ClusterBootstrap.IsDefined);
        Assert.False(uncertainty.Far.IndependentWilson.IsDefined);
        Assert.False(uncertainty.DiarizationDer.IsDefined);
    }

    [Fact]
    public void HigherConfidenceLevelWidensIntervals()
    {
        var meetings = new List<MeetingEvalResult>();
        for (int i = 0; i < 8; i++)
        {
            meetings.Add(Meeting(
                $"meeting-{i}",
                trueAccept: 2,
                falseAccept: i == 0 ? 1 : 0,
                falseReject: i == 1 ? 1 : 0,
                trueReject: 9));
        }

        MeetingEvalUncertainty ninetyFive = MeetingEvalIntervals.Compute(meetings, level: 0.95);
        MeetingEvalUncertainty ninetyNine = MeetingEvalIntervals.Compute(meetings, level: 0.99);

        Assert.True(ninetyNine.Far.ClusterBootstrap.Lower <= ninetyFive.Far.ClusterBootstrap.Lower);
        Assert.True(ninetyNine.Far.ClusterBootstrap.Upper >= ninetyFive.Far.ClusterBootstrap.Upper);
        Assert.True(ninetyNine.Far.IndependentWilson.Lower <= ninetyFive.Far.IndependentWilson.Lower);
        Assert.True(ninetyNine.Far.IndependentWilson.Upper >= ninetyFive.Far.IndependentWilson.Upper);
    }

    [Fact]
    public void DiarizationIntervalUsesClusterBootstrapOverMeetings()
    {
        var meetings = new List<MeetingEvalResult>
        {
            Meeting("a", 1, 0, 0, 1, diarization: Diarization(100, 10, 2, 3)),
            Meeting("b", 1, 0, 0, 1, diarization: Diarization(100, 20, 3, 5)),
        };

        MeetingEvalSummary summary = MeetingEvalEvaluator.Summarize(meetings);
        MeetingEvalUncertainty uncertainty = Assert.IsType<MeetingEvalUncertainty>(summary.Uncertainty);

        Assert.Equal(0.215, summary.DiarizationDer, precision: 10);
        Assert.True(uncertainty.DiarizationDer.IsDefined);
        Assert.InRange(summary.DiarizationDer, uncertainty.DiarizationDer.Lower, uncertainty.DiarizationDer.Upper);
    }

    [Fact]
    public void SummaryArtifactsIncludeUncertainty()
    {
        MeetingEvalResult meeting = Meeting("m", 1, 0, 0, 1, diarization: Diarization(10, 1, 0, 0));
        MeetingEvalSummary summary = MeetingEvalEvaluator.Summarize([meeting]);
        string json = JsonSerializer.Serialize(summary, JsonOptions);
        string csv = MeetingEvalCsv.Write(summary);

        Assert.Contains("\"uncertainty\"", json);
        Assert.Contains("\"clusterBootstrap\"", json);
        Assert.Contains("\"independentWilson\"", json);
        Assert.Contains("\"diarizationDer\"", json);
        Assert.Contains("FarClusterLower", csv);
        Assert.Contains("DiarizationDerClusterUpper", csv);
        Assert.Contains("AccuracyWilsonUpper", csv);
    }

    private static MeetingEvalResult Meeting(
        string id,
        int trueAccept,
        int falseAccept,
        int falseReject,
        int trueReject,
        int unknown = 0,
        int unknownRejected = 0,
        MeetingEvalDiarizationResult? diarization = null)
    {
        int evaluated = trueAccept + falseAccept + falseReject + trueReject;
        return new MeetingEvalResult(
            id,
            $"{id}.wav",
            "fr",
            "ecological",
            60_000,
            evaluated,
            evaluated,
            trueAccept + falseReject,
            falseAccept + trueReject,
            unknown,
            trueAccept,
            trueAccept,
            falseAccept,
            falseReject,
            trueReject,
            unknownRejected,
            0,
            10,
            12,
            [],
            diarization);
    }

    private static MeetingEvalDiarizationResult Diarization(
        double referenceSeconds,
        double missed,
        double falseAlarm,
        double confusion) => new(
            1,
            1,
            0,
            0,
            referenceSeconds,
            referenceSeconds - missed,
            missed,
            falseAlarm,
            confusion,
            0,
            0,
            []);
}
