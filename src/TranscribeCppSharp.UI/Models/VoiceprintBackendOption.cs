namespace TranscribeCppSharp.UI.Models;

/// <summary>A labelled local voice model backend.</summary>
public sealed record VoiceprintBackendOption(
    VoiceprintBackend Value,
    string Label,
    string Description);
