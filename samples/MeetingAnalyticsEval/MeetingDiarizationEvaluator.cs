namespace MeetingAnalyticsEval;

using System;
using System.Collections.Generic;
using System.Linq;
using TranscribeCppSharp;

/// <summary>Evaluates diarization against time-aligned reference speaker intervals.</summary>
public static class MeetingDiarizationEvaluator
{
    private const double Epsilon = 1e-9;

    public static MeetingEvalDiarizationResult? Evaluate(
        MeetingEvalCase meeting,
        TimeSpan duration,
        IReadOnlyList<SpeakerSegmentResult> hypothesis,
        int collarMs = 0)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        ArgumentNullException.ThrowIfNull(hypothesis);
        if (meeting.ReferenceSegments.Count == 0)
        {
            return null;
        }

        double durationSeconds = Math.Max(0, duration.TotalSeconds);
        double collarSeconds = Math.Max(0, collarMs) / 1000.0;
        Dictionary<string, List<(double Start, double End)>> mergedReference = MergeReferenceSegments(meeting.ReferenceSegments, durationSeconds);
        Dictionary<int, List<(double Start, double End)>> mergedRun = MergeRunSegments(hypothesis, durationSeconds);
        List<double> referenceBoundaries = mergedReference.Values
            .SelectMany(segments => segments.SelectMany(segment => new[] { segment.Start, segment.End }))
            .ToList();
        List<double> timeline = BuildTimeline(mergedReference, mergedRun, referenceBoundaries, collarSeconds, durationSeconds);
        List<Interval> intervals = BuildIntervals(timeline, mergedReference, mergedRun, referenceBoundaries, collarSeconds);

        List<string> referenceIds = mergedReference.Keys.OrderBy(value => value, StringComparer.Ordinal).ToList();
        List<int> runIds = mergedRun.Keys.OrderBy(value => value).ToList();
        double[,] weights = BuildWeights(intervals, referenceIds, runIds);
        List<(int ReferenceIndex, int RunIndex)> assignment = MaximumWeightAssignment(weights);
        (Dictionary<int, string> runToReference, Dictionary<string, int> referenceToRun) =
            MapAssignment(assignment, weights, referenceIds, runIds);
        Dictionary<int, double> runOverlap = BuildRunOverlap(runIds, runToReference, weights, referenceIds);
        DiarizationTotals totals = AccumulateScores(intervals, runToReference, referenceIds);

        List<MeetingEvalSpeakerMapping> mappings = runIds
            .Select(runId => new MeetingEvalSpeakerMapping(
                runId,
                runToReference.TryGetValue(runId, out string? referenceId) ? referenceId : null,
                runOverlap[runId]))
            .ToList();
        int activeReferenceCount = totals.ReferenceDuration.Count(pair => pair.Value > Epsilon);
        int activeRunCount = mergedRun.Keys.Count(runId => intervals.Any(interval => interval.Scored && interval.Run.Contains(runId)));
        int missedSpeakers = activeReferenceCount - referenceToRun.Count(pair => totals.ReferenceDuration[pair.Key] > Epsilon);
        int extraSpeakers = activeRunCount - runToReference.Count(pair => intervals.Any(interval => interval.Scored && interval.Run.Contains(pair.Key)));
        double jaccardSum = referenceIds
            .Where(referenceId => totals.ReferenceDuration[referenceId] > Epsilon)
            .Sum(referenceId =>
            {
                double union = totals.ReferenceDuration[referenceId] + totals.MappedRunDuration[referenceId] - totals.CorrectDuration[referenceId];
                return union <= Epsilon ? 0 : totals.CorrectDuration[referenceId] / union;
            });
        double der = totals.ReferenceSpeech <= Epsilon ? double.NaN : (totals.Missed + totals.FalseAlarm + totals.Confusion) / totals.ReferenceSpeech;
        double jer = activeReferenceCount == 0 ? double.NaN : 1.0 - jaccardSum / activeReferenceCount;

