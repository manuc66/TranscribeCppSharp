namespace MeetingAnalyticsEval;

using System;
using System.Collections.Generic;
using TranscribeCppSharp.MeetingAnalytics.Voiceprint;
using TranscribeCppSharp.Voiceprint;

/// <summary>Local annotated meeting corpus. Paths resolve relative to the manifest.</summary>
public sealed class MeetingEvalCorpus
{
    public List<MeetingEvalCase> Meetings { get; init; } = [];
}

/// <summary>One meeting with manual per-run or time-aligned reference expectations. Null means unknown.</summary>
public sealed class MeetingEvalCase
{
    public string Audio { get; init; } = string.Empty;
    public string Language { get; init; } = string.Empty;
    public string Condition { get; init; } = string.Empty;
    public Dictionary<int, string?> ExpectedSpeakers { get; init; } = [];

    /// <summary>Optional time-aligned ground truth. When present, run clusters are mapped automatically.</summary>
    public List<MeetingEvalReferenceSegment> ReferenceSegments { get; init; } = [];

    /// <summary>Reference speaker id to enrolled person id; null means expected unknown.</summary>
    public Dictionary<string, string?> ExpectedPersonIds { get; init; } = [];

    /// <summary>DER collar around reference boundaries. Zero disables the collar.</summary>
    public int CollarMs { get; init; } = 250;
}

/// <summary>One annotated reference-speaker interval, in seconds from the start of the meeting audio.</summary>
public sealed record MeetingEvalReferenceSegment(string SpeakerId, double Start, double End);

/// <summary>Optimal temporal mapping from one diarizer cluster to a reference speaker.</summary>
public sealed record MeetingEvalSpeakerMapping(
    int RunSpeakerId,
    string? ReferenceSpeakerId,
    double OverlapSeconds);

/// <summary>Diarization-only metrics, independent from voiceprint identity.</summary>
public sealed record MeetingEvalDiarizationResult(
    int ReferenceSpeakerCount,
    int HypothesisSpeakerCount,
    int MissedSpeakerCount,
    int ExtraSpeakerCount,
    double ReferenceSpeechSeconds,
    double CorrectSeconds,
    double MissedSpeechSeconds,
    double FalseAlarmSeconds,
    double SpeakerConfusionSeconds,
    double Der,
    double Jer,
    IReadOnlyList<MeetingEvalSpeakerMapping> Mappings);

/// <summary>Raw speaker-row evaluation before threshold calibration.</summary>
public sealed record MeetingEvalSpeakerResult(
    string MeetingId,
    string Language,
    string Condition,
    int RunSpeakerId,
    bool HasExpectation,
    string? ExpectedPersonId,
    string? ActualPersonId,
    bool PersonCorrect,
    bool Target,
    bool NonTarget,
    SpeakerIdentityDecision Decision,
    double BestScore,
    double SecondBestScore,
    double Margin,
    int ReverifiedCount,
    string? UnknownId,
    string? ReferenceSpeakerId,
    double ReferenceOverlapSeconds,
    IReadOnlyList<MeetingSpeakerSnippetDiagnostic> SnippetDiagnostics,
    bool AcceptancePolicyRejected,
    double RawBestScore = double.NaN,
    double RawSecondBestScore = double.NaN,
    double RawMargin = double.NaN,
    double? CohortMean = null,
    double? CohortStdDev = null,
    bool MissedByDiarization = false);

/// <summary>One meeting E2E result.</summary>
public sealed record MeetingEvalResult(
    string MeetingId,
    string Audio,
    string Language,
    string Condition,
    double DurationMs,
    int SpeakerCount,
    int EvaluatedSpeakerCount,
    int TargetCount,
    int NonTargetCount,
    int UnknownCount,
    int PersonCorrectCount,
    int TrueAccept,
    int FalseAccept,
    int FalseReject,
    int TrueReject,
    int UnknownRejected,
    int AmbiguousCount,
    double ResolveWallMs,
    double ResolveCpuMs,
    List<MeetingEvalSpeakerResult> Speakers,
    MeetingEvalDiarizationResult? Diarization,
    MeetingEvalDiarizationResult? IdentityDiarization = null);

/// <summary>Local speaker embedding backend used by the evaluation runner.</summary>
public enum MeetingEvalSpeakerBackend
{
    SherpaOnnx,
    ReDimNet2,
}

internal static class MeetingEvalMetricDefinitions
{
    public const string Identity =
        "FAR=falseAccept/(falseAccept+trueReject); FRR=targetIdentificationFailures/targets; undefined rates are NaN.";
}

