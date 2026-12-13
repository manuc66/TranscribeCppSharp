namespace TranscribeCppSharp.Voiceprint.Tests;

using System;
using TranscribeCppSharp.Voiceprint;
using Xunit;

public sealed class VoiceprintMatcherTests
{
    private static readonly AmbiguityPolicy Policy = new(MinScore: 0.75, MinMargin: 0.10, MaxRechecks: 1);

    [Fact]
    public void KnownWhenScoreAndMarginPassPolicy()
    {
        var voiceprints = new[] { Print("p1", "Alice", [1f, 0f]), Print("p2", "Bob", [0f, 1f]) };

        SpeakerMatch match = VoiceprintMatcher.Match([1f, 0f], "model-v1", voiceprints, Policy);

        Assert.Equal(SpeakerIdentityDecision.Known, match.Decision);
        Assert.Equal("p1", match.PersonId);
        Assert.Equal("Alice", match.DisplayName);
        Assert.False(match.NeedsReverification);
    }

    [Fact]
    public void AmbiguousWhenMarginIsTooSmall()
    {
        var voiceprints = new[] { Print("p1", "Alice", [1f, 0f]), Print("p2", "Bob", [1f, 0f]) };

        SpeakerMatch match = VoiceprintMatcher.Match([1f, 0f], "model-v1", voiceprints, Policy);

        Assert.Equal(SpeakerIdentityDecision.Ambiguous, match.Decision);
        Assert.True(match.NeedsReverification);
    }

    [Fact]
    public void UnknownWhenModelIdDoesNotMatch()
    {
        var voiceprints = new[] { Print("p1", "Alice", [1f, 0f]) };

        SpeakerMatch match = VoiceprintMatcher.Match([1f, 0f], "other-model", voiceprints, Policy);

        Assert.Equal(SpeakerIdentityDecision.Unknown, match.Decision);
        Assert.Null(match.PersonId);
    }

    [Fact]
    public void BoundedRecheckCanTurnAmbiguousIntoKnown()
    {
        var voiceprints = new[] { Print("p1", "Alice", [1f, 0f]), Print("p2", "Bob", [0f, 1f]) };
        float[] ambiguous = [0.7071f, 0.7071f];
        float[] recheck = [0.99f, 0.01f];
        AmbiguityPolicy policy = Policy with { MinScore = 0.5 };

        SpeakerMatch match = VoiceprintMatcher.MatchWithRechecks(ambiguous, "model-v1", voiceprints, policy, [recheck]);

        Assert.Equal(SpeakerIdentityDecision.Known, match.Decision);
        Assert.Equal(1, match.ReverifiedCount);
    }

    [Fact]
    public void DetailedRecheckResultIdentifiesWinningSnippet()
    {
        var voiceprints = new[] { Print("p1", "Alice", [1f, 0f]), Print("p2", "Bob", [0f, 1f]) };
        float[] primary = [0.1f, 0.1f];
        float[] recheck = [1f, 0f];

        VoiceprintMatchDetail detail = VoiceprintMatcher.MatchWithRechecksDetailed(primary, "model-v1", voiceprints, Policy, [recheck]);

        Assert.Equal(SpeakerIdentityDecision.Known, detail.Best.Decision);
        Assert.Equal(1, detail.WinningSnippetIndex);
        Assert.Equal(2, detail.SnippetMatches.Count);
        Assert.Equal(0, detail.SnippetMatches[0].SnippetIndex);
        Assert.Equal(SpeakerIdentityDecision.Unknown, detail.SnippetMatches[0].Match.Decision);
        Assert.Equal(1, detail.SnippetMatches[1].SnippetIndex);
        Assert.Equal("p1", detail.SnippetMatches[1].Match.PersonId);
        Assert.Equal(detail.Best, VoiceprintMatcher.MatchWithRechecks(primary, "model-v1", voiceprints, Policy, [recheck]));
    }

    [Theory]
    [InlineData(SpeakerEnrollmentAggregation.Mean, 1.0 / 3.0)]
    [InlineData(SpeakerEnrollmentAggregation.Median, 0.0)]
    public void EnrollmentAggregationCanRejectSingleOutlierClip(SpeakerEnrollmentAggregation aggregation, double expectedScore)
    {
        var voiceprint = new Voiceprint(
            "p1",
            "Alice",
            "model-v1",
            2,
            [[1f, 0f], [0f, 1f], [0f, 1f]],
            DateTimeOffset.UnixEpoch,
            SourceSampleCount: 3);

        SpeakerMatch match = VoiceprintMatcher.Match([1f, 0f], "model-v1", [voiceprint], Policy, aggregation);

        Assert.Equal(SpeakerIdentityDecision.Unknown, match.Decision);
        Assert.Equal(expectedScore, match.BestScore, precision: 6);
    }