        return new MeetingEvalDiarizationResult(
            activeReferenceCount,
            activeRunCount,
            Math.Max(0, missedSpeakers),
            Math.Max(0, extraSpeakers),
            totals.ReferenceSpeech,
            totals.Correct,
            totals.Missed,
            totals.FalseAlarm,
            totals.Confusion,
            der,
            jer,
            mappings);
    }

    private static Dictionary<string, List<(double Start, double End)>> MergeReferenceSegments(
        List<MeetingEvalReferenceSegment> segments,
        double durationSeconds)
    {
        Dictionary<string, List<(double Start, double End)>> collected = new(StringComparer.Ordinal);
        foreach (MeetingEvalReferenceSegment segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment.SpeakerId))
            {
                continue;
            }

            double start = Math.Clamp(segment.Start, 0, durationSeconds);
            double end = Math.Clamp(segment.End, 0, durationSeconds);
            if (end - start <= Epsilon)
            {
                continue;
            }

            if (!collected.TryGetValue(segment.SpeakerId, out List<(double Start, double End)>? list))
            {
                list = [];
                collected.Add(segment.SpeakerId, list);
            }

            list.Add((start, end));
        }

        return collected.ToDictionary(pair => pair.Key, pair => Merge(pair.Value), StringComparer.Ordinal);
    }

    private static Dictionary<int, List<(double Start, double End)>> MergeRunSegments(
        IReadOnlyList<SpeakerSegmentResult> hypothesis,
        double durationSeconds)
    {
        Dictionary<int, List<(double Start, double End)>> collected = new();
        foreach (SpeakerSegmentResult segment in hypothesis)
        {
            double start = Math.Clamp(segment.Start.TotalSeconds, 0, durationSeconds);
            double end = Math.Clamp(segment.End.TotalSeconds, 0, durationSeconds);
            if (end - start <= Epsilon)
            {
                continue;
            }

            if (!collected.TryGetValue(segment.SpeakerId, out List<(double Start, double End)>? list))
            {
                list = [];
                collected.Add(segment.SpeakerId, list);
            }

            list.Add((start, end));
        }

        return collected.ToDictionary(pair => pair.Key, pair => Merge(pair.Value));
    }

    private static List<double> BuildTimeline(
        Dictionary<string, List<(double Start, double End)>> mergedReference,
        Dictionary<int, List<(double Start, double End)>> mergedRun,
        List<double> referenceBoundaries,
        double collarSeconds,
        double durationSeconds)
    {
        var boundaries = new List<double> { 0, durationSeconds };
        boundaries.AddRange(referenceBoundaries);
        foreach (List<(double Start, double End)> segments in mergedReference.Values)
        {
            boundaries.AddRange(segments.SelectMany(segment => new[] { segment.Start, segment.End }));
        }

        foreach (List<(double Start, double End)> segments in mergedRun.Values)
        {
            boundaries.AddRange(segments.SelectMany(segment => new[] { segment.Start, segment.End }));
        }

        AddCollarBoundaries(boundaries, referenceBoundaries, collarSeconds, durationSeconds);

        return boundaries
            .Where(value => value >= 0 && value <= durationSeconds)
            .Distinct()
            .OrderBy(value => value)
            .ToList();
    }

    private static void AddCollarBoundaries(
        List<double> boundaries,
        List<double> referenceBoundaries,
        double collarSeconds,
        double durationSeconds)
    {
        if (collarSeconds <= 0)
        {
            return;
        }

        foreach (double boundary in referenceBoundaries)
        {
            boundaries.Add(Math.Clamp(boundary - collarSeconds, 0, durationSeconds));
            boundaries.Add(Math.Clamp(boundary + collarSeconds, 0, durationSeconds));
        }
    }

    private static List<Interval> BuildIntervals(
        List<double> timeline,
        Dictionary<string, List<(double Start, double End)>> mergedReference,
        Dictionary<int, List<(double Start, double End)>> mergedRun,
        List<double> referenceBoundaries,
        double collarSeconds)
    {
        var intervals = new List<Interval>();
        for (int i = 0; i < timeline.Count - 1; i++)
        {
            double start = timeline[i];
            double end = timeline[i + 1];
            if (end - start <= Epsilon)
            {
                continue;
            }

            double midpoint = (start + end) / 2.0;
            HashSet<string> referenceActive = ActiveReferenceSpeakers(mergedReference, midpoint);
            HashSet<int> runActive = ActiveRunSpeakers(mergedRun, midpoint);
            bool inCollar = IsInCollar(referenceBoundaries, midpoint, collarSeconds);
            intervals.Add(new Interval(start, end, referenceActive, runActive, !inCollar));
        }

        return intervals;
    }

    private static HashSet<string> ActiveReferenceSpeakers(
        Dictionary<string, List<(double Start, double End)>> mergedReference,
        double midpoint)
        => mergedReference
            .Where(pair => pair.Value.Any(segment => segment.Start <= midpoint && midpoint < segment.End))
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);

    private static HashSet<int> ActiveRunSpeakers(
        Dictionary<int, List<(double Start, double End)>> mergedRun,
        double midpoint)
        => mergedRun
            .Where(pair => pair.Value.Any(segment => segment.Start <= midpoint && midpoint < segment.End))
            .Select(pair => pair.Key)
            .ToHashSet();

    private static bool IsInCollar(List<double> referenceBoundaries, double midpoint, double collarSeconds)
        => collarSeconds > 0 && referenceBoundaries.Any(boundary => Math.Abs(midpoint - boundary) < collarSeconds - Epsilon);

    private static double[,] BuildWeights(List<Interval> intervals, List<string> referenceIds, List<int> runIds)
    {
        double[,] weights = new double[referenceIds.Count, runIds.Count];
        foreach (Interval interval in intervals)
        {
            foreach (string referenceId in interval.Reference)
            {
                foreach (int runId in interval.Run)
                {
                    weights[referenceIds.IndexOf(referenceId), runIds.IndexOf(runId)] += interval.End - interval.Start;
                }
            }
        }

        return weights;
    }

    private static (Dictionary<int, string> RunToReference, Dictionary<string, int> ReferenceToRun) MapAssignment(
        List<(int ReferenceIndex, int RunIndex)> assignment,
        double[,] weights,
        List<string> referenceIds,
        List<int> runIds)
    {
        Dictionary<int, string> runToReference = new();
        Dictionary<string, int> referenceToRun = new();
        foreach ((int referenceIndex, int runIndex) in assignment)
        {
            if (weights[referenceIndex, runIndex] <= Epsilon)
            {
                continue;
            }

            runToReference[runIds[runIndex]] = referenceIds[referenceIndex];
            referenceToRun[referenceIds[referenceIndex]] = runIds[runIndex];
        }

        return (runToReference, referenceToRun);
    }

    private static Dictionary<int, double> BuildRunOverlap(
        List<int> runIds,
        Dictionary<int, string> runToReference,
        double[,] weights,
        List<string> referenceIds)
    {
        Dictionary<int, double> runOverlap = new();
        foreach (int runId in runIds)
        {
            runOverlap[runId] = runToReference.TryGetValue(runId, out string? referenceId)
                ? weights[referenceIds.IndexOf(referenceId), runIds.IndexOf(runId)]
                : 0;
        }

        return runOverlap;
    }

    private static DiarizationTotals AccumulateScores(
        List<Interval> intervals,
        Dictionary<int, string> runToReference,
        List<string> referenceIds)
    {
        var totals = new DiarizationTotals(
            referenceIds.ToDictionary(value => value, _ => 0.0, StringComparer.Ordinal),
            referenceIds.ToDictionary(value => value, _ => 0.0, StringComparer.Ordinal),
            referenceIds.ToDictionary(value => value, _ => 0.0, StringComparer.Ordinal));
        foreach (Interval interval in intervals.Where(interval => interval.Scored))
        {
            AccumulateInterval(totals, interval, runToReference);
        }

        return totals;
    }

    private static void AccumulateInterval(
        DiarizationTotals totals,
        Interval interval,
        Dictionary<int, string> runToReference)
    {
        double seconds = interval.End - interval.Start;
        bool hasReference = interval.Reference.Count > 0;
        bool hasRun = interval.Run.Count > 0;
        if (hasReference)
        {
            totals.ReferenceSpeech += seconds;
            foreach (string referenceId in interval.Reference)
            {
                totals.ReferenceDuration[referenceId] += seconds;
            }
        }

        if (!hasReference)
        {
            if (hasRun)
            {
                totals.FalseAlarm += seconds;
            }

            return;
        }

        if (!hasRun)
        {
            totals.Missed += seconds;
            return;
        }

        AccumulateMatched(totals, interval, seconds, runToReference);
    }

    private static void AccumulateMatched(
        DiarizationTotals totals,
        Interval interval,
        double seconds,
        Dictionary<int, string> runToReference)
    {
        foreach (int runId in interval.Run)
        {
            if (runToReference.TryGetValue(runId, out string? mappedReference))
            {
                totals.MappedRunDuration[mappedReference] += seconds;
                if (interval.Reference.Contains(mappedReference))
                {
                    totals.CorrectDuration[mappedReference] += seconds;
                }
            }
        }

        HashSet<string> mappedRunSpeakers = interval.Run
            .Where(runToReference.ContainsKey)
            .Select(runId => runToReference[runId])
            .ToHashSet(StringComparer.Ordinal);
        bool exactMatch = interval.Reference.Count > 0
            && mappedRunSpeakers.Count == interval.Run.Count
            && interval.Reference.SetEquals(mappedRunSpeakers);
        if (exactMatch)
        {
            totals.Correct += seconds;
        }
        else
        {
            totals.Confusion += seconds;
        }
    }

    private static List<(double Start, double End)> Merge(List<(double Start, double End)> segments)
    {
        List<(double Start, double End)> sorted = segments.OrderBy(segment => segment.Start).ThenBy(segment => segment.End).ToList();
        var merged = new List<(double Start, double End)>();
        foreach ((double start, double end) in sorted)
        {
            if (merged.Count == 0 || start > merged[^1].End + Epsilon)
            {
                merged.Add((start, end));
            }
            else if (end > merged[^1].End)
            {
                merged[^1] = (merged[^1].Start, end);
            }
        }

        return merged;
    }

    private static List<(int ReferenceIndex, int RunIndex)> MaximumWeightAssignment(double[,] weights)
    {
        int referenceCount = weights.GetLength(0);
        int runCount = weights.GetLength(1);
        if (referenceCount == 0 || runCount == 0)
        {
            return [];
        }

        bool transpose = referenceCount > runCount;
        int rows = Math.Min(referenceCount, runCount);
        int columns = Math.Max(referenceCount, runCount);
        var problem = new HungarianProblem(BuildCostMatrix(weights, rows, columns, transpose), rows, columns);
        problem.Solve();

        var assignment = new List<(int ReferenceIndex, int RunIndex)>();
        foreach ((int row, int column) in problem.Assignment())
        {
            assignment.Add(transpose
                ? (ReferenceIndex: column, RunIndex: row)
                : (ReferenceIndex: row, RunIndex: column));
        }

        return assignment;
    }

    private static double[,] BuildCostMatrix(double[,] weights, int rows, int columns, bool transpose)
    {
        double[,] matrix = new double[rows, columns];
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                matrix[row, column] = transpose
                    ? weights[column, row]
                    : weights[row, column];
            }
        }

        return matrix;
    }

    private sealed class DiarizationTotals
    {
        internal DiarizationTotals(
            Dictionary<string, double> referenceDuration,
            Dictionary<string, double> mappedRunDuration,
            Dictionary<string, double> correctDuration)
        {
            ReferenceDuration = referenceDuration;
            MappedRunDuration = mappedRunDuration;
            CorrectDuration = correctDuration;
        }

        internal Dictionary<string, double> ReferenceDuration { get; }

        internal Dictionary<string, double> MappedRunDuration { get; }

        internal Dictionary<string, double> CorrectDuration { get; }

        internal double ReferenceSpeech { get; set; }

        internal double Correct { get; set; }

        internal double Missed { get; set; }

        internal double FalseAlarm { get; set; }

        internal double Confusion { get; set; }
    }

    /// <summary>Hungarian solver over a dense weight matrix, one augmenting row at a time.</summary>
    private sealed class HungarianProblem
    {
        private readonly double[,] matrix;
        private readonly int rows;
        private readonly int columns;
        private readonly double[] rowPotential;
        private readonly double[] columnPotential;
        private readonly int[] columnRow;
        private readonly int[] previousColumn;

        internal HungarianProblem(double[,] matrix, int rows, int columns)
        {
            this.matrix = matrix;
            this.rows = rows;
            this.columns = columns;
            rowPotential = new double[rows + 1];
            columnPotential = new double[columns + 1];
            columnRow = new int[columns + 1];
            previousColumn = new int[columns + 1];
        }

        internal void Solve()
        {
            for (int row = 1; row <= rows; row++)
            {
                AugmentRow(row);
            }
        }

        internal List<(int Row, int Column)> Assignment()
        {
            var pairs = new List<(int Row, int Column)>();
            for (int column = 1; column <= columns; column++)
            {
                if (columnRow[column] == 0)
                {
                    continue;
                }

                pairs.Add((columnRow[column] - 1, column - 1));
            }

            return pairs;
        }

        private void AugmentRow(int row)
        {
            columnRow[0] = row;
            int currentColumn = 0;
            double[] minimum = Enumerable.Repeat(double.PositiveInfinity, columns + 1).ToArray();
            bool[] used = new bool[columns + 1];
            do
            {
                used[currentColumn] = true;
                int currentRow = columnRow[currentColumn];
                int nextColumn = SelectNextColumn(currentRow, currentColumn, minimum, used, out double delta);
                ShiftPotentials(minimum, used, delta);
                currentColumn = nextColumn;
            }
            while (columnRow[currentColumn] != 0);

            ApplyAugmentingPath(currentColumn);
        }

        private int SelectNextColumn(int currentRow, int currentColumn, double[] minimum, bool[] used, out double delta)
        {
            delta = double.PositiveInfinity;
            int nextColumn = 0;
            for (int column = 1; column <= columns; column++)
            {
                if (used[column])
                {
                    continue;
                }

                double reducedCost = -matrix[currentRow - 1, column - 1] - rowPotential[currentRow] - columnPotential[column];
                if (reducedCost < minimum[column] - Epsilon)
                {
                    minimum[column] = reducedCost;
                    previousColumn[column] = currentColumn;
                }

                if (minimum[column] < delta - Epsilon)
                {
                    delta = minimum[column];
                    nextColumn = column;
                }
            }

            return nextColumn;
        }

        private void ShiftPotentials(double[] minimum, bool[] used, double delta)
        {
            for (int column = 0; column <= columns; column++)
            {
                if (used[column])
                {
                    rowPotential[columnRow[column]] += delta;
                    columnPotential[column] -= delta;
                }
                else
                {
                    minimum[column] -= delta;
                }
            }
        }

        private void ApplyAugmentingPath(int currentColumn)
        {
            do
            {
                int prior = previousColumn[currentColumn];
                columnRow[currentColumn] = columnRow[prior];
                currentColumn = prior;
            }
            while (currentColumn != 0);
        }
    }

    private sealed record Interval(
        double Start,
        double End,
        HashSet<string> Reference,
        HashSet<int> Run,
        bool Scored);
}
