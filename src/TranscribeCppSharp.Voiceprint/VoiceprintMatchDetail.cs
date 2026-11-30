namespace TranscribeCppSharp.Voiceprint;

/// <summary>Detailed bounded matching result used for diagnostics.</summary>
public sealed record VoiceprintMatchDetail(
    SpeakerMatch Best,
    IReadOnlyList<VoiceprintSnippetMatch> SnippetMatches,
    int WinningSnippetIndex);
