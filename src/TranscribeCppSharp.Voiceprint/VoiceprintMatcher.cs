namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>Cosine matching against local voiceprints. No identity claim beyond score + margin.</summary>
public static class VoiceprintMatcher
{
    /// <summary>Only local schema version supported by matcher. No migration.</summary>
    public const string SupportedSchemaVersion = "1";

    /// <summary>Matches one embedding. Caller must re-verify ambiguity.</summary>
    public static SpeakerMatch Match(
        float[] embedding,
        string embeddingModelId,
        IReadOnlyList<Voiceprint> voiceprints,
        AmbiguityPolicy policy,
        SpeakerEnrollmentAggregation enrollmentAggregation = SpeakerEnrollmentAggregation.Max,
        VoiceprintScoreNormalization scoreNormalization = VoiceprintScoreNormalization.None)
        => MatchWithRechecks(embedding, embeddingModelId, voiceprints, policy, recheckEmbeddings: [], enrollmentAggregation, scoreNormalization);

    /// <summary>
    /// Matches original plus caller-supplied recheck embeddings, up to
    /// <see cref="AmbiguityPolicy.MaxRechecks"/>. Rechecking is bounded and explicit;
    /// no native re-verification hook exists.
    /// </summary>
    public static SpeakerMatch MatchWithRechecks(
        float[] embedding,
        string embeddingModelId,
        IReadOnlyList<Voiceprint> voiceprints,
        AmbiguityPolicy policy,
        IReadOnlyList<float[]> recheckEmbeddings,
        SpeakerEnrollmentAggregation enrollmentAggregation = SpeakerEnrollmentAggregation.Max,
        VoiceprintScoreNormalization scoreNormalization = VoiceprintScoreNormalization.None)
        => MatchWithRechecksDetailed(embedding, embeddingModelId, voiceprints, policy, recheckEmbeddings, enrollmentAggregation, scoreNormalization).Best;

    /// <summary>Returns the same bounded decision plus every evaluated snippet match.</summary>
    public static VoiceprintMatchDetail MatchWithRechecksDetailed(
        float[] embedding,
        string embeddingModelId,
        IReadOnlyList<Voiceprint> voiceprints,
        AmbiguityPolicy policy,
        IReadOnlyList<float[]> recheckEmbeddings,
        SpeakerEnrollmentAggregation enrollmentAggregation = SpeakerEnrollmentAggregation.Max,
        VoiceprintScoreNormalization scoreNormalization = VoiceprintScoreNormalization.None)
    {
        ArgumentNullException.ThrowIfNull(embedding);
        ArgumentException.ThrowIfNullOrWhiteSpace(embeddingModelId);
        ArgumentNullException.ThrowIfNull(voiceprints);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(recheckEmbeddings);
        policy.Validate();
        if (!Enum.IsDefined(enrollmentAggregation))
        {
            throw new ArgumentOutOfRangeException(nameof(enrollmentAggregation));
        }

        if (!Enum.IsDefined(scoreNormalization))
        {
            throw new ArgumentOutOfRangeException(nameof(scoreNormalization));
        }

        var candidates = new List<float[]> { embedding };
        candidates.AddRange(recheckEmbeddings.Where(e => e is not null).Take(policy.MaxRechecks));

        SpeakerMatch best = SpeakerMatch.Unknown();
        var snippetMatches = new List<VoiceprintSnippetMatch>();
        int winningSnippetIndex = -1;
        int reverifiedCount = 0;

        for (int snippetIndex = 0; snippetIndex < candidates.Count; snippetIndex++)
        {
            float[] candidate = candidates[snippetIndex];
            if (candidate.Length == 0)
            {
                continue;
            }

            if (reverifiedCount > 0 || !ReferenceEquals(candidate, embedding))
            {
                reverifiedCount++;
            }

            SpeakerMatch current = MatchOnce(candidate, embeddingModelId, voiceprints, policy, reverifiedCount, enrollmentAggregation, scoreNormalization);
            snippetMatches.Add(new VoiceprintSnippetMatch(snippetIndex, current));
            if (IsBetter(current, best))
            {
                best = current with { ReverifiedCount = reverifiedCount };
                winningSnippetIndex = snippetIndex;
            }
        }

        return new VoiceprintMatchDetail(
            best with { ReverifiedCount = reverifiedCount },
            snippetMatches,
            winningSnippetIndex);
    }

