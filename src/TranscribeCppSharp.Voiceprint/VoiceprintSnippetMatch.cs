namespace TranscribeCppSharp.Voiceprint;

/// <summary>Match for one primary or recheck snippet.</summary>
public sealed record VoiceprintSnippetMatch(
    int SnippetIndex,
    SpeakerMatch Match);