/// <summary>Aggregate E2E metrics. No production accuracy claim.</summary>
public sealed record MeetingEvalSummary(
    int TotalMeetings,
    int TotalSpeakers,
    int EvaluatedSpeakers,
    int TargetCount,
    int NonTargetCount,
    int UnknownCount,
    int PersonCorrectCount,
    int TrueAccept,
    int FalseAccept,
    int FalseReject,
    int TrueReject,
    int UnknownRejected,
    int AmbiguousCount,
    double Far,
    double Frr,
    double UnknownRejectionRate,
    double PersonCorrectRate,
    double Accuracy,
    double BalancedErrorRate,
    double Coverage,
    double AudioSecondsTotal,
    double ResolveWallMsTotal,
    double ResolveCpuMsTotal,
    double ResolveCpuMsPerAudioSecond,
    int DiarizationMeetings,
    int ReferenceSpeakerCount,
    int HypothesisSpeakerCount,
    int MissedSpeakerCount,
    int ExtraSpeakerCount,
    double ReferenceSpeechSecondsTotal,
    double DiarizationCorrectSecondsTotal,
    double DiarizationMissedSecondsTotal,
    double DiarizationFalseAlarmSecondsTotal,
    double DiarizationConfusionSecondsTotal,
    double DiarizationDer,
    double DiarizationJer)
{
    /// <summary>Configuration and corpus identity needed to interpret this summary.</summary>
    public MeetingEvalRunContext? RunContext { get; init; }

    /// <summary>Confidence intervals; clustered bootstrap resamples whole meetings.</summary>
    public MeetingEvalUncertainty? Uncertainty { get; init; }
}

/// <summary>Shared provenance embedded in every evaluation artifact.</summary>
public sealed record MeetingEvalRunContext(
    string CorpusPath,
    string CorpusSha256,
    bool OracleIdentity,
    double MinScore,
    double MinMargin,
    int MaxRechecks,
    int MaxSnippetsPerSpeaker,
    int MinTurnMs,
    int PaddingMs,
    int MaxSnippetMs,
    double? MaxSnippetOverlapRatio,
    bool RejectDuplicatePersonMatches,
    bool PersistUnknownSpeakers,
    int NumThreads,
    SpeakerQueryAggregation QueryAggregation,
    SpeakerEnrollmentAggregation EnrollmentAggregation,
    VoiceprintScoreNormalization ScoreNormalization,
    string AsrModelPath,
    string DiarizerModelPath,
    string SpeakerModelPath,
    string SpeakerModelId,
    string? SpeakerModelSha256,
    string VoiceprintStorePath,
    string UnknownSpeakerStorePath,
    DateTimeOffset GeneratedAtUtc,
    string IdentityMetricSemantics = MeetingEvalMetricDefinitions.Identity,
    MeetingEvalSpeakerBackend SpeakerBackend = MeetingEvalSpeakerBackend.SherpaOnnx)
{
    /// <summary>Open-set identity accounting; target misidentification is a false reject.</summary>
    public const string IdentityMetricDefinition = MeetingEvalMetricDefinitions.Identity;
}

/// <summary>Eval output.</summary>
public sealed record MeetingEvalResults(
    MeetingEvalSummary Summary,
    List<MeetingEvalResult> Meetings)
{
    /// <summary>True when identity used reference turns while Diarization still scores system output.</summary>
    public bool OracleIdentity { get; init; }

    /// <summary>Query aggregation used for final identity matching.</summary>
    public SpeakerQueryAggregation QueryAggregation { get; init; }

    /// <summary>Enrollment scoring used for final identity matching.</summary>
    public SpeakerEnrollmentAggregation EnrollmentAggregation { get; init; }

    /// <summary>Open-set score normalization used for final identity matching.</summary>
    public VoiceprintScoreNormalization ScoreNormalization { get; init; }

    /// <summary>Configuration and corpus identity needed to interpret every output.</summary>
    public MeetingEvalRunContext? RunContext { get; init; }
}

/// <summary>Controls replay of aggregation and acceptance policies during calibration.</summary>
public sealed record MeetingEvalCalibrationOptions(
    SpeakerQueryAggregation QueryAggregation = SpeakerQueryAggregation.Best,
    bool ReplayDuplicateVeto = false);

/// <summary>One calibrated threshold candidate.</summary>
public sealed record MeetingEvalCalibrationCandidate(
    double MinScore,
    double MinMargin,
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
    int AmbiguousCount,
    double Far,
    double Frr,
    double UnknownRejectionRate,
    double Accuracy,
    double BalancedErrorRate,
    double Coverage);

/// <summary>Provisional calibration result.</summary>
public sealed record MeetingEvalCalibration(
    string Group,
    MeetingEvalCalibrationCandidate Best,
    int CandidateCount,
    List<MeetingEvalCalibrationCandidate> Candidates,
    string Note)
{
    /// <summary>Configuration and corpus identity needed to interpret these thresholds.</summary>
    public MeetingEvalRunContext? RunContext { get; init; }
}

/// <summary>Global + per-language + per-condition calibration.</summary>
public sealed record MeetingEvalCalibrationSet(
    MeetingEvalCalibration Global,
    List<MeetingEvalCalibration> ByLanguage,
    List<MeetingEvalCalibration> ByCondition);