    private static SpeakerMatch MatchOnce(
        float[] embedding,
        string embeddingModelId,
        IReadOnlyList<Voiceprint> voiceprints,
        AmbiguityPolicy policy,
        int reverifiedCount,
        SpeakerEnrollmentAggregation enrollmentAggregation,
        VoiceprintScoreNormalization scoreNormalization)
    {
        ValidateFinite(embedding);

        List<(string PersonId, string DisplayName, double Score)> scores =
            CollectScores(voiceprints, embedding, embeddingModelId, enrollmentAggregation);
        if (scores.Count == 0)
        {
            return SpeakerMatch.Unknown(reverifiedCount);
        }

        List<(string PersonId, string DisplayName, double Score)> ordered = OrderScores(scores);
        double bestScore = ordered[0].Score;
        double secondBest = ordered.Count > 1 ? ordered[1].Score : double.NaN;
        double margin = ordered.Count > 1 ? bestScore - secondBest : double.PositiveInfinity;
        NormalizationSummary normalization = ComputeNormalization(ordered, scoreNormalization);

        double decisionScore = normalization.NormalizedBest ?? bestScore;
        double decisionMargin = normalization.NormalizedMargin ?? margin;
        SpeakerIdentityDecision decision = Decide(decisionScore, decisionMargin, policy);

        return new SpeakerMatch(
            decision,
            ordered[0].PersonId,
            ordered[0].DisplayName,
            bestScore,
            secondBest,
            margin,
            reverifiedCount)
        {
            NormalizedBestScore = normalization.NormalizedBest,
            NormalizedSecondBestScore = normalization.NormalizedSecond,
            NormalizedMargin = normalization.NormalizedMargin,
            CohortMean = normalization.CohortMean,
            CohortStdDev = normalization.CohortStdDev,
        };
    }

    private static List<(string PersonId, string DisplayName, double Score)> CollectScores(
        IReadOnlyList<Voiceprint> voiceprints,
        float[] embedding,
        string embeddingModelId,
        SpeakerEnrollmentAggregation enrollmentAggregation)
    {
        var scores = new List<(string PersonId, string DisplayName, double Score)>();
        foreach (Voiceprint voiceprint in voiceprints)
        {
            if (voiceprint is null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(voiceprint.SchemaVersion))
            {
                throw new ArgumentException("Voiceprint SchemaVersion is required.", nameof(voiceprints));
            }

            (string PersonId, string DisplayName, double Score)? score =
                ScoreVoiceprint(voiceprint, embedding, embeddingModelId, enrollmentAggregation);
            if (score is { } value)
            {
                scores.Add(value);
            }
        }

        return scores;
    }

    private static (string PersonId, string DisplayName, double Score)? ScoreVoiceprint(
        Voiceprint voiceprint,
        float[] embedding,
        string embeddingModelId,
        SpeakerEnrollmentAggregation enrollmentAggregation)
    {
        if (!IsSupportedVoiceprint(voiceprint, embedding, embeddingModelId))
        {
            return null;
        }

        List<double> personScores = CollectPersonScores(voiceprint.Embeddings, embedding);
        if (personScores.Count == 0)
        {
            return null;
        }

        return (voiceprint.PersonId, voiceprint.DisplayName, AggregateScores(personScores, enrollmentAggregation));
    }

    private static bool IsSupportedVoiceprint(Voiceprint voiceprint, float[] embedding, string embeddingModelId)
        => string.Equals(voiceprint.SchemaVersion, SupportedSchemaVersion, StringComparison.Ordinal)
            && voiceprint.Dimension == embedding.Length
            && voiceprint.Embeddings is { Count: > 0 }
            && string.Equals(voiceprint.EmbeddingModelId, embeddingModelId, StringComparison.Ordinal);

    private static List<double> CollectPersonScores(IReadOnlyList<float[]> samples, float[] embedding)
    {
        var personScores = new List<double>();
        foreach (float[] sample in samples)
        {
            if (sample is null || sample.Length != embedding.Length)
            {
                continue;
            }

            personScores.Add(Cosine(embedding, sample));
        }

        return personScores;
    }

    private static double AggregateScores(List<double> personScores, SpeakerEnrollmentAggregation enrollmentAggregation)
    {
        if (enrollmentAggregation == SpeakerEnrollmentAggregation.Mean)
        {
            return personScores.Average();
        }

        if (enrollmentAggregation == SpeakerEnrollmentAggregation.Median)
        {
            return Median(personScores);
        }

        return personScores.Max();
    }

