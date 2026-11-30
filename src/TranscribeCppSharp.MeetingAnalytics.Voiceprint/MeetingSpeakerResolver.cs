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

        UnknownSpeakerTracker? tracker = unknownSpeakerStore is not null && options.PersistUnknownSpeakers
            ? new UnknownSpeakerTracker(
                unknownSpeakerStore,
                embedder.ModelId,
                options.IdentityPolicy,
                voiceprintStore,
                options: null,
                modelSha256: options.ModelSha256)
            : null;

        var states = new List<SpeakerResolutionState>();
        var diagnostics = new List<MeetingSpeakerSnippetDiagnostic>();

        foreach (SpeakerTalkStats speaker in analytics.Speakers)
        {
            List<SpeakerSnippet> candidates = snippets
                .Where(s => s.RunSpeakerId == speaker.SpeakerId)
                .OrderByDescending(s => s.Pcm16kMono.Length)
                .ThenBy(s => s.Start)
                .Take(options.MaxSnippetsPerSpeaker)
                .ToList();
            double[] overlapRatios = candidates.Select(snippet => OverlapRatio(snippet, turns)).ToArray();
            List<int> eligibleIndices = Enumerable.Range(0, candidates.Count)
                .Where(index => options.MaxSnippetOverlapRatio is not { } maximum || overlapRatios[index] <= maximum)
                .ToList();

            SpeakerMatch match;
            SpeakerSnippet? primary = null;
            float[]? primaryEmbedding = null;
            double evidenceScore = double.NaN;
            VoiceprintMatchDetail? detail = null;

            if (eligibleIndices.Count == 0)
            {
                match = SpeakerMatch.Unknown();
            }
            else
            {
                List<SpeakerSnippet> eligibleSnippets = eligibleIndices.Select(index => candidates[index]).ToList();
                int embeddingCount = Math.Min(eligibleSnippets.Count, 1 + options.IdentityPolicy.MaxRechecks);
                var embeddings = new List<float[]>(embeddingCount);
                for (int i = 0; i < embeddingCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    embeddings.Add(await embedder.EmbedAsync(eligibleSnippets[i].Pcm16kMono, cancellationToken).ConfigureAwait(false));
                }

                primary = eligibleSnippets[0];
                primaryEmbedding = embeddings[0];
                detail = VoiceprintMatcher.MatchWithRechecksDetailed(
                    primaryEmbedding,
                    embedder.ModelId,
                    voiceprints,
                    options.IdentityPolicy,
                    embeddings.Skip(1).ToArray(),
                    options.EnrollmentAggregation,
                    options.ScoreNormalization);
                match = detail.Best;
                if (options.QueryAggregation == SpeakerQueryAggregation.Best)
                {
                    double[] scores = detail.SnippetMatches
                        .Where(item => item.Match.Decision == SpeakerIdentityDecision.Known
                            && string.Equals(item.Match.PersonId, match.PersonId, StringComparison.Ordinal))
                        .Select(item => item.Match.EffectiveScore)
                        .Where(double.IsFinite)
                        .ToArray();
                    evidenceScore = scores.Length > 0 ? scores.Average() : double.NaN;
                }
                else
                {
                    float[] aggregate = AggregateEmbeddings(embeddings, options.QueryAggregation);
                    match = VoiceprintMatcher.Match(aggregate, embedder.ModelId, voiceprints, options.IdentityPolicy, options.EnrollmentAggregation, options.ScoreNormalization)
                        with { ReverifiedCount = detail.Best.ReverifiedCount };
                    evidenceScore = double.IsFinite(match.EffectiveScore) ? match.EffectiveScore : double.NaN;
                }
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                SpeakerSnippet snippet = candidates[i];
                int eligiblePosition = eligibleIndices.IndexOf(i);
                bool eligible = eligiblePosition >= 0;
                int embeddingCount = Math.Min(eligibleIndices.Count, 1 + options.IdentityPolicy.MaxRechecks);
                bool embedded = eligible && eligiblePosition < embeddingCount;
                VoiceprintSnippetMatch? snippetMatch = embedded
                    ? detail!.SnippetMatches.FirstOrDefault(item => item.SnippetIndex == eligiblePosition)
                    : null;
                diagnostics.Add(new MeetingSpeakerSnippetDiagnostic(
                    speaker.SpeakerId,
                    i,
                    candidates.Count,
                    embedded,
                    snippet.Start,
                    snippet.End,
                    snippet.Pcm16kMono.Length,
                    snippet.Pcm16kMono.Length * 1000.0 / embedder.SampleRate,
                    overlapRatios[i],
                    snippet.DiarizationProbability,
                    snippet.Quality,
                    snippetMatch?.Match,
                    embedded && options.QueryAggregation == SpeakerQueryAggregation.Best && detail!.WinningSnippetIndex == eligiblePosition,
                    !eligible ? "overlap" : embedded ? null : "recheck-budget",
                    snippet.ExtractedStart,
                    snippet.ExtractedEnd));
            }

            states.Add(new SpeakerResolutionState(speaker, match, primary, primaryEmbedding, evidenceScore));
        }

        var policyRejectedSpeakerIds = new HashSet<int>();
        if (options.RejectDuplicatePersonMatches)
        {
            foreach (IGrouping<string?, SpeakerResolutionState> group in states
                .Where(state => state.Match.Decision == SpeakerIdentityDecision.Known && state.Match.PersonId is not null)
                .GroupBy(state => state.Match.PersonId, StringComparer.Ordinal))
            {
                if (group.Count() < 2)
                {
                    continue;
                }

                SpeakerResolutionState keeper = group
                    .OrderByDescending(state => state.EvidenceScore)
                    .ThenByDescending(state => state.Match.Margin)
                    .ThenBy(state => state.Speaker.SpeakerId)
                    .First();
                foreach (SpeakerResolutionState duplicate in group.Where(state => !ReferenceEquals(state, keeper)))
                {
                    int index = states.IndexOf(duplicate);
                    states[index] = duplicate with { Match = duplicate.Match with { Decision = SpeakerIdentityDecision.Ambiguous } };
                    policyRejectedSpeakerIds.Add(duplicate.Speaker.SpeakerId);
                }
            }
        }

        var identities = new List<SpeakerIdentity>();
        var labels = new List<MeetingSpeakerLabel>();
        var unknowns = new List<UnknownSpeaker>();
        foreach (SpeakerResolutionState state in states)
        {
            SpeakerMatch match = state.Match;
            identities.Add(new SpeakerIdentity(state.Speaker.SpeakerId, match));

            if (match.Decision == SpeakerIdentityDecision.Known)
            {
                labels.Add(new MeetingSpeakerLabel(
                    state.Speaker.SpeakerId,
                    match.PersonId,
                    match.DisplayName,
                    MeetingSpeakerIdentityStatus.Known));
                continue;
            }

            UnknownSpeaker? unknown = null;
            if (tracker is not null && state.Primary is not null && state.PrimaryEmbedding is not null)
            {
                unknown = await tracker.RecordUnknownAsync(
                    transcriptId,
                    state.Primary,
                    state.PrimaryEmbedding,
                    language,
                    condition,
                    cancellationToken).ConfigureAwait(false);
                unknowns.Add(unknown);
            }

            MeetingSpeakerIdentityStatus status = match.Decision == SpeakerIdentityDecision.Ambiguous
                ? MeetingSpeakerIdentityStatus.Ambiguous
                : MeetingSpeakerIdentityStatus.Unknown;
            labels.Add(new MeetingSpeakerLabel(
                state.Speaker.SpeakerId,
                PersonId: null,
                unknown?.DisplayName,
                status,
                unknown?.UnknownId));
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
}
