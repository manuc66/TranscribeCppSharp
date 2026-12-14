namespace TranscribeCppSharp.MeetingAnalytics;

using System;
using System.Collections.Generic;
using System.Linq;
using TranscribeCppSharp;

/// <summary>Anonymous per-recording speaker analytics. No `PersonId`, no biometric matching.</summary>
public static class MeetingAnalyzer
{
    /// <summary>Analyzes a transcript's speaker turns and words. Duration inferred from latest turn/word.</summary>
    public static MeetingAnalytics Analyze(Transcript transcript, MeetingAnalyticsOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        return Analyze(transcript.SpeakerSegments, transcript.Words, options);
    }

    /// <summary>
    /// Analyzes speaker turns. `Speaker 0`, invalid/reversed turns, and negative-start turns are ignored.
    /// `SpeakerId` is per-recording anonymous; `Probability` is not identity and may be NaN.
    /// </summary>
    public static MeetingAnalytics Analyze(
        IReadOnlyList<SpeakerSegmentResult> turns,
        IReadOnlyList<WordResult> words,
        MeetingAnalyticsOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(turns);
        ArgumentNullException.ThrowIfNull(words);
        options ??= MeetingAnalyticsOptions.Default;
        options.Validate();

        List<TurnInterval> valid = CollectValidTurns(turns, out int ignored);

        TimeSpan maxTurnEnd = valid.Count == 0 ? TimeSpan.Zero : valid.Max(t => t.End);
        TimeSpan duration = ResolveDuration(maxTurnEnd, words, options);

        List<TimeInterval> union = MergeIntervals(valid.Select(t => new TimeInterval(t.Start, t.End)));
        TimeSpan totalSpeech = Sum(union);
        List<TimeInterval> overlapIntervals = BuildOverlapIntervals(valid, options.MinOverlap);
        TimeSpan totalOverlap = Sum(MergeIntervals(overlapIntervals));

        List<SilenceEvent> silenceEvents = BuildSilenceEvents(
            union, valid.Count, duration, options.MinSilence, out TimeSpan totalSilence, out TimeSpan longestSilence);

        Dictionary<int, int> wordCounts = AssignWords(valid, words);
        List<SpeakerTalkStats> speakers = BuildSpeakerStats(valid, wordCounts, duration);

        List<OverlapEvent> overlaps = BuildPairwiseOverlaps(valid, options.MinOverlap);
        List<SpeakerChangeEvent> changes = BuildSpeakerChanges(valid);
        List<InterruptionEvent> interruptions = [];
        List<InterruptionEvent> backchannels = [];
        BuildInterruptionEvents(valid, options, interruptions, backchannels);

        SpeakerTalkStats? dominant = speakers
            .OrderByDescending(s => s.TalkTime)
            .ThenBy(s => s.SpeakerId)
            .FirstOrDefault();

        double dominantShare = dominant is null || duration <= TimeSpan.Zero ? 0.0 : dominant.TalkTime.Ticks / (double)duration.Ticks;
        double meanShare = speakers.Count == 0 ? 0.0 : speakers.Average(s => s.TalkShare);
        double variance = speakers.Count == 0 ? 0.0 : speakers.Average(s => Math.Pow(s.TalkShare - meanShare, 2));
        int assignedWords = wordCounts.Values.Sum();

        var summary = new MeetingSummary(
            duration,
            speakers.Count,
            totalSpeech,
            totalSilence,
            longestSilence,
            totalOverlap,
            totalSpeech > TimeSpan.Zero ? totalOverlap.Ticks / (double)totalSpeech.Ticks : 0.0,
            dominant?.SpeakerId,
            dominantShare,
            Math.Sqrt(variance),
            changes.Count,
            ignored,
            assignedWords);

        return new MeetingAnalytics(
            summary,
            speakers,
            overlaps,
            silenceEvents,
            interruptions,
            backchannels,
            changes,
            ignored,
            SpeakerLabels: []);
    }

