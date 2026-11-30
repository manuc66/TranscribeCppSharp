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

            if (!string.Equals(voiceprint.SchemaVersion, SupportedSchemaVersion, StringComparison.Ordinal))
            {
                continue; // no migration; unsupported schema cannot match
            }

            if (voiceprint.Dimension != embedding.Length || voiceprint.Embeddings is null || voiceprint.Embeddings.Count == 0)
            {
                continue;
            }

            if (!string.Equals(voiceprint.EmbeddingModelId, embeddingModelId, StringComparison.Ordinal))
            {
                continue;
            }

            var personScores = new List<double>();
            foreach (float[] sample in voiceprint.Embeddings)
            {
                if (sample is null || sample.Length != embedding.Length)
                {
                    continue;
                }

                personScores.Add(Cosine(embedding, sample));
            }

            if (personScores.Count > 0)
            {
                double score = enrollmentAggregation switch
                {
                    SpeakerEnrollmentAggregation.Mean => personScores.Average(),
                    SpeakerEnrollmentAggregation.Median => Median(personScores),
                    _ => personScores.Max(),
                };
                scores.Add((voiceprint.PersonId, voiceprint.DisplayName, score));
            }
        }

        if (scores.Count == 0)
        {
            return SpeakerMatch.Unknown(reverifiedCount);
        }

        List<(string PersonId, string DisplayName, double Score)> ordered = scores
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.PersonId, StringComparer.Ordinal)
            .ToList();

        double bestScore = ordered[0].Score;
        double secondBest = ordered.Count > 1 ? ordered[1].Score : double.NaN;
        double margin = ordered.Count > 1 ? bestScore - secondBest : double.PositiveInfinity;
        double? normalizedBest = null;
        double? normalizedSecond = null;
        double? normalizedMargin = null;
        double? cohortMean = null;
        double? cohortStdDev = null;

        if (scoreNormalization == VoiceprintScoreNormalization.ASNorm && ordered.Count >= 4)
        {
            List<(string PersonId, string DisplayName, double Score)> cohort = ordered.Skip(1).ToList();
            cohortMean = cohort.Average(item => item.Score);
            double variance = cohort.Sum(item => (item.Score - cohortMean.Value) * (item.Score - cohortMean.Value)) / cohort.Count;
            cohortStdDev = Math.Sqrt(variance);
            if (cohortStdDev > 1e-6)
            {
                normalizedBest = Logistic((bestScore - cohortMean.Value) / cohortStdDev.Value);
                normalizedMargin = double.PositiveInfinity;
                if (ordered.Count > 1)
                {
                    normalizedSecond = Logistic((secondBest - cohortMean.Value) / cohortStdDev.Value);
                    normalizedMargin = normalizedBest.Value - normalizedSecond.Value;
                }
            }
        }

        double decisionScore = normalizedBest ?? bestScore;
        double decisionMargin = normalizedMargin ?? margin;
        bool known = decisionScore >= policy.MinScore && decisionMargin >= policy.MinMargin;
        SpeakerIdentityDecision decision = known
            ? SpeakerIdentityDecision.Known
            : decisionScore >= policy.MinScore
                ? SpeakerIdentityDecision.Ambiguous
                : SpeakerIdentityDecision.Unknown;

        return new SpeakerMatch(
            decision,
            ordered[0].PersonId,
            ordered[0].DisplayName,
            bestScore,
            secondBest,
            margin,
            reverifiedCount)
        {
            NormalizedBestScore = normalizedBest,
            NormalizedSecondBestScore = normalizedSecond,
            NormalizedMargin = normalizedMargin,
            CohortMean = cohortMean,
            CohortStdDev = cohortStdDev,
        };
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
        foreach (float value in values)
        {
            if (!float.IsFinite(value))
            {
                throw new ArgumentException("Embedding contains NaN or infinity.", nameof(values));
            }
        }
    }
}