    private static List<(string PersonId, string DisplayName, double Score)> OrderScores(
        List<(string PersonId, string DisplayName, double Score)> scores)
        => scores
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.PersonId, StringComparer.Ordinal)
            .ToList();

    private static NormalizationSummary ComputeNormalization(
        List<(string PersonId, string DisplayName, double Score)> ordered,
        VoiceprintScoreNormalization scoreNormalization)
    {
        if (scoreNormalization != VoiceprintScoreNormalization.ASNorm || ordered.Count < 4)
        {
            return default;
        }

        List<(string PersonId, string DisplayName, double Score)> cohort = ordered.Skip(1).ToList();
        double cohortMean = cohort.Average(item => item.Score);
        double variance = cohort.Sum(item => (item.Score - cohortMean) * (item.Score - cohortMean)) / cohort.Count;
        double cohortStdDev = Math.Sqrt(variance);
        if (cohortStdDev <= 1e-6)
        {
            return new NormalizationSummary(null, null, null, cohortMean, cohortStdDev);
        }

        double normalizedBest = Logistic((ordered[0].Score - cohortMean) / cohortStdDev);
        double normalizedSecond = Logistic((ordered[1].Score - cohortMean) / cohortStdDev);
        return new NormalizationSummary(
            normalizedBest,
            normalizedSecond,
            normalizedBest - normalizedSecond,
            cohortMean,
            cohortStdDev);
    }

    private static SpeakerIdentityDecision Decide(double decisionScore, double decisionMargin, AmbiguityPolicy policy)
    {
        if (decisionScore >= policy.MinScore && decisionMargin >= policy.MinMargin)
        {
            return SpeakerIdentityDecision.Known;
        }

        if (decisionScore >= policy.MinScore)
        {
            return SpeakerIdentityDecision.Ambiguous;
        }

        return SpeakerIdentityDecision.Unknown;
    }

    private static bool IsBetter(SpeakerMatch current, SpeakerMatch best)
    {
        int currentRank = DecisionRank(current.Decision);
        int bestRank = DecisionRank(best.Decision);
        if (currentRank != bestRank)
        {
            return currentRank > bestRank;
        }

        if (double.IsNaN(current.EffectiveScore))
        {
            return false;
        }

        if (double.IsNaN(best.EffectiveScore))
        {
            return true;
        }

        if (Math.Abs(current.EffectiveScore - best.EffectiveScore) > double.Epsilon)
        {
            return current.EffectiveScore > best.EffectiveScore;
        }

        if (double.IsNaN(current.EffectiveMargin))
        {
            return false;
        }

        if (double.IsNaN(best.EffectiveMargin))
        {
            return true;
        }

        return current.EffectiveMargin > best.EffectiveMargin;
    }

    private static int DecisionRank(SpeakerIdentityDecision decision) => decision switch
    {
        SpeakerIdentityDecision.Known => 2,
        SpeakerIdentityDecision.Ambiguous => 1,
        _ => 0,
    };

    private static double Logistic(double value)
    {
        if (value >= 0)
        {
            double exp = Math.Exp(-value);
            return 1.0 / (1.0 + exp);
        }

        double positiveExp = Math.Exp(value);
        return positiveExp / (1.0 + positiveExp);
    }

    private static double Median(List<double> values)
    {
        double[] sorted = values.OrderBy(value => value).ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + sorted[middle]) / 2.0;
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0.0;
        double normA = 0.0;
        double normB = 0.0;

        for (int i = 0; i < a.Length; i++)
        {
            double x = a[i];
            double y = b[i];
            dot += x * y;
            normA += x * x;
            normB += y * y;
        }

        if (normA <= 0.0 || normB <= 0.0)
        {
            return -1.0;
        }

        return dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
    }

    private static void ValidateFinite(float[] values)
    {
        if (values.Any(v => !float.IsFinite(v)))
        {
            throw new ArgumentException("Embedding contains NaN or infinity.", nameof(values));
        }
    }

    private readonly record struct NormalizationSummary(
        double? NormalizedBest,
        double? NormalizedSecond,
        double? NormalizedMargin,
        double? CohortMean,
        double? CohortStdDev);
}
