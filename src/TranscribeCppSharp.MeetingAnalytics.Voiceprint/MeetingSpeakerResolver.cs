namespace TranscribeCppSharp.MeetingAnalytics.Voiceprint;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TranscribeCppSharp;
using TranscribeCppSharp.MeetingAnalytics;
using TranscribeCppSharp.Voiceprint;

/// <summary>
/// Optional voiceprint resolution for anonymous meeting analytics.
/// No `PersonCorrect`, no raw transcript rewrite, no automatic production identity.
/// </summary>
public sealed class MeetingSpeakerResolver
{
    private readonly ISpeakerEmbedder embedder;
    private readonly IVoiceprintStore voiceprintStore;
    private readonly IUnknownSpeakerStore? unknownSpeakerStore;
    private readonly MeetingSpeakerResolutionOptions options;

    /// <summary>Creates a resolver; identity is opt-in, analytics stays anonymous without calling it.</summary>
    public MeetingSpeakerResolver(
        ISpeakerEmbedder embedder,
        IVoiceprintStore voiceprintStore,
        IUnknownSpeakerStore? unknownSpeakerStore,
        MeetingSpeakerResolutionOptions options)
    {
        ArgumentNullException.ThrowIfNull(embedder);
        ArgumentNullException.ThrowIfNull(voiceprintStore);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        this.embedder = embedder;
        this.voiceprintStore = voiceprintStore;
        this.unknownSpeakerStore = unknownSpeakerStore;
        this.options = options;
    }

    /// <summary>
    /// Resolves per-recording `SpeakerId` to optional `PersonId` / pending `UnknownId`.
    /// Embeddings and rechecks are bounded; unknown persistence is optional.
    /// Bounded per-snippet diagnostics are returned without raw PCM or embedding vectors.
    /// </summary>
    public async ValueTask<MeetingSpeakerResolution> ResolveAsync(
        ReadOnlyMemory<float> pcm16kMono,
        IReadOnlyList<SpeakerSegmentResult> turns,
        IReadOnlyList<WordResult> words,
        string transcriptId,
        string language = "",
        string condition = "",
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transcriptId);
        ArgumentNullException.ThrowIfNull(turns);
        ArgumentNullException.ThrowIfNull(words);

        MeetingAnalytics analytics = MeetingAnalyzer.Analyze(turns, words, options.AnalyticsOptions);
        IReadOnlyList<Voiceprint> voiceprints = await voiceprintStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SpeakerSnippet> snippets = SpeakerSnippetExtractor.Extract(
            pcm16kMono.Span,
            turns,
            embedder.SampleRate,
            options.MinTurnMs,
            options.PaddingMs,
            options.MaxSnippetMs,
            options.AudioQuality);

        UnknownSpeakerTracker? tracker = CreateTracker();

        var states = new List<SpeakerResolutionState>();
        var diagnostics = new List<MeetingSpeakerSnippetDiagnostic>();
        foreach (SpeakerTalkStats speaker in analytics.Speakers)
        {
            states.Add(await ResolveSpeakerAsync(speaker, snippets, turns, voiceprints, diagnostics, cancellationToken)
                .ConfigureAwait(false));
        }

        HashSet<int> policyRejectedSpeakerIds = ApplyDuplicatePersonPolicy(states);

        var identities = new List<SpeakerIdentity>();
        var labels = new List<MeetingSpeakerLabel>();
        var unknowns = new List<UnknownSpeaker>();
        foreach (SpeakerResolutionState state in states)
        {
            IdentityOutcome outcome = await ResolveIdentityAsync(
                state, tracker, transcriptId, language, condition, cancellationToken).ConfigureAwait(false);
            identities.Add(outcome.Identity);
            labels.Add(outcome.Label);
            if (outcome.Unknown is not null)
            {
                unknowns.Add(outcome.Unknown);
            }
        }

