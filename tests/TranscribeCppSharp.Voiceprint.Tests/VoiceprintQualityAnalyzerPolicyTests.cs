using System;
using TranscribeCppSharp.Voiceprint;
using Xunit;

namespace TranscribeCppSharp.Voiceprint.Tests;

/// <summary>
/// Policy branches of the quality analyzer: single-sample reports, relaxed
/// model/dimension requirements, norm boundaries and pairwise boundaries.
/// </summary>
public sealed class VoiceprintQualityAnalyzerPolicyTests
{
    [Fact]
    public void SingleSampleReportsPairwiseAndSelfMatchOnlyWhenRequired()
    {
        Voiceprint voiceprint = Print([[1f, 0f]]);
        var strict = new VoiceprintQualityPolicy(MinMeanPairwiseCosine: 0.5, MinSelfMatch: 0.5);

        VoiceprintQuality rejected = VoiceprintQualityAnalyzer.Analyze(voiceprint, strict);
        Assert.False(rejected.Passed);
        Assert.Contains("pairwise", rejected.Reason);
        Assert.Contains("self-match", rejected.Reason);

        VoiceprintQuality relaxed = VoiceprintQualityAnalyzer.Analyze(
            voiceprint,
            strict with
            {
                MinMeanPairwiseCosine = double.NegativeInfinity,
                MinSelfMatch = double.NegativeInfinity,
            });

        Assert.True(relaxed.Passed, relaxed.Reason);
        Assert.DoesNotContain("pairwise", relaxed.Reason);
        Assert.DoesNotContain("self-match", relaxed.Reason);
    }

    [Fact]
    public void ModelRequirementCanBeRelaxedButASampleDimensionMismatchAlwaysFails()
    {
        Voiceprint noModel = Print([[1f, 0f]], modelId: string.Empty);
        var requireModel = new VoiceprintQualityPolicy(RequireSameModel: true);

        VoiceprintQuality modelRejected = VoiceprintQualityAnalyzer.Analyze(noModel, requireModel);
        Assert.False(modelRejected.SameModel);
        Assert.Contains("model", modelRejected.Reason);

        VoiceprintQuality modelRelaxed = VoiceprintQualityAnalyzer.Analyze(
            noModel,
            requireModel with { RequireSameModel = false });
        Assert.True(modelRelaxed.Passed, modelRelaxed.Reason);
        Assert.False(modelRelaxed.SameModel);

        // A sample whose length does not match the declared dimension is
        // excluded from the pairwise math and always fails, whatever
        // RequireSameDimension says. The flag only gates the final metadata
        // check, which is already false here.
        Voiceprint wrongDimension = Print([[1f, 0f, 0f]], dimension: 2);
        var requireDimension = new VoiceprintQualityPolicy(RequireSameDimension: true);

        VoiceprintQuality dimensionRejected = VoiceprintQualityAnalyzer.Analyze(wrongDimension, requireDimension);
        Assert.False(dimensionRejected.SameDimension);
        Assert.Contains("dimension", dimensionRejected.Reason);

        VoiceprintQuality dimensionRelaxed = VoiceprintQualityAnalyzer.Analyze(
            wrongDimension,
            requireDimension with { RequireSameDimension = false });
        Assert.False(dimensionRelaxed.Passed);
        Assert.Contains("dimension", dimensionRelaxed.Reason);
    }

    [Fact]
    public void RequiredDimensionMismatchFails()
    {
        Voiceprint voiceprint = Print([[1f, 0f]], dimension: 2);

        VoiceprintQuality quality = VoiceprintQualityAnalyzer.Analyze(
            voiceprint,
            new VoiceprintQualityPolicy(RequiredDimension: 3));

        Assert.False(quality.Passed);
        Assert.False(quality.SameDimension);
        Assert.Contains("dimension", quality.Reason);
    }

    [Fact]
    public void NormAndSourceCountBoundariesAreInclusive()
    {
        Voiceprint atBoundary = Print([[2f, 0f]]);
        var boundaryPolicy = new VoiceprintQualityPolicy(MinNorm: 2.0, MaxNorm: 2.0);
        Assert.True(VoiceprintQualityAnalyzer.Analyze(atBoundary, boundaryPolicy).Passed);

        Voiceprint tooHigh = Print([[2.1f, 0f]]);
        VoiceprintQuality high = VoiceprintQualityAnalyzer.Analyze(
            tooHigh,
            new VoiceprintQualityPolicy(MaxNorm: 2.0));
        Assert.False(high.Passed);
        Assert.Contains("max-norm", high.Reason);

        Voiceprint tooLow = Print([[1.9f, 0f]]);
        VoiceprintQuality low = VoiceprintQualityAnalyzer.Analyze(
            tooLow,
            new VoiceprintQualityPolicy(MinNorm: 2.0));
        Assert.False(low.Passed);
        Assert.Contains("min-norm", low.Reason);

        Voiceprint oneSource = Print([[1f, 0f]], sourceCount: 1);
        VoiceprintQuality source = VoiceprintQualityAnalyzer.Analyze(
            oneSource,
            new VoiceprintQualityPolicy(MinSourceSampleCount: 2));
        Assert.Contains("source-sample-count", source.Reason);

        VoiceprintQuality count = VoiceprintQualityAnalyzer.Analyze(
            Print([[1f, 0f]]),
            new VoiceprintQualityPolicy(MinEmbeddingCount: 2));
        Assert.Contains("embedding-count", count.Reason);
    }

    [Fact]
    public void PairwiseSelfMatchAndOutlierBoundariesAreInclusive()
    {
        Voiceprint identical = Print([[1f, 0f], [1f, 0f]]);
        var boundaryPolicy = new VoiceprintQualityPolicy(
            MinEmbeddingCount: 2,
            MinMeanPairwiseCosine: 1.0,
            MinSelfMatch: 1.0,
            MaxOutlierScore: 0.0);

        Assert.True(VoiceprintQualityAnalyzer.Analyze(identical, boundaryPolicy).Passed);

        Voiceprint orthogonal = Print([[1f, 0f], [0f, 1f]]);
        VoiceprintQuality failed = VoiceprintQualityAnalyzer.Analyze(
            orthogonal,
            new VoiceprintQualityPolicy(
                MinEmbeddingCount: 2,
                MinMeanPairwiseCosine: 0.1,
                MinSelfMatch: 0.1,
                MaxOutlierScore: 0.2));

        Assert.False(failed.Passed);
        Assert.Contains("pairwise", failed.Reason);
        Assert.Contains("self-match", failed.Reason);
        Assert.Contains("outlier", failed.Reason);
    }

    private static Voiceprint Print(
        float[][] embeddings,
        string modelId = "model-v1",
        int dimension = 2,
        int sourceCount = 1) => new(
            "p1",
            "Alice",
            modelId,
            dimension,
            embeddings,
            DateTimeOffset.UnixEpoch,
            sourceCount);
}
