namespace MeetingAnalyticsEval;

using System;
using System.Collections.Generic;
using System.Linq;
using TranscribeCppSharp.MeetingAnalytics.Voiceprint;
using TranscribeCppSharp.Voiceprint;

/// <summary>Sweeps MinScore/MinMargin, replaying snippet and acceptance policies. No automatic production threshold.</summary>
public static class MeetingEvalCalibrator
{
    private const string Note =
        "Provisional on this corpus only. Apply manually. No universal threshold, no production accuracy claim.";

    public static MeetingEvalCalibration Calibrate(IReadOnlyList<MeetingEvalSpeakerResult> rows)
        => Calibrate(rows, new MeetingEvalCalibrationOptions());

    public static MeetingEvalCalibration Calibrate(IReadOnlyList<MeetingEvalSpeakerResult> rows, MeetingEvalCalibrationOptions options)
        => Calibrate(string.Empty, rows, options);

    public static MeetingEvalCalibration Calibrate(string group, IReadOnlyList<MeetingEvalSpeakerResult> rows)
        => Calibrate(group, rows, new MeetingEvalCalibrationOptions());

    public static MeetingEvalCalibration Calibrate(string group, IReadOnlyList<MeetingEvalSpeakerResult> rows, MeetingEvalCalibrationOptions options)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(options);
        List<MeetingEvalSpeakerResult> policyRows = rows.ToList();

        IEnumerable<SpeakerMatch> snippetMatches = policyRows
            .SelectMany(row => row.SnippetDiagnostics)
            .Where(diagnostic => diagnostic.Embedded && diagnostic.Match is not null)
            .Select(diagnostic => diagnostic.Match!);
        List<double> scoreGrid = Grid(
            -1.0,
            1.0,
            0.025,
            policyRows.Where(r => double.IsFinite(r.BestScore)).Select(r => r.BestScore)
                .Concat(snippetMatches.Where(match => double.IsFinite(match.EffectiveScore)).Select(match => match.EffectiveScore)));
        List<double> marginGrid = Grid(
            0.0,
            2.0,
            0.025,
            policyRows.Where(r => double.IsFinite(r.Margin)).Select(r => r.Margin)
                .Concat(snippetMatches.Where(match => double.IsFinite(match.EffectiveMargin)).Select(match => match.EffectiveMargin)));
        var candidates = new List<MeetingEvalCalibrationCandidate>(scoreGrid.Count * marginGrid.Count);

        foreach (double minScore in scoreGrid)
        {
            foreach (double minMargin in marginGrid)
            {
                candidates.Add(Evaluate(policyRows, minScore, minMargin, options));
            }
        }

        MeetingEvalCalibrationCandidate best = candidates
            .OrderBy(c => double.IsNaN(c.BalancedErrorRate) ? double.PositiveInfinity : c.BalancedErrorRate)
            .ThenBy(c => double.IsNaN(c.Far) ? double.PositiveInfinity : c.Far)
            .ThenBy(c => double.IsNaN(c.Frr) ? double.PositiveInfinity : c.Frr)
            .ThenByDescending(c => c.Accuracy)
            .ThenByDescending(c => c.UnknownRejectionRate)
            .ThenBy(c => c.MinScore)
            .ThenBy(c => c.MinMargin)
            .First();

