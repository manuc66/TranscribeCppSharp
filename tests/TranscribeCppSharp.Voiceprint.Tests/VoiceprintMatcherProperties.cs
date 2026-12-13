using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.Voiceprint;
using Xunit;

namespace TranscribeCppSharp.Voiceprint.Tests;

/// <summary>
/// Properties of the local voiceprint matcher: order, policy consistency,
/// aggregation and the bounded recheck path.
/// </summary>
/// <remarks>
/// The examples and safety tests pin the known cases. These hold for arbitrary
/// unit embeddings; only finite vectors are generated, because the matcher
/// rejects NaN and infinity explicitly.
/// </remarks>
public sealed class VoiceprintMatcherProperties
{
    private static readonly AmbiguityPolicy Policy = new(MinScore: 0.75, MinMargin: 0.10, MaxRechecks: 1);

    [Property(MaxTest = 300)]
    public bool DecisionMatchesThePolicy(int[] seeds)
    {
        Voiceprint[] prints = Prints(seeds);
        SpeakerMatch match = VoiceprintMatcher.Match(Unit(0), "model-v1", prints, Policy);

        switch (match.Decision)
        {
            case SpeakerIdentityDecision.Known:
                Assert.True(match.EffectiveScore >= Policy.MinScore);
                Assert.True(match.EffectiveMargin >= Policy.MinMargin);
                Assert.NotNull(match.PersonId);
                break;
            case SpeakerIdentityDecision.Ambiguous:
                Assert.True(match.EffectiveScore >= Policy.MinScore);
                Assert.True(match.EffectiveMargin < Policy.MinMargin);
                break;
            default:
                Assert.True(
                    double.IsNaN(match.EffectiveScore) || match.EffectiveScore < Policy.MinScore);
                if (double.IsNaN(match.BestScore))
                {
                    Assert.Null(match.PersonId);
                }

                break;
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool PermutingTheVoiceprintsDoesNotChangeTheResult(int[] seeds)
    {
        Voiceprint[] prints = Prints(seeds);
        SpeakerMatch normal = VoiceprintMatcher.Match(Unit(0), "model-v1", prints, Policy);
        SpeakerMatch reversed = VoiceprintMatcher.Match(Unit(0), "model-v1", prints.Reverse().ToArray(), Policy);

        Assert.Equal(normal.Decision, reversed.Decision);
        Assert.Equal(normal.PersonId, reversed.PersonId);
        Assert.Equal(normal.BestScore, reversed.BestScore, 12);
        Assert.Equal(normal.EffectiveMargin, reversed.EffectiveMargin, 12);

        return true;
    }

    [Property(MaxTest = 100)]
    public bool AWeakCandidateDoesNotStealAKnownMatch(int seed)
    {
        Voiceprint target = Print("p0", Unit(0));
        // 90..217 degrees: cosine with [1,0] is at most 0, so the margin stays.
        Voiceprint weak = Print("p1", Unit(90 + (seed & 0x7F)));

        SpeakerMatch match = VoiceprintMatcher.Match(Unit(0), "model-v1", [target, weak], Policy);

        Assert.Equal(SpeakerIdentityDecision.Known, match.Decision);
        Assert.Equal("p0", match.PersonId);
        return true;
    }

    [Property(MaxTest = 200)]
    public bool MaxAggregationIsAtLeastMeanAndMedian(int[] seeds)
    {
        float[][] embeddings = seeds.Take(6).Select(Unit).ToArray();
        if (embeddings.Length == 0)
        {
            return true;
        }

        Voiceprint print = Print("p0", embeddings);
        double max = VoiceprintMatcher.Match(
            Unit(0), "model-v1", [print], Policy, SpeakerEnrollmentAggregation.Max).BestScore;
        double mean = VoiceprintMatcher.Match(
            Unit(0), "model-v1", [print], Policy, SpeakerEnrollmentAggregation.Mean).BestScore;
        double median = VoiceprintMatcher.Match(
            Unit(0), "model-v1", [print], Policy, SpeakerEnrollmentAggregation.Median).BestScore;

        Assert.True(max >= mean - 1e-12);
        Assert.True(max >= median - 1e-12);
        return true;
    }

    [Property(MaxTest = 150)]
    public bool RechecksAreBoundedAndTheWinningSnippetIsReported(int[] seed)
    {
        AmbiguityPolicy policy = Policy with { MaxRechecks = 2 };
        float[][] rechecks = seed.Take(10).Select(Unit).ToArray();
        Voiceprint[] prints = [Print("p0", Unit(0)), Print("p1", Unit(180))];

        VoiceprintMatchDetail detail = VoiceprintMatcher.MatchWithRechecksDetailed(
            Unit(0), "model-v1", prints, policy, rechecks);

        Assert.InRange(detail.SnippetMatches.Count, 1, 1 + policy.MaxRechecks);
        Assert.InRange(detail.WinningSnippetIndex, 0, detail.SnippetMatches.Count - 1);
        Assert.InRange(detail.Best.ReverifiedCount, 0, detail.SnippetMatches.Count - 1);
        return true;
    }

    [Property(MaxTest = 100)]
    public bool AnotherModelOrSchemaCannotMatch(int modelSeed, int schemaSeed)
    {
        string otherModel = "model-" + ((modelSeed & 0x7FFFFFFF) % 3);
        if (string.Equals(otherModel, "model-v1", StringComparison.Ordinal))
        {
            return true;
        }

        Voiceprint print = Print("p0", Unit(0)) with
        {
            EmbeddingModelId = "model-v1",
            SchemaVersion = "1",
        };

        SpeakerMatch modelMismatch = VoiceprintMatcher.Match(Unit(0), otherModel, [print], Policy);
        Assert.Equal(SpeakerIdentityDecision.Unknown, modelMismatch.Decision);

        if ((schemaSeed & 1) == 0)
        {
            Voiceprint otherSchema = print with { SchemaVersion = "2" };
            Assert.Equal(
                SpeakerIdentityDecision.Unknown,
                VoiceprintMatcher.Match(Unit(0), "model-v1", [otherSchema], Policy).Decision);
        }

        return true;
    }

    private static Voiceprint[] Prints(int[] seeds)
        => seeds.Take(6).Select((seed, index) => Print($"p{index}", Unit(seed))).ToArray();

    private static Voiceprint Print(string id, params float[][] embeddings)
        => new(
            id,
            id,
            "model-v1",
            embeddings[0].Length,
            embeddings,
            DateTimeOffset.UnixEpoch,
            embeddings.Length);

    /// <summary>A finite unit vector; the angle only needs to be reproducible.</summary>
    private static float[] Unit(int seed)
    {
        double angle = ((seed & 0x7FFFFFFF) % 360) * Math.PI / 180.0;
        return [(float)Math.Cos(angle), (float)Math.Sin(angle)];
    }
}
