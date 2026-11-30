namespace TranscribeCppSharp.UI.Models;

/// <summary>One enrolled local voice. Contains no audio and no certainty claim.</summary>
public sealed record VoiceprintProfile(
    string PersonId,
    string DisplayName,
    int SampleCount,
    DateTimeOffset CreatedAt);