    /// <summary>The turns worth counting; invalid, reversed, negative and Speaker 0 turns are ignored.</summary>
    private static List<TurnInterval> CollectValidTurns(IReadOnlyList<SpeakerSegmentResult> turns, out int ignored)
    {
        var valid = new List<TurnInterval>();
        ignored = 0;

        foreach (SpeakerSegmentResult turn in turns)
        {
            if (turn is null || turn.SpeakerId == 0 || turn.Start < TimeSpan.Zero || turn.End <= turn.Start)
            {
                ignored++;
                continue;
            }

            valid.Add(new TurnInterval(turn.SpeakerId, turn.Start, turn.End, turn.Probability));
        }

        return valid;
    }

    /// <summary>The recording length: the caller's value when set, otherwise the latest turn or word.</summary>
    private static TimeSpan ResolveDuration(
        TimeSpan maxTurnEnd,
        IReadOnlyList<WordResult> words,
        MeetingAnalyticsOptions options)
    {
        TimeSpan maxWordEnd = words.Where(w => w is not null && w.End > TimeSpan.Zero).Select(w => w.End).DefaultIfEmpty().Max();
        if (options.RecordingDuration is { } requested)
        {
            return requested > maxTurnEnd ? requested : maxTurnEnd;
        }

        return maxTurnEnd > maxWordEnd ? maxTurnEnd : maxWordEnd;
    }

    /// <summary>The gaps longer than <paramref name="minSilence"/>, and their totals.</summary>
    private static List<SilenceEvent> BuildSilenceEvents(
        IReadOnlyList<TimeInterval> union,
        int turnCount,
        TimeSpan duration,
        TimeSpan minSilence,
        out TimeSpan totalSilence,
        out TimeSpan longestSilence)
    {
        List<SilenceEvent> events = [];
        totalSilence = TimeSpan.Zero;
        longestSilence = TimeSpan.Zero;

        if (turnCount == 0)
        {
            totalSilence = duration;
            longestSilence = duration;
            return events;
        }

        long cursor = 0;
        foreach (TimeInterval interval in union)
        {
            AddSilence(cursor, interval.Start.Ticks, minSilence, events, ref totalSilence, ref longestSilence);
            cursor = interval.End.Ticks;
        }

        AddSilence(cursor, duration.Ticks, minSilence, events, ref totalSilence, ref longestSilence);
        return events;
    }

    /// <summary>One row per speaker, in speaker-id order.</summary>
    private static List<SpeakerTalkStats> BuildSpeakerStats(
        IReadOnlyList<TurnInterval> turns,
        Dictionary<int, int> wordCounts,
        TimeSpan duration)
        => turns
            .GroupBy(t => t.SpeakerId)
            .Select(group => BuildSpeakerStat(group, wordCounts, duration))
            .OrderBy(s => s.SpeakerId)
            .ToList();

    private static SpeakerTalkStats BuildSpeakerStat(
        IGrouping<int, TurnInterval> group,
        Dictionary<int, int> wordCounts,
        TimeSpan duration)
    {
        List<TurnInterval> speakerTurns = group.ToList();
        TimeSpan talkTime = Sum(MergeIntervals(speakerTurns.Select(t => new TimeInterval(t.Start, t.End))));
        TimeSpan rawTalk = TimeSpan.FromTicks(speakerTurns.Sum(t => t.Duration.Ticks));
        int wordCount = wordCounts.GetValueOrDefault(group.Key);
        return new SpeakerTalkStats(
            group.Key,
            talkTime,
            duration > TimeSpan.Zero ? talkTime.Ticks / (double)duration.Ticks : 0.0,
            speakerTurns.Count,
            TimeSpan.FromTicks(rawTalk.Ticks / speakerTurns.Count),
            speakerTurns.Max(t => t.Duration),
            speakerTurns.Min(t => t.Start),
            speakerTurns.Max(t => t.End),
            wordCount,
            talkTime > TimeSpan.Zero ? wordCount / talkTime.TotalMinutes : 0.0);
    }

