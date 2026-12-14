namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>Measures embedding-set quality. No identity verification, no `PersonCorrect`.</summary>
public static class VoiceprintQualityAnalyzer
{
    private const string DimensionReason = "dimension";

    /// <summary>Analyzes finite norms, self-consistency, outliers. No audio re-reading.</summary>
    public static VoiceprintQuality Analyze(Voiceprint voiceprint, VoiceprintQualityPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(voiceprint);
        policy ??= new VoiceprintQualityPolicy();
        policy.Validate();

        List<float[]> samples = voiceprint.Embeddings?.Where(e => e is not null).ToList() ?? [];
        int dimension = voiceprint.Dimension;
        var reasons = new List<string>();

        SampleSet set = CollectSamples(samples, dimension, policy, reasons);
        AddStructuralReasons(reasons, dimension, policy, set);
        bool sameModel = AddModelReason(reasons, voiceprint, policy);
        AddCountReasons(reasons, samples.Count, voiceprint.SourceSampleCount, policy);

        NormSummary norms = SummarizeNorms(set.Norms);
        AddNormReasons(reasons, set.Norms.Count, norms, policy);

        // Compute pairwise + outlier over normalized valid-dimension samples.
        List<double[]> valid = SelectValidSamples(set.Normalized, samples, dimension);
        double meanPairwise = AddPairwiseReasons(reasons, valid, policy.MinMeanPairwiseCosine);
        (double minSelfMatch, double maxOutlier) = AddConsistencyReasons(reasons, valid, dimension, policy);

        return new VoiceprintQuality(
            reasons.Count == 0,
            JoinReasons(reasons),
            dimension,
            samples.Count,
            voiceprint.SourceSampleCount,
            set.Finite,
            sameModel,
            set.SameDimension,
            norms.Min,
            norms.Max,
            norms.Mean,
            meanPairwise,
            minSelfMatch,
            maxOutlier,
            voiceprint.EmbeddingModelId);
    }

    private static SampleSet CollectSamples(
        List<float[]> samples,
        int dimension,
        VoiceprintQualityPolicy policy,
        List<string> reasons)
    {
        var set = new SampleSet();
        if (samples.Count == 0)
        {
            reasons.Add("no-embeddings");
            set.Finite = false;
            set.SameDimension = false;
        }

        foreach (float[] sample in samples)
        {
            if (!MatchesDimension(sample, dimension, policy))
            {
                set.SameDimension = false;
                reasons.Add(DimensionReason);
                continue;
            }

            AccumulateSample(set, sample);
        }

        return set;
    }

    private static bool MatchesDimension(float[] sample, int dimension, VoiceprintQualityPolicy policy)
        => sample.Length == dimension
            && (policy.RequiredDimension <= 0 || sample.Length == policy.RequiredDimension);

    private static void AccumulateSample(SampleSet set, float[] sample)
    {
        double norm = Math.Sqrt(ComputeSquaredNorm(sample, out bool sampleFinite));
        if (!sampleFinite || !double.IsFinite(norm))
        {
            set.Finite = false;
        }

        set.Norms.Add(norm);
        set.Normalized.Add(NormalizeSample(sample, norm, sampleFinite));
    }

    private static double ComputeSquaredNorm(float[] sample, out bool finite)
    {
        double norm = 0.0;
        finite = true;
        foreach (float value in sample)
        {
            if (float.IsFinite(value))
            {
                norm += value * value;
            }
            else
            {
                finite = false;
            }
        }

        return norm;
    }

    private static double[] NormalizeSample(float[] sample, double norm, bool sampleFinite)
    {
        if (!sampleFinite)
        {
            return new double[sample.Length];
        }

        return sample.Select(v => norm <= 0.0 ? 0.0 : v / norm).ToArray();
    }

    private static void AddStructuralReasons(
        List<string> reasons,
        int dimension,
        VoiceprintQualityPolicy policy,
        SampleSet set)
    {
        if (dimension <= 0)
        {
            reasons.Add(DimensionReason);
        }

        if (policy.RequiredDimension > 0 && dimension != policy.RequiredDimension)
        {
            reasons.Add(DimensionReason);
        }

        if (policy.RequireFinite && !set.Finite)
        {
            reasons.Add("non-finite");
        }

        if (policy.RequireSameDimension && !set.SameDimension)
        {
            reasons.Add(DimensionReason);
        }
    }

    private static bool AddModelReason(
        List<string> reasons,
        Voiceprint voiceprint,
        VoiceprintQualityPolicy policy)
    {
        bool sameModel = !string.IsNullOrWhiteSpace(voiceprint.EmbeddingModelId);
        if (policy.RequireSameModel && !sameModel)
        {
            reasons.Add("model");
        }

        return sameModel;
    }

    private static void AddCountReasons(
        List<string> reasons,
        int embeddingCount,
        int sourceSampleCount,
        VoiceprintQualityPolicy policy)
    {
        if (sourceSampleCount < policy.MinSourceSampleCount)
        {
            reasons.Add("source-sample-count");
        }

        if (embeddingCount < policy.MinEmbeddingCount)
        {
            reasons.Add("embedding-count");
        }
    }

