namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Maintenance operations shared by the two local voiceprint stores:
/// crypto-erase and key rotation.
/// </summary>
public static class VoiceprintVaultMaintenance
{
    private const string DefaultKeyName = "voiceprints";

    /// <summary>
    /// Deletes both encrypted stores and their active vault key. Works even
    /// when the vault key is already missing or the vault is unavailable, so
    /// local voice data can always be discarded.
    /// </summary>
    public static async ValueTask ClearAllAsync(
        IVaultSecretStore vault,
        string voiceprintPath,
        string unknownSpeakerPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceprintPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(unknownSpeakerPath);

        using var _ = await VoiceprintVaultLock
            .AcquireSetAsync([voiceprintPath, unknownSpeakerPath], cancellationToken)
            .ConfigureAwait(false);
        await EncryptedJsonVoiceprintStore.ClearFileAsync(voiceprintPath, cancellationToken).ConfigureAwait(false);
        await EncryptedJsonUnknownSpeakerStore.ClearFileAsync(unknownSpeakerPath, cancellationToken).ConfigureAwait(false);
        try
        {
            await VaultKeyRing.DeleteActiveKeyAsync(vault, DefaultKeyName, cancellationToken).ConfigureAwait(false);
        }
        catch (VoiceprintVaultException)
        {
            // The stores are gone; a leftover random key protects no voice data
            // and must not prevent clearing local biometric state.
        }
    }

    /// <summary>
    /// Rotates the shared vault key: writes both stores under a fresh key,
    /// switches the active key, then deletes the old key. If a write fails the
    /// old key is retained and every written file keeps its key id in its
    /// header, so the stores remain readable.
    /// </summary>
    /// <returns>The new key id as lowercase hexadecimal.</returns>
    public static async ValueTask<string> RotateKeyAsync(
        IVaultSecretStore vault,
        string voiceprintPath,
        string unknownSpeakerPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceprintPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(unknownSpeakerPath);

        using var _ = await VoiceprintVaultLock
            .AcquireSetAsync([voiceprintPath, unknownSpeakerPath], cancellationToken)
            .ConfigureAwait(false);

        Voiceprint[]? voices = await EncryptedJsonVoiceprintStore
            .ReadForRotationAsync(voiceprintPath, vault, DefaultKeyName, cancellationToken)
            .ConfigureAwait(false);
        UnknownSpeaker[]? unknowns = await EncryptedJsonUnknownSpeakerStore
            .ReadForRotationAsync(unknownSpeakerPath, vault, DefaultKeyName, cancellationToken)
            .ConfigureAwait(false);

        byte[]? previousKeyId = await VaultKeyRing
            .GetActiveKeyIdAsync(vault, DefaultKeyName, cancellationToken)
            .ConfigureAwait(false);
        (byte[] newKeyId, byte[] newKey) = await VaultKeyRing
            .StageNewKeyAsync(vault, DefaultKeyName, cancellationToken)
            .ConfigureAwait(false);

        if (voices is not null)
        {
            await EncryptedJsonVoiceprintStore
                .WriteWithKeyAsync(voiceprintPath, voices, newKeyId, newKey, cancellationToken)
                .ConfigureAwait(false);
        }

        if (unknowns is not null)
        {
            await EncryptedJsonUnknownSpeakerStore
                .WriteWithKeyAsync(unknownSpeakerPath, unknowns, newKeyId, newKey, cancellationToken)
                .ConfigureAwait(false);
        }

        await VaultKeyRing
            .SetActiveKeyIdAsync(vault, DefaultKeyName, newKeyId, cancellationToken)
            .ConfigureAwait(false);

        if (previousKeyId is not null && !previousKeyId.SequenceEqual(newKeyId))
        {
            try
            {
                await VaultKeyRing
                    .DeleteKeyEntryAsync(vault, DefaultKeyName, previousKeyId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (VoiceprintVaultException)
            {
                // The old key is now an orphan with no file referencing it; do
                // not report a failed rotation after both stores rotated.
            }
        }

        return Convert.ToHexString(newKeyId).ToLowerInvariant();
    }
}
