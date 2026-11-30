namespace TranscribeCppSharp.UI.Models;

using TranscribeCppSharp.Voiceprint;

/// <summary>One speaker suggestion produced by local voice recognition.</summary>
public sealed record ResolvedSpeaker(
    int SpeakerId,
    SpeakerIdentityDecision Decision,
    string? PersonId,
    string? DisplayName,
    string? UnknownId,
    double Score,
    double Margin,
    TimeSpan TalkTime);

/// <summary>Recognition suggestions for the current transcript.</summary>
public sealed record VoiceResolutionResult(IReadOnlyList<ResolvedSpeaker> Speakers);