    private static NormSummary SummarizeNorms(List<double> norms)
    {
        if (norms.Count == 0)
        {
            return default;
        }

        return new NormSummary(norms.Min(), norms.Max(), norms.Average());
    }

    private static void AddNormReasons(
        List<string> reasons,
        int normCount,
        NormSummary norms,
        VoiceprintQualityPolicy policy)
    {
        if (normCount == 0)
        {
            return;
        }

        if (norms.Min + 1e-12 < policy.MinNorm)
        {
            reasons.Add("min-norm");
        }

        if (norms.Max - 1e-12 > policy.MaxNorm)
        {
            reasons.Add("max-norm");
        }
    }

    private static List<double[]> SelectValidSamples(
        List<double[]> normalized,
        List<float[]> samples,
        int dimension)
        => normalized.Where((_, index) => IsValidSample(samples, index, dimension)).ToList();

    private static bool IsValidSample(List<float[]> samples, int index, int dimension)
        => index < samples.Count
            && samples[index].Length == dimension
            && samples[index].All(float.IsFinite);

    private static double AddPairwiseReasons(
        List<string> reasons,
        List<double[]> valid,
        double minMeanPairwiseCosine)
    {
        if (valid.Count < 2)
        {
            if (!double.IsNegativeInfinity(minMeanPairwiseCosine))
            {
                reasons.Add("pairwise");
            }

            return 1.0;
        }

        List<double> pairs = ComputePairwiseCoses(valid);
        double meanPairwise = pairs.Count == 0 ? 1.0 : pairs.Average();
        if (meanPairwise + 1e-12 < minMeanPairwiseCosine)
        {
            reasons.Add("pairwise");
        }

        return meanPairwise;
    }

    private static List<double> ComputePairwiseCoses(List<double[]> valid)
    {
        var pairs = new List<double>();
        for (int i = 0; i < valid.Count; i++)
        {
            for (int j = i + 1; j < valid.Count; j++)
            {
                pairs.Add(Cosine(valid[i], valid[j]));
            }
        }

        return pairs;
    }

    private static (double MinSelfMatch, double MaxOutlier) AddConsistencyReasons(
        List<string> reasons,
        List<double[]> valid,
        int dimension,
        VoiceprintQualityPolicy policy)
    {
        if (valid.Count < 2)
        {
            if (!double.IsNegativeInfinity(policy.MinSelfMatch))
            {
                reasons.Add("self-match");
            }

            return (1.0, 0.0);
        }

        double[] centroid = ComputeCentroid(valid, dimension);
        var selfMatches = new List<double>();
        var outliers = new List<double>();
        for (int i = 0; i < valid.Count; i++)
        {
            selfMatches.Add(Cosine(valid[i], CentroidWithout(valid, i, dimension)));
            outliers.Add(1.0 - Cosine(valid[i], centroid));
        }

        double minSelfMatch = selfMatches.Count == 0 ? 1.0 : selfMatches.Min();
        double maxOutlier = outliers.Count == 0 ? 0.0 : outliers.Max();
        if (minSelfMatch + 1e-12 < policy.MinSelfMatch)
        {
            reasons.Add("self-match");
        }

        if (maxOutlier - 1e-12 > policy.MaxOutlierScore)
        {
            reasons.Add("outlier");
        }

        return (minSelfMatch, maxOutlier);
    }

    private static double[] ComputeCentroid(List<double[]> valid, int dimension)
    {
        double[] centroid = new double[dimension];
        foreach (double[] sample in valid)
        {
            for (int i = 0; i < dimension; i++)
            {
                centroid[i] += sample[i];
            }
        }

        for (int i = 0; i < dimension; i++)
        {
            centroid[i] /= valid.Count;
        }

        return centroid;
    }

    private static double[] CentroidWithout(List<double[]> valid, int index, int dimension)
    {
        double[] others = new double[dimension];
        for (int k = 0; k < valid.Count; k++)
        {
            if (k == index)
            {
                continue;
            }

            for (int d = 0; d < dimension; d++)
            {
                others[d] += valid[k][d];
            }
        }

        for (int d = 0; d < dimension; d++)
        {
            others[d] /= valid.Count - 1;
        }

        return others;
    }

    private static string JoinReasons(List<string> reasons)
        => reasons.Count == 0 ? string.Empty : string.Join(',', reasons.Distinct(StringComparer.Ordinal));

    private static double Cosine(double[] a, double[] b)
    {
        double dot = 0.0;
        double normA = 0.0;
        double normB = 0.0;
        int length = Math.Min(a.Length, b.Length);

        for (int i = 0; i < length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }

        if (normA <= 0.0 || normB <= 0.0)
        {
            return -1.0;
        }

        return dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
    }

    private sealed class SampleSet
    {
        internal List<double> Norms { get; } = [];

        internal List<double[]> Normalized { get; } = [];

        internal bool Finite { get; set; } = true;

        internal bool SameDimension { get; set; } = true;
    }

    private readonly record struct NormSummary(double Min, double Max, double Mean);
}
