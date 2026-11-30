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
        Dictionary<string, List<(double Start, double End)>> reference = new(StringComparer.Ordinal);
        Dictionary<int, List<(double Start, double End)>> run = new();
        var referenceBoundaries = new List<double>();

        foreach (MeetingEvalReferenceSegment segment in meeting.ReferenceSegments)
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

            if (!reference.TryGetValue(segment.SpeakerId, out List<(double Start, double End)>? segments))
            {
                segments = [];
                reference.Add(segment.SpeakerId, segments);
            }

            segments.Add((start, end));
        }

        foreach (SpeakerSegmentResult segment in hypothesis)
        {
            double start = Math.Clamp(segment.Start.TotalSeconds, 0, durationSeconds);
            double end = Math.Clamp(segment.End.TotalSeconds, 0, durationSeconds);
            if (end - start <= Epsilon)
            {
                continue;
            }

            if (!run.TryGetValue(segment.SpeakerId, out List<(double Start, double End)>? segments))
            {
                segments = [];
                run.Add(segment.SpeakerId, segments);
            }

            segments.Add((start, end));
        }

        Dictionary<string, List<(double Start, double End)>> mergedReference = reference
            .ToDictionary(pair => pair.Key, pair => Merge(pair.Value), StringComparer.Ordinal);
        Dictionary<int, List<(double Start, double End)>> mergedRun = run
            .ToDictionary(pair => pair.Key, pair => Merge(pair.Value));
        referenceBoundaries.AddRange(mergedReference.Values.SelectMany(segments => segments.SelectMany(segment => new[] { segment.Start, segment.End })));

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

        if (collarSeconds > 0)
        {
            foreach (double boundary in referenceBoundaries)
            {
                boundaries.Add(Math.Clamp(boundary - collarSeconds, 0, durationSeconds));
                boundaries.Add(Math.Clamp(boundary + collarSeconds, 0, durationSeconds));
            }
        }

        List<double> timeline = boundaries
            .Where(value => value >= 0 && value <= durationSeconds)
            .Distinct()
            .OrderBy(value => value)
            .ToList();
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
            HashSet<string> referenceActive = mergedReference
                .Where(pair => pair.Value.Any(segment => segment.Start <= midpoint && midpoint < segment.End))
                .Select(pair => pair.Key)
                .ToHashSet(StringComparer.Ordinal);
            HashSet<int> runActive = mergedRun
                .Where(pair => pair.Value.Any(segment => segment.Start <= midpoint && midpoint < segment.End))
                .Select(pair => pair.Key)
                .ToHashSet();
            bool inCollar = collarSeconds > 0 && referenceBoundaries.Any(boundary => Math.Abs(midpoint - boundary) < collarSeconds - Epsilon);
            intervals.Add(new Interval(start, end, referenceActive, runActive, !inCollar));
        }

        List<string> referenceIds = mergedReference.Keys.OrderBy(value => value, StringComparer.Ordinal).ToList();
        List<int> runIds = mergedRun.Keys.OrderBy(value => value).ToList();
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

        List<(int ReferenceIndex, int RunIndex)> assignment = MaximumWeightAssignment(weights);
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

        double referenceSpeech = 0;
        double correct = 0;
        double missed = 0;
        double falseAlarm = 0;
        double confusion = 0;
        Dictionary<string, double> referenceDuration = referenceIds.ToDictionary(value => value, _ => 0.0, StringComparer.Ordinal);
        Dictionary<string, double> mappedRunDuration = referenceIds.ToDictionary(value => value, _ => 0.0, StringComparer.Ordinal);
        Dictionary<string, double> correctDuration = referenceIds.ToDictionary(value => value, _ => 0.0, StringComparer.Ordinal);

        foreach (Interval interval in intervals.Where(interval => interval.Scored))
        {
            double seconds = interval.End - interval.Start;
            if (interval.Reference.Count > 0)
            {
                referenceSpeech += seconds;
                foreach (string referenceId in interval.Reference)
                {
                    referenceDuration[referenceId] += seconds;
                }
            }

            if (interval.Reference.Count == 0 && interval.Run.Count > 0)
            {
                falseAlarm += seconds;
            }
            else if (interval.Reference.Count > 0 && interval.Run.Count == 0)
            {
                missed += seconds;
            }
            else if (interval.Reference.Count > 0 && interval.Run.Count > 0)
            {
                foreach (int runId in interval.Run)
                {
                    if (runToReference.TryGetValue(runId, out string? mappedReference))
                    {
                        mappedRunDuration[mappedReference] += seconds;
                        if (interval.Reference.Contains(mappedReference))
                        {
                            correctDuration[mappedReference] += seconds;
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
                    correct += seconds;
                }
                else
                {
                    confusion += seconds;
                }
            }
        }

        Dictionary<int, double> runOverlap = new();
        foreach (int runId in runIds)
        {
            runOverlap[runId] = runToReference.TryGetValue(runId, out string? referenceId)
                ? weights[referenceIds.IndexOf(referenceId), runIds.IndexOf(runId)]
                : 0;
        }

        List<MeetingEvalSpeakerMapping> mappings = runIds
            .Select(runId => new MeetingEvalSpeakerMapping(
                runId,
                runToReference.TryGetValue(runId, out string? referenceId) ? referenceId : null,
                runOverlap[runId]))
            .ToList();
        int activeReferenceCount = referenceDuration.Count(pair => pair.Value > Epsilon);
        int activeRunCount = mergedRun.Keys.Count(runId => intervals.Any(interval => interval.Scored && interval.Run.Contains(runId)));
        int missedSpeakers = activeReferenceCount - referenceToRun.Count(pair => referenceDuration[pair.Key] > Epsilon);
        int extraSpeakers = activeRunCount - runToReference.Count(pair => intervals.Any(interval => interval.Scored && interval.Run.Contains(pair.Key)));
        double jaccardSum = referenceIds
            .Where(referenceId => referenceDuration[referenceId] > Epsilon)
            .Sum(referenceId =>
            {
                double union = referenceDuration[referenceId] + mappedRunDuration[referenceId] - correctDuration[referenceId];
                return union <= Epsilon ? 0 : correctDuration[referenceId] / union;
            });
        double der = referenceSpeech <= Epsilon ? double.NaN : (missed + falseAlarm + confusion) / referenceSpeech;
        double jer = activeReferenceCount == 0 ? double.NaN : 1.0 - jaccardSum / activeReferenceCount;

        return new MeetingEvalDiarizationResult(
            activeReferenceCount,
            activeRunCount,
            Math.Max(0, missedSpeakers),
            Math.Max(0, extraSpeakers),
            referenceSpeech,
            correct,
            missed,
            falseAlarm,
            confusion,
            der,
            jer,
            mappings);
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

        double[] rowPotential = new double[rows + 1];
        double[] columnPotential = new double[columns + 1];
        int[] columnRow = new int[columns + 1];
        int[] previousColumn = new int[columns + 1];
        for (int row = 1; row <= rows; row++)
        {
            columnRow[0] = row;
            int currentColumn = 0;
            double[] minimum = Enumerable.Repeat(double.PositiveInfinity, columns + 1).ToArray();
            bool[] used = new bool[columns + 1];
            do
            {
                used[currentColumn] = true;
                int currentRow = columnRow[currentColumn];
                double delta = double.PositiveInfinity;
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

                currentColumn = nextColumn;
            }
            while (columnRow[currentColumn] != 0);

            do
            {
                int prior = previousColumn[currentColumn];
                columnRow[currentColumn] = columnRow[prior];
                currentColumn = prior;
            }
            while (currentColumn != 0);
        }

        var assignment = new List<(int ReferenceIndex, int RunIndex)>();
        for (int column = 1; column <= columns; column++)
        {
            if (columnRow[column] == 0)
            {
                continue;
            }

            int row = columnRow[column] - 1;
            int matrixColumn = column - 1;
            assignment.Add(transpose
                ? (ReferenceIndex: matrixColumn, RunIndex: row)
                : (ReferenceIndex: row, RunIndex: matrixColumn));
        }

        return assignment;
    }

    private sealed record Interval(
        double Start,
        double End,
        HashSet<string> Reference,
        HashSet<int> Run,
        bool Scored);
}
