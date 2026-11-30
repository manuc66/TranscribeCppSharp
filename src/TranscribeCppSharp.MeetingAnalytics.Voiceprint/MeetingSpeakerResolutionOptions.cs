namespace TranscribeCppSharp.MeetingAnalytics.Voiceprint;

using System;
using TranscribeCppSharp.MeetingAnalytics;
using TranscribeCppSharp.Voiceprint;

/// <summary>Optional identity resolution for meeting analytics. Anonymous by default.</summary>
public sealed record MeetingSpeakerResolutionOptions(
    AmbiguityPolicy IdentityPolicy,
    MeetingAnalyticsOptions? AnalyticsOptions = null,
    AudioQualityPolicy? AudioQuality = null,
    bool PersistUnknownSpeakers = true,
    int MaxSnippetsPerSpeaker = 3,
    int MinTurnMs = 0,
    int PaddingMs = 0,
    int MaxSnippetMs = 0,
    string? ModelSha256 = null)
{
    /// <summary>Disabled by default. When enabled, duplicate person claims keep the strongest mean snippet evidence.</summary>
    public bool RejectDuplicatePersonMatches { get; init; }

    /// <summary>Optional maximum fraction of a snippet overlapped by other diarized speakers.</summary>
    public double? MaxSnippetOverlapRatio { get; init; }

    /// <summary>Query aggregation policy. Best preserves the existing behavior.</summary>
    public SpeakerQueryAggregation QueryAggregation { get; init; } = SpeakerQueryAggregation.Best;

    /// <summary>Enrollment scoring policy. Max preserves the existing behavior.</summary>
    public SpeakerEnrollmentAggregation EnrollmentAggregation { get; init; } = SpeakerEnrollmentAggregation.Max;

    /// <summary>Optional open-set score normalization. None preserves raw cosine thresholds.</summary>
    public VoiceprintScoreNormalization ScoreNormalization { get; init; } = VoiceprintScoreNormalization.None;

    /// <summary>Validates structural options; thresholds remain caller-calibrated.</summary>
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(IdentityPolicy);
        IdentityPolicy.Validate();
        AnalyticsOptions?.Validate();
        AudioQuality?.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSnippetsPerSpeaker);
        ArgumentOutOfRangeException.ThrowIfNegative(MinTurnMs);
        ArgumentOutOfRangeException.ThrowIfNegative(PaddingMs);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxSnippetMs);
        if (MaxSnippetOverlapRatio is { } overlapRatio && (double.IsNaN(overlapRatio) || overlapRatio < 0.0 || overlapRatio > 1.0))
        {
            throw new ArgumentOutOfRangeException("MaxSnippetOverlapRatio"); // NOSONAR
        }

        if (!Enum.IsDefined(QueryAggregation))
        {
            throw new ArgumentOutOfRangeException("QueryAggregation"); // NOSONAR
        }

        if (!Enum.IsDefined(EnrollmentAggregation))
        {
            throw new ArgumentOutOfRangeException("EnrollmentAggregation"); // NOSONAR
        }

        if (!Enum.IsDefined(ScoreNormalization))
        {
            throw new ArgumentOutOfRangeException("ScoreNormalization"); // NOSONAR
        }
    }
}