        Dictionary<int, string> names = SpeakerNameMapper.KnownSpeakerNames(identities);
        return new MeetingSpeakerResolution(
            analytics.WithSpeakerLabels(labels),
            identities,
            unknowns,
            names)
        {
            SnippetDiagnostics = diagnostics,
            AcceptancePolicyRejectedSpeakerIds = policyRejectedSpeakerIds,
        };
    }

    /// <summary>The unknown-speaker tracker, or null when persistence is off.</summary>
    private UnknownSpeakerTracker? CreateTracker()
    {
        if (unknownSpeakerStore is null || !options.PersistUnknownSpeakers)
        {
            return null;
        }

        return new UnknownSpeakerTracker(
            unknownSpeakerStore,
            embedder.ModelId,
            options.IdentityPolicy,
            voiceprintStore,
            options: null,
            modelSha256: options.ModelSha256);
    }

    /// <summary>Resolves one speaker's snippets into a match, and records their diagnostics.</summary>
    private async ValueTask<SpeakerResolutionState> ResolveSpeakerAsync(
        SpeakerTalkStats speaker,
        IReadOnlyList<SpeakerSnippet> snippets,
        IReadOnlyList<SpeakerSegmentResult> turns,
        IReadOnlyList<Voiceprint> voiceprints,
        List<MeetingSpeakerSnippetDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        List<SpeakerSnippet> candidates = SelectCandidates(snippets, speaker.SpeakerId);
        double[] overlapRatios = candidates.Select(snippet => OverlapRatio(snippet, turns)).ToArray();
        List<int> eligibleIndices = EligibleIndices(overlapRatios);
        SpeakerEvidence evidence = await MatchAsync(candidates, eligibleIndices, voiceprints, cancellationToken)
            .ConfigureAwait(false);

        int embeddingCount = Math.Min(eligibleIndices.Count, 1 + options.IdentityPolicy.MaxRechecks);
        for (int i = 0; i < candidates.Count; i++)
        {
            diagnostics.Add(BuildDiagnostic(
                speaker.SpeakerId, candidates, i, eligibleIndices, embeddingCount, overlapRatios[i], evidence));
        }

        return new SpeakerResolutionState(
            speaker, evidence.Match, evidence.Primary, evidence.PrimaryEmbedding, evidence.EvidenceScore);
    }

    /// <summary>The speaker's snippets, longest first, up to the configured count.</summary>
    private List<SpeakerSnippet> SelectCandidates(IReadOnlyList<SpeakerSnippet> snippets, int speakerId)
        => snippets
            .Where(s => s.RunSpeakerId == speakerId)
            .OrderByDescending(s => s.Pcm16kMono.Length)
            .ThenBy(s => s.Start)
            .Take(options.MaxSnippetsPerSpeaker)
            .ToList();

    /// <summary>The candidates whose overlap with another speaker stays within the limit.</summary>
    private List<int> EligibleIndices(double[] overlapRatios)
        => Enumerable.Range(0, overlapRatios.Length)
            .Where(index => options.MaxSnippetOverlapRatio is not { } maximum || overlapRatios[index] <= maximum)
            .ToList();

    /// <summary>Embeds the eligible snippets and matches them, keeping the evidence behind the decision.</summary>
    private async ValueTask<SpeakerEvidence> MatchAsync(
        List<SpeakerSnippet> candidates,
        List<int> eligibleIndices,
        IReadOnlyList<Voiceprint> voiceprints,
        CancellationToken cancellationToken)
    {
        if (eligibleIndices.Count == 0)
        {
            return new SpeakerEvidence(
                SpeakerMatch.Unknown(),
                Primary: null,
                PrimaryEmbedding: null,
                EvidenceScore: double.NaN,
                Detail: null);
        }

        List<SpeakerSnippet> eligibleSnippets = eligibleIndices.Select(index => candidates[index]).ToList();
        int embeddingCount = Math.Min(eligibleSnippets.Count, 1 + options.IdentityPolicy.MaxRechecks);
        var embeddings = new List<float[]>(embeddingCount);
        for (int i = 0; i < embeddingCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            embeddings.Add(await embedder.EmbedAsync(eligibleSnippets[i].Pcm16kMono, cancellationToken).ConfigureAwait(false));
        }

        VoiceprintMatchDetail detail = VoiceprintMatcher.MatchWithRechecksDetailed(
            embeddings[0],
            embedder.ModelId,
            voiceprints,
            options.IdentityPolicy,
            embeddings.Skip(1).ToArray(),
            options.EnrollmentAggregation,
            options.ScoreNormalization);
        (SpeakerMatch match, double evidenceScore) = SelectMatch(detail, embeddings, voiceprints);
        return new SpeakerEvidence(match, eligibleSnippets[0], embeddings[0], evidenceScore, detail);
    }

    /// <summary>
    /// The match, and the evidence score behind it: the mean of the winning
    /// person's snippet scores under the Best policy, the aggregate's score
    /// otherwise.
    /// </summary>
    private (SpeakerMatch Match, double EvidenceScore) SelectMatch(
        VoiceprintMatchDetail detail,
        List<float[]> embeddings,
        IReadOnlyList<Voiceprint> voiceprints)
    {
        if (options.QueryAggregation != SpeakerQueryAggregation.Best)
        {
            float[] aggregate = AggregateEmbeddings(embeddings, options.QueryAggregation);
            SpeakerMatch aggregated = VoiceprintMatcher.Match(
                aggregate,
                embedder.ModelId,
                voiceprints,
                options.IdentityPolicy,
                options.EnrollmentAggregation,
                options.ScoreNormalization)
                with { ReverifiedCount = detail.Best.ReverifiedCount };
            return (aggregated, double.IsFinite(aggregated.EffectiveScore) ? aggregated.EffectiveScore : double.NaN);
        }

        double[] scores = detail.SnippetMatches
            .Where(item => item.Match.Decision == SpeakerIdentityDecision.Known
                && string.Equals(item.Match.PersonId, detail.Best.PersonId, StringComparison.Ordinal))
            .Select(item => item.Match.EffectiveScore)
            .Where(double.IsFinite)
            .ToArray();
        return (detail.Best, scores.Length > 0 ? scores.Average() : double.NaN);
    }

    /// <summary>One snippet's diagnostic row. Carries no raw PCM or embedding vector.</summary>
    private MeetingSpeakerSnippetDiagnostic BuildDiagnostic(
        int speakerId,
        List<SpeakerSnippet> candidates,
        int index,
        List<int> eligibleIndices,
        int embeddingCount,
        double overlapRatio,
        SpeakerEvidence evidence)
    {
        SpeakerSnippet snippet = candidates[index];
        int eligiblePosition = eligibleIndices.IndexOf(index);
        bool eligible = eligiblePosition >= 0;
        bool embedded = eligible && eligiblePosition < embeddingCount;
        VoiceprintSnippetMatch? snippetMatch = embedded
            ? evidence.Detail!.SnippetMatches.FirstOrDefault(item => item.SnippetIndex == eligiblePosition)
            : null;
        bool winning = embedded
            && options.QueryAggregation == SpeakerQueryAggregation.Best
            && evidence.Detail!.WinningSnippetIndex == eligiblePosition;

        return new MeetingSpeakerSnippetDiagnostic(
            speakerId,
            index,
            candidates.Count,
            embedded,
            snippet.Start,
            snippet.End,
            snippet.Pcm16kMono.Length,
            snippet.Pcm16kMono.Length * 1000.0 / embedder.SampleRate,
            overlapRatio,
            snippet.DiarizationProbability,
            snippet.Quality,
            snippetMatch?.Match,
            winning,
            SkipReason(eligible, embedded),
            snippet.ExtractedStart,
            snippet.ExtractedEnd);
    }

    /// <summary>Why a snippet was not embedded: overlap rejected it, or the recheck budget ran out.</summary>
    private static string? SkipReason(bool eligible, bool embedded)
    {
        if (!eligible)
        {
            return "overlap";
        }

        return embedded ? null : "recheck-budget";
    }

    /// <summary>
    /// Downgrades duplicate claims on one person to Ambiguous, keeping the
    /// strongest evidence. Returns the speaker ids the policy rejected.
    /// </summary>
    private HashSet<int> ApplyDuplicatePersonPolicy(List<SpeakerResolutionState> states)
    {
        var rejected = new HashSet<int>();
        if (!options.RejectDuplicatePersonMatches)
        {
            return rejected;
        }

        foreach (IGrouping<string?, SpeakerResolutionState> group in KnownPersonGroups(states))
        {
            if (group.Count() < 2)
            {
                continue;
            }

            RejectDuplicates(group, states, rejected);
        }

        return rejected;
    }

    private static IEnumerable<IGrouping<string?, SpeakerResolutionState>> KnownPersonGroups(
        List<SpeakerResolutionState> states)
        => states
            .Where(state => state.Match.Decision == SpeakerIdentityDecision.Known && state.Match.PersonId is not null)
            .GroupBy(state => state.Match.PersonId, StringComparer.Ordinal);

    private static void RejectDuplicates(
        IGrouping<string?, SpeakerResolutionState> group,
        List<SpeakerResolutionState> states,
        HashSet<int> rejected)
    {
        SpeakerResolutionState keeper = group
            .OrderByDescending(state => state.EvidenceScore)
            .ThenByDescending(state => state.Match.Margin)
            .ThenBy(state => state.Speaker.SpeakerId)
            .First();
        foreach (SpeakerResolutionState duplicate in group.Where(state => !ReferenceEquals(state, keeper)))
        {
            int index = states.IndexOf(duplicate);
            states[index] = duplicate with { Match = duplicate.Match with { Decision = SpeakerIdentityDecision.Ambiguous } };
            rejected.Add(duplicate.Speaker.SpeakerId);
        }
    }

    /// <summary>One speaker's identity, its label, and the unknown it created when it is not known.</summary>
    private static async ValueTask<IdentityOutcome> ResolveIdentityAsync(
        SpeakerResolutionState state,
        UnknownSpeakerTracker? tracker,
        string transcriptId,
        string language,
        string condition,
        CancellationToken cancellationToken)
    {
        SpeakerMatch match = state.Match;
        var identity = new SpeakerIdentity(state.Speaker.SpeakerId, match);

        if (match.Decision == SpeakerIdentityDecision.Known)
        {
            return new IdentityOutcome(
                identity,
                new MeetingSpeakerLabel(
                    state.Speaker.SpeakerId,
                    match.PersonId,
                    match.DisplayName,
                    MeetingSpeakerIdentityStatus.Known),
                Unknown: null);
        }

        UnknownSpeaker? unknown = await RecordUnknownAsync(
            state, tracker, transcriptId, language, condition, cancellationToken).ConfigureAwait(false);
        MeetingSpeakerIdentityStatus status = match.Decision == SpeakerIdentityDecision.Ambiguous
            ? MeetingSpeakerIdentityStatus.Ambiguous
            : MeetingSpeakerIdentityStatus.Unknown;
        return new IdentityOutcome(
            identity,
            new MeetingSpeakerLabel(
                state.Speaker.SpeakerId,
                PersonId: null,
                unknown?.DisplayName,
                status,
                unknown?.UnknownId),
            unknown);
    }

    private static async ValueTask<UnknownSpeaker?> RecordUnknownAsync(
        SpeakerResolutionState state,
        UnknownSpeakerTracker? tracker,
        string transcriptId,
        string language,
        string condition,
        CancellationToken cancellationToken)
    {
        if (tracker is null || state.Primary is null || state.PrimaryEmbedding is null)
        {
            return null;
        }

        return await tracker.RecordUnknownAsync(
            transcriptId,
            state.Primary,
            state.PrimaryEmbedding,
            language,
            condition,
            cancellationToken).ConfigureAwait(false);
    }

    private static float[] AggregateEmbeddings(List<float[]> embeddings, SpeakerQueryAggregation aggregation)
    {
        if (embeddings.Count == 0)
        {
            return [];
        }

        int dimension = embeddings[0].Length;
        var aggregate = new float[dimension];
        for (int index = 0; index < dimension; index++)
        {
            if (aggregation == SpeakerQueryAggregation.Mean)
            {
                double sum = 0;
                foreach (float[] embedding in embeddings)
                {
                    sum += embedding[index];
                }

                aggregate[index] = (float)(sum / embeddings.Count);
                continue;
            }

            var values = embeddings.Select(embedding => embedding[index]).OrderBy(value => value).ToArray();
            int middle = values.Length / 2;
            aggregate[index] = values.Length % 2 == 1
                ? values[middle]
                : (float)((values[middle - 1] + values[middle]) / 2.0);
        }

        return aggregate;
    }

    private static double OverlapRatio(SpeakerSnippet snippet, IReadOnlyList<SpeakerSegmentResult> turns)
    {
        TimeSpan extractedStart = snippet.ExtractedStart ?? snippet.Start;
        TimeSpan extractedEnd = snippet.ExtractedEnd ?? snippet.End;
        double duration = (extractedEnd - extractedStart).TotalSeconds;
        if (duration <= 0)
        {
            return 0;
        }

        List<(double Start, double End)> overlaps = turns
            .Where(turn => turn is not null && turn.SpeakerId != 0 && turn.SpeakerId != snippet.RunSpeakerId
                && turn.End > extractedStart && turn.Start < extractedEnd)
            .Select(turn => (
                Start: Math.Max(turn.Start.TotalSeconds, extractedStart.TotalSeconds),
                End: Math.Min(turn.End.TotalSeconds, extractedEnd.TotalSeconds)))
            .Where(interval => interval.End > interval.Start)
            .OrderBy(interval => interval.Start)
            .ToList();
        double union = 0;
        double currentStart = 0;
        double currentEnd = 0;
        bool hasCurrent = false;
        foreach ((double start, double end) in overlaps)
        {
            if (!hasCurrent || start > currentEnd)
            {
                if (hasCurrent)
                {
                    union += currentEnd - currentStart;
                }

                currentStart = start;
                currentEnd = end;
                hasCurrent = true;
            }
            else if (end > currentEnd)
            {
                currentEnd = end;
            }
        }

        if (hasCurrent)
        {
            union += currentEnd - currentStart;
        }

        return Math.Clamp(union / duration, 0, 1);
    }

    private sealed record SpeakerResolutionState(
        SpeakerTalkStats Speaker,
        SpeakerMatch Match,
        SpeakerSnippet? Primary,
        float[]? PrimaryEmbedding,
        double EvidenceScore);

    private sealed record SpeakerEvidence(
        SpeakerMatch Match,
        SpeakerSnippet? Primary,
        float[]? PrimaryEmbedding,
        double EvidenceScore,
        VoiceprintMatchDetail? Detail);

    private sealed record IdentityOutcome(
        SpeakerIdentity Identity,
        MeetingSpeakerLabel Label,
        UnknownSpeaker? Unknown);
}