    private static Dictionary<int, int> AssignWords(IReadOnlyList<TurnInterval> turns, IReadOnlyList<WordResult> words)
    {
        var counts = new Dictionary<int, int>();

        foreach (WordResult word in words)
        {
            if (word is null || word.End <= word.Start)
            {
                continue;
            }

            if (BestTurnFor(turns, word) is { } best)
            {
                counts[best.SpeakerId] = counts.GetValueOrDefault(best.SpeakerId) + 1;
            }
        }

        return counts;
    }

    /// <summary>
    /// The turn that overlaps the word the most; ties go to the lower speaker id,
    /// so the answer does not depend on the order the turns are listed in.
    /// </summary>
    private static TurnInterval? BestTurnFor(IReadOnlyList<TurnInterval> turns, WordResult word)
    {
        TurnInterval? best = null;
        long bestOverlap = 0;
        int bestSpeakerId = int.MaxValue;
        foreach (TurnInterval turn in turns)
        {
            long overlap = OverlapTicks(word.Start, word.End, turn.Start, turn.End);
            if (overlap <= 0)
            {
                continue;
            }

            // A non-zero overlap always beats a null best, whose bestOverlap is 0,
            // so the tie-break only ever compares against a chosen turn.
            if (overlap > bestOverlap
                || (overlap == bestOverlap && turn.SpeakerId < bestSpeakerId))
            {
                best = turn;
                bestOverlap = overlap;
                bestSpeakerId = turn.SpeakerId;
            }
        }

        return best;
    }

    private static List<OverlapEvent> BuildPairwiseOverlaps(IReadOnlyList<TurnInterval> turns, TimeSpan minOverlap)
    {
        var events = new List<OverlapEvent>();
        for (int i = 0; i < turns.Count; i++)
        {
            for (int j = i + 1; j < turns.Count; j++)
            {
                OverlapEvent? overlap = BuildOverlapEvent(turns[i], turns[j], minOverlap);
                if (overlap is not null)
                {
                    events.Add(overlap);
                }
            }
        }

        return events.OrderBy(e => e.Start).ThenBy(e => e.End).ThenBy(e => e.SpeakerA).ThenBy(e => e.SpeakerB).ToList();
    }

    /// <summary>The overlap of two turns from different speakers, or null when there is none.</summary>
    private static OverlapEvent? BuildOverlapEvent(TurnInterval a, TurnInterval b, TimeSpan minOverlap)
    {
        if (a.SpeakerId == b.SpeakerId)
        {
            return null;
        }

        TimeSpan start = a.Start > b.Start ? a.Start : b.Start;
        TimeSpan end = a.End < b.End ? a.End : b.End;
        TimeSpan overlap = end - start;
        if (overlap <= TimeSpan.Zero || overlap < minOverlap)
        {
            return null;
        }

        return new OverlapEvent(start, end, Math.Min(a.SpeakerId, b.SpeakerId), Math.Max(a.SpeakerId, b.SpeakerId));
    }

    private static List<TimeInterval> BuildOverlapIntervals(IReadOnlyList<TurnInterval> turns, TimeSpan minOverlap)
        => BuildPairwiseOverlaps(turns, minOverlap).Select(e => new TimeInterval(e.Start, e.End)).ToList();

    private static List<SpeakerChangeEvent> BuildSpeakerChanges(IReadOnlyList<TurnInterval> turns)
    {
        var events = new List<SpeakerChangeEvent>();
        int? previous = null;

        foreach (TurnInterval turn in turns.OrderBy(t => t.Start).ThenBy(t => t.End).ThenBy(t => t.SpeakerId))
        {
            if (previous is { } from && from != turn.SpeakerId)
            {
                events.Add(new SpeakerChangeEvent(turn.Start, from, turn.SpeakerId));
            }

            previous = turn.SpeakerId;
        }

        return events;
    }

    private static void BuildInterruptionEvents(
        IReadOnlyList<TurnInterval> turns,
        MeetingAnalyticsOptions options,
        List<InterruptionEvent> interruptions,
        List<InterruptionEvent> backchannels)
    {
        for (int i = 0; i < turns.Count; i++)
        {
            for (int j = i + 1; j < turns.Count; j++)
            {
                InterruptionEvent? item = BuildInterruptionEvent(turns[i], turns[j], options);
                if (item is not null)
                {
                    AddInterruption(item, interruptions, backchannels);
                }
            }
        }
    }