        return new MeetingEvalCalibration(group, best, candidates.Count, candidates, Note);
    }

    public static MeetingEvalCalibrationSet CalibrateSet(IReadOnlyList<MeetingEvalSpeakerResult> rows)
        => CalibrateSet(rows, new MeetingEvalCalibrationOptions());

    public static MeetingEvalCalibrationSet CalibrateSet(IReadOnlyList<MeetingEvalSpeakerResult> rows, MeetingEvalCalibrationOptions options)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(options);

        List<MeetingEvalCalibration> byLanguage = rows
            .GroupBy(r => r.Language, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Calibrate(g.Key, g.ToList(), options))
            .ToList();
        List<MeetingEvalCalibration> byCondition = rows
            .GroupBy(r => r.Condition, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Calibrate(g.Key, g.ToList(), options))
            .ToList();

        return new MeetingEvalCalibrationSet(Calibrate(string.Empty, rows, options), byLanguage, byCondition);
    }

    private static MeetingEvalCalibrationCandidate Evaluate(
        List<MeetingEvalSpeakerResult> rows,
        double minScore,
        double minMargin,
        MeetingEvalCalibrationOptions options)
    {
        List<CalibrationRow> candidates = rows.Select(row => new CalibrationRow(row)).ToList();
        foreach (CalibrationRow candidate in candidates)
        {
            ApplyDecision(candidate, minScore, minMargin, options);
        }

        if (options.ReplayDuplicateVeto)
        {
            ApplyDuplicateVeto(candidates);
        }

        return BuildCandidate(candidates, minScore, minMargin);
    }

    private static void ApplyDecision(
        CalibrationRow candidate,
        double minScore,
        double minMargin,
        MeetingEvalCalibrationOptions options)
    {
        MeetingEvalSpeakerResult row = candidate.Row;
        if (options.QueryAggregation == SpeakerQueryAggregation.Best && row.SnippetDiagnostics.Count > 0)
        {
            ApplyBestSnippet(candidate, row, minScore, minMargin);
        }
        else
        {
            ApplyRowScores(candidate, row, minScore, minMargin);
        }

        candidate.PersonCorrect = candidate.Target
            && !string.IsNullOrEmpty(candidate.ExpectedPersonId)
            && string.Equals(candidate.ExpectedPersonId, candidate.ActualPersonId, StringComparison.Ordinal);
        if (!options.ReplayDuplicateVeto && row.AcceptancePolicyRejected && candidate.Decision == SpeakerIdentityDecision.Known)
        {
            candidate.Decision = SpeakerIdentityDecision.Ambiguous;
        }
    }

    private static void ApplyBestSnippet(
        CalibrationRow candidate,
        MeetingEvalSpeakerResult row,
        double minScore,
        double minMargin)
    {
        SpeakerMatch? best = null;
        var knownScores = new List<(string? PersonId, double Score)>();
        foreach (MeetingSpeakerSnippetDiagnostic diagnostic in row.SnippetDiagnostics)
        {
            best = ConsiderSnippet(diagnostic, best, knownScores, minScore, minMargin);
        }

        candidate.Decision = best is null ? SpeakerIdentityDecision.Unknown : Classify(best.EffectiveScore, best.EffectiveMargin, minScore, minMargin);
        candidate.ActualPersonId = best?.PersonId ?? row.ActualPersonId;
        candidate.Score = best?.EffectiveScore ?? double.NaN;
        candidate.Margin = best?.EffectiveMargin ?? double.NaN;
        candidate.RawMargin = best?.Margin ?? double.NaN;
        double[] matchingKnownScores = knownScores
            .Where(item => string.Equals(item.PersonId, candidate.ActualPersonId, StringComparison.Ordinal))
            .Select(item => item.Score)
            .ToArray();
        candidate.EvidenceScore = matchingKnownScores.Length > 0 ? matchingKnownScores.Average() : double.NaN;
    }

    private static SpeakerMatch? ConsiderSnippet(
        MeetingSpeakerSnippetDiagnostic diagnostic,
        SpeakerMatch? best,
        List<(string? PersonId, double Score)> knownScores,
        double minScore,
        double minMargin)
    {
        if (!diagnostic.Embedded || diagnostic.Match is null)
        {
            return best;
        }

        SpeakerMatch match = diagnostic.Match;
        SpeakerIdentityDecision decision = Classify(match.EffectiveScore, match.EffectiveMargin, minScore, minMargin);
        if (best is null || IsBetter(decision, match.EffectiveScore, match.EffectiveMargin, best))
        {
            best = match with { Decision = decision };
        }

        if (decision == SpeakerIdentityDecision.Known && double.IsFinite(match.EffectiveScore))
        {
            knownScores.Add((match.PersonId, match.EffectiveScore));
        }

        return best;
    }

    private static void ApplyRowScores(
        CalibrationRow candidate,
        MeetingEvalSpeakerResult row,
        double minScore,
        double minMargin)
    {
        candidate.Decision = Classify(row.BestScore, row.Margin, minScore, minMargin);
        candidate.ActualPersonId = row.ActualPersonId;
        candidate.Score = row.BestScore;
        candidate.Margin = row.Margin;
        candidate.RawMargin = double.IsNaN(row.RawMargin) ? row.Margin : row.RawMargin;
        candidate.EvidenceScore = row.BestScore;
    }

    private static void ApplyDuplicateVeto(List<CalibrationRow> candidates)
    {
        foreach (IGrouping<(string MeetingId, string PersonId), CalibrationRow> group in candidates
            .Where(candidate => candidate.Decision == SpeakerIdentityDecision.Known && candidate.ActualPersonId is not null)
            .GroupBy(candidate => (candidate.Row.MeetingId, candidate.ActualPersonId!)))
        {
            RejectDuplicates(group);
        }
    }

    private static void RejectDuplicates(IGrouping<(string MeetingId, string PersonId), CalibrationRow> group)
    {
        if (group.Count() < 2)
        {
            return;
        }

        CalibrationRow keeper = group
            .OrderBy(candidate => Descending(candidate.EvidenceScore))
            .ThenBy(candidate => Descending(candidate.RawMargin))
            .ThenBy(candidate => candidate.Row.RunSpeakerId)
            .First();
        foreach (CalibrationRow duplicate in group.Where(candidate => !ReferenceEquals(candidate, keeper)))
        {
            duplicate.Decision = SpeakerIdentityDecision.Ambiguous;
        }
    }

    private static MeetingEvalCalibrationCandidate BuildCandidate(
        List<CalibrationRow> candidates,
        double minScore,
        double minMargin)
    {
        List<CalibrationRow> evaluated = candidates.Where(candidate => candidate.Row.HasExpectation).ToList();
        CalibrationCounts counts = CountOutcomes(evaluated, minScore);
        double far = counts.FalseAccept + counts.TrueReject == 0 ? double.NaN : (double)counts.FalseAccept / (counts.FalseAccept + counts.TrueReject);
        double frr = counts.TrueAccept + counts.FalseReject == 0 ? double.NaN : (double)counts.FalseReject / (counts.TrueAccept + counts.FalseReject);
        double unknownRejectionRate = counts.UnknownCount == 0 ? double.NaN : (double)counts.UnknownRejected / counts.UnknownCount;
        double accuracy = counts.Total == 0 ? double.NaN : (double)(counts.TrueAccept + counts.TrueReject) / counts.Total;

        return new MeetingEvalCalibrationCandidate(
            minScore,
            minMargin,
            counts.Total,
            counts.TargetCount,
            counts.NonTargetCount,
            counts.UnknownCount,
            counts.PersonCorrectCount,
            counts.TrueAccept,
            counts.FalseAccept,
            counts.FalseReject,
            counts.TrueReject,
            counts.UnknownRejected,
            counts.KnownCount,
            counts.AmbiguousCount,
            far,
            frr,
            unknownRejectionRate,
            accuracy,
            (far + frr) / 2.0,
            counts.Total == 0 ? double.NaN : (double)counts.KnownCount / counts.Total);
    }

    private static CalibrationCounts CountOutcomes(List<CalibrationRow> evaluated, double minScore)
        => new(
            Total: evaluated.Count,
            TargetCount: evaluated.Count(candidate => candidate.Target),
            NonTargetCount: evaluated.Count(candidate => candidate.NonTarget),
            UnknownCount: evaluated.Count(candidate => candidate.ExpectedPersonId is null),
            PersonCorrectCount: evaluated.Count(candidate => candidate.PersonCorrect),
            TrueAccept: evaluated.Count(candidate => candidate.Decision == SpeakerIdentityDecision.Known && candidate.PersonCorrect),
            FalseAccept: evaluated.Count(candidate => candidate.Decision == SpeakerIdentityDecision.Known && candidate.NonTarget),
            FalseReject: evaluated.Count(candidate => candidate.Target && !(candidate.Decision == SpeakerIdentityDecision.Known && candidate.PersonCorrect)),
            TrueReject: evaluated.Count(candidate => candidate.Decision != SpeakerIdentityDecision.Known && candidate.NonTarget),
            UnknownRejected: evaluated.Count(candidate => candidate.ExpectedPersonId is null && candidate.Decision != SpeakerIdentityDecision.Known),
            KnownCount: evaluated.Count(candidate => candidate.Decision == SpeakerIdentityDecision.Known),
            AmbiguousCount: evaluated.Count(candidate => double.IsFinite(candidate.Score)
                && candidate.Score >= minScore
                && candidate.Decision != SpeakerIdentityDecision.Known));

    private static SpeakerIdentityDecision Classify(double score, double margin, double minScore, double minMargin)
    {
        if (!double.IsFinite(score) || double.IsNaN(margin))
        {
            return SpeakerIdentityDecision.Unknown;
        }

        if (score >= minScore && margin >= minMargin)
        {
            return SpeakerIdentityDecision.Known;
        }

        return score >= minScore ? SpeakerIdentityDecision.Ambiguous : SpeakerIdentityDecision.Unknown;
    }

    private static bool IsBetter(
        SpeakerIdentityDecision decision,
        double score,
        double margin,
        SpeakerMatch current)
    {
        int rank = DecisionRank(decision);
        int currentRank = DecisionRank(current.Decision);
        if (rank != currentRank)
        {
            return rank > currentRank;
        }

        if (double.IsNaN(score))
        {
            return false;
        }

        if (double.IsNaN(current.EffectiveScore))
        {
            return true;
        }

        if (Math.Abs(score - current.EffectiveScore) > double.Epsilon)
        {
            return score > current.EffectiveScore;
        }

        if (double.IsNaN(margin))
        {
            return false;
        }

        if (double.IsNaN(current.EffectiveMargin))
        {
            return true;
        }

        return margin > current.EffectiveMargin;
    }

    private static int DecisionRank(SpeakerIdentityDecision decision) => decision switch
    {
        SpeakerIdentityDecision.Known => 2,
        SpeakerIdentityDecision.Ambiguous => 1,
        _ => 0,
    };

    private static double Descending(double value)
    {
        if (double.IsNaN(value))
        {
            return double.PositiveInfinity;
        }

        if (double.IsPositiveInfinity(value))
        {
            return double.NegativeInfinity;
        }

        if (double.IsNegativeInfinity(value))
        {
            return double.PositiveInfinity;
        }

        return -value;
    }

    private sealed class CalibrationRow
    {
        public CalibrationRow(MeetingEvalSpeakerResult row)
        {
            Row = row;
        }

        public MeetingEvalSpeakerResult Row { get; }
        public bool Target => Row.Target;
        public bool NonTarget => Row.NonTarget;
        public string? ExpectedPersonId => Row.ExpectedPersonId;
        public SpeakerIdentityDecision Decision { get; set; }
        public string? ActualPersonId { get; set; }
        public bool PersonCorrect { get; set; }
        public double Score { get; set; }
        public double Margin { get; set; }
        public double RawMargin { get; set; }
        public double EvidenceScore { get; set; }
    }

    private static List<double> Grid(double min, double max, double step, IEnumerable<double> observed)
    {
        var values = new SortedSet<double> { min, max, 0.0 };
        for (double value = min; value <= max + 1e-9; value += step)
        {
            values.Add(Math.Round(Math.Clamp(value, min, max), 6));
        }

        foreach (double value in observed)
        {
            values.Add(Math.Clamp(value, min, max));
        }

        return values.ToList();
    }

    private sealed record CalibrationCounts(
        int Total,
        int TargetCount,
        int NonTargetCount,
        int UnknownCount,
        int PersonCorrectCount,
        int TrueAccept,
        int FalseAccept,
        int FalseReject,
        int TrueReject,
        int UnknownRejected,
        int KnownCount,
        int AmbiguousCount);
}
