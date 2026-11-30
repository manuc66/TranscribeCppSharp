namespace TranscribeCppSharp.UI.Services;

using TranscribeCppSharp.UI.Models;

/// <summary>Local-only voice enrollment and speaker suggestions for the UI.</summary>
public interface IVoiceprintService
{
    Task<IReadOnlyList<VoiceprintProfile>> LoadProfilesAsync(CancellationToken cancellationToken = default);

    Task<bool> HasStoredDataAsync(CancellationToken cancellationToken = default);

    Task<VoiceprintProfile> EnrollFileAsync(
        string displayName,
        string audioPath,
        VoiceprintSettings settings,
        CancellationToken cancellationToken = default);

    Task<VoiceprintProfile> EnrollSpeakerAsync(
        TranscriptionResult result,
        string audioPath,
        int speakerId,
        string displayName,
        VoiceprintSettings settings,
        CancellationToken cancellationToken = default);

    Task<VoiceprintProfile> IdentifyUnknownAsync(
        string unknownId,
        string displayName,
        CancellationToken cancellationToken = default);

    Task<VoiceResolutionResult> ResolveAsync(
        TranscriptionResult result,
        string audioPath,
        VoiceprintSettings settings,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);

    Task RemoveProfileAsync(string personId, CancellationToken cancellationToken = default);

    Task ClearAllAsync(CancellationToken cancellationToken = default);
}