    [Fact]
    public void EnrollmentMaxPreservesExistingBestClipBehavior()
    {
        var voiceprint = new Voiceprint(
            "p1",
            "Alice",
            "model-v1",
            2,
            [[1f, 0f], [0f, 1f]],
            DateTimeOffset.UnixEpoch,
            SourceSampleCount: 2);

        SpeakerMatch match = VoiceprintMatcher.Match([1f, 0f], "model-v1", [voiceprint], Policy);

        Assert.Equal(SpeakerIdentityDecision.Known, match.Decision);
        Assert.Equal(1.0, match.BestScore, precision: 6);
    }

    [Fact]
    public void ASNormExcludesTargetFromCohortAndKeepsRawScore()
    {
        var voiceprints = new[]
        {
            Print("p1", "Alice", [0.6f, 0.8f]),
            Print("p2", "Bob", [0.55f, 0.835164654f]),
            Print("p3", "Carol", [0.2f, 0.979795897f]),
            Print("p4", "Dave", [0.1f, 0.994987437f]),
        };
        AmbiguityPolicy policy = Policy with { MinScore = 0.68, MinMargin = 0.02 };

        SpeakerMatch match = VoiceprintMatcher.Match(
            [1f, 0f],
            "model-v1",
            voiceprints,
            policy,
            scoreNormalization: VoiceprintScoreNormalization.ASNorm);

        Assert.Equal(SpeakerIdentityDecision.Known, match.Decision);
        Assert.Equal(0.6, match.BestScore, precision: 6);
        Assert.InRange(match.NormalizedBestScore!.Value, 0.83, 0.86);
        Assert.Equal(0.2833333333333333, match.CohortMean!.Value, precision: 6);
        Assert.True(match.CohortStdDev > 0);
    }

    [Fact]
    public void ASNormFallsBackToRawWhenCohortIsTooSmall()
    {
        var voiceprints = new[] { Print("p1", "Alice", [1f, 0f]), Print("p2", "Bob", [0f, 1f]), Print("p3", "Carol", [-1f, 0f]) };

        SpeakerMatch match = VoiceprintMatcher.Match(
            [1f, 0f],
            "model-v1",
            voiceprints,
            Policy,
            scoreNormalization: VoiceprintScoreNormalization.ASNorm);

        Assert.Null(match.NormalizedBestScore);
        Assert.Equal(1.0, match.BestScore, precision: 6);
        Assert.Equal(SpeakerIdentityDecision.Known, match.Decision);
    }

    [Fact]
    public void EmptyDetailedEmbeddingHasNoSnippetsAndNoWinner()
    {
        var voiceprints = new[] { Print("p1", "Alice", [1f, 0f]) };

        VoiceprintMatchDetail detail = VoiceprintMatcher.MatchWithRechecksDetailed(
            [], "model-v1", voiceprints, Policy, []);

        Assert.Empty(detail.SnippetMatches);
        Assert.Equal(-1, detail.WinningSnippetIndex);
        Assert.Equal(SpeakerIdentityDecision.Unknown, detail.Best.Decision);
    }

    [Fact]
    public void NullRecheckEmbeddingsAreSkippedAndDoNotConsumeTheBound()
    {
        var voiceprints = new[] { Print("p1", "Alice", [1f, 0f]), Print("p2", "Bob", [0f, 1f]) };

        VoiceprintMatchDetail detail = VoiceprintMatcher.MatchWithRechecksDetailed(
            [0.1f, 0.1f],
            "model-v1",
            voiceprints,
            Policy with { MaxRechecks = 2 },
            [null!, [1f, 0f]]);

        Assert.Equal(2, detail.SnippetMatches.Count);
        Assert.Equal(1, detail.WinningSnippetIndex);
    }

    [Fact]
    public void NaNEmbeddingIsRejected()
    {
        var voiceprints = new[] { Print("p1", "Alice", [1f, 0f]) };

        Assert.Throws<ArgumentException>(() => VoiceprintMatcher.Match([float.NaN, 0f], "model-v1", voiceprints, Policy));
    }

    private static Voiceprint Print(string id, string name, float[] embedding) => new(
        id,
        name,
        "model-v1",
        embedding.Length,
        [embedding],
        DateTimeOffset.UnixEpoch,
        SourceSampleCount: 1);
}
