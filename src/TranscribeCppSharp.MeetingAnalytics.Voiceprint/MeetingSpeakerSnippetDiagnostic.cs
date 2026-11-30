namespace TranscribeCppSharp.MeetingAnalytics.Voiceprint;

using System;
using TranscribeCppSharp.Voiceprint;

/// <summary>Per-snippet identity diagnostic. Contains no raw PCM or embedding vectors.</summary>
public sealed record MeetingSpeakerSnippetDiagnostic(
    int RunSpeakerId,
    int SnippetIndex,
    int CandidateCount,
    bool Embedded,
    TimeSpan Start,
    TimeSpan End,
    int SampleCount,
    double DurationMs,
    double OverlapRatio,
    float DiarizationProbability,
    AudioQuality? Quality,
    SpeakerMatch? Match,
    bool WinningSnippet,
    string? SkipReason,
    TimeSpan? ExtractedStart = null,
    TimeSpan? ExtractedEnd = null);