    /// <summary>One interruption between two turns, or null when they do not overlap that way.</summary>
    private static InterruptionEvent? BuildInterruptionEvent(
        TurnInterval a,
        TurnInterval b,
        MeetingAnalyticsOptions options)
    {
        (TurnInterval earlier, TurnInterval later) = OrderByStart(a, b);
        if (earlier.SpeakerId == later.SpeakerId)
        {
            return null;
        }

        TimeSpan speechBefore = later.Start - earlier.Start;
        if (speechBefore < options.MinInterruptedSpeech)
        {
            return null;
        }

        TimeSpan start = later.Start;
        TimeSpan end = earlier.End < later.End ? earlier.End : later.End;
        TimeSpan overlap = end - start;
        if (overlap <= TimeSpan.Zero)
        {
            return null;
        }

        bool isBackchannel = later.Duration <= options.BackchannelMaxDuration && later.End <= earlier.End;
        return new InterruptionEvent(
            start,
            end,
            earlier.SpeakerId,
            later.SpeakerId,
            isBackchannel ? InterruptionKind.Backchannel : InterruptionKind.Interruption);
    }

    /// <summary>A backchannel goes in its own list; anything else is an interruption.</summary>
    private static void AddInterruption(
        InterruptionEvent item,
        List<InterruptionEvent> interruptions,
        List<InterruptionEvent> backchannels)
    {
        List<InterruptionEvent> target = item.Kind == InterruptionKind.Backchannel ? backchannels : interruptions;
        target.Add(item);
    }

    private static (TurnInterval Earlier, TurnInterval Later) OrderByStart(TurnInterval a, TurnInterval b)
    {
        if (a.Start < b.Start || (a.Start == b.Start && a.SpeakerId <= b.SpeakerId))
        {
            return (a, b);
        }

        return (b, a);
    }

    private static List<TimeInterval> MergeIntervals(IEnumerable<TimeInterval> intervals)
    {
        List<TimeInterval> sorted = intervals
            .Where(i => i.End > i.Start)
            .OrderBy(i => i.Start)
            .ThenBy(i => i.End)
            .ToList();

        var merged = new List<TimeInterval>();
        foreach (TimeInterval interval in sorted)
        {
            if (merged.Count == 0 || interval.Start > merged[^1].End)
            {
                merged.Add(interval);
                continue;
            }

            TimeInterval previous = merged[^1];
            if (interval.End > previous.End)
            {
                merged[^1] = previous with { End = interval.End };
            }
        }

        return merged;
    }

    private static TimeSpan Sum(IEnumerable<TimeInterval> intervals)
        => TimeSpan.FromTicks(intervals.Sum(i => i.Duration.Ticks));

    private static long OverlapTicks(TimeSpan aStart, TimeSpan aEnd, TimeSpan bStart, TimeSpan bEnd)
    {
        long start = Math.Max(aStart.Ticks, bStart.Ticks);
        long end = Math.Min(aEnd.Ticks, bEnd.Ticks);
        return Math.Max(0, end - start);
    }

    private static void AddSilence(
        long start,
        long end,
        TimeSpan minSilence,
        List<SilenceEvent> events,
        ref TimeSpan total,
        ref TimeSpan longest)
    {
        if (end <= start)
        {
            return;
        }

        TimeSpan silence = TimeSpan.FromTicks(end - start);
        total += silence;
        if (silence > longest)
        {
            longest = silence;
        }

        if (silence >= minSilence)
        {
            events.Add(new SilenceEvent(TimeSpan.FromTicks(start), TimeSpan.FromTicks(end)));
        }
    }

    private sealed record TurnInterval(int SpeakerId, TimeSpan Start, TimeSpan End, float Probability)
    {
        public TimeSpan Duration => End - Start;
    }

    private sealed record TimeInterval(TimeSpan Start, TimeSpan End)
    {
        public TimeSpan Duration => End - Start;
    }
}
