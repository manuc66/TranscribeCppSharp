namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Local pending/identifiable unknown-speaker store whose JSON document is
/// encrypted at rest with AES-256-GCM using the versioned key in the OS vault.
/// </summary>
public sealed class EncryptedJsonUnknownSpeakerStore : IUnknownSpeakerStore
{
    internal const string DefaultKeyName = "voiceprints";
    internal const string EncryptionPurpose = "unknown-speakers";
    private readonly EncryptedJsonFile<UnknownSpeaker> file;
    private readonly string path;

    /// <summary>Creates an encrypted unknown-speaker store using the OS vault and the shared default key.</summary>
    public EncryptedJsonUnknownSpeakerStore(string path)
        : this(path, OsVaultSecretStore.Instance, DefaultKeyName)
    {
    }

    /// <summary>Creates an encrypted unknown-speaker store using the given vault and key name.</summary>
    public EncryptedJsonUnknownSpeakerStore(string path, IVaultSecretStore vault, string keyName = DefaultKeyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
        this.path = path;
        file = new EncryptedJsonFile<UnknownSpeaker>(
            path,
            vault,
            keyName,
            EncryptionPurpose,
            JsonUnknownSpeakerStore.JsonOptions);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<UnknownSpeaker>> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var _ = await VoiceprintVaultLock.AcquireAsync(path, cancellationToken).ConfigureAwait(false);
        return await file.LoadCoreLockedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<UnknownSpeaker> AddOrUpdateAsync(UnknownSpeaker speaker, CancellationToken cancellationToken = default)
    {
        Validate(speaker);
        using var _ = await VoiceprintVaultLock.AcquireAsync(path, cancellationToken).ConfigureAwait(false);
        UnknownSpeaker[] current = await file.LoadCoreLockedAsync(cancellationToken).ConfigureAwait(false);
        UnknownSpeaker[] updated = current
            .Where(s => !string.Equals(s.UnknownId, speaker.UnknownId, StringComparison.Ordinal))
            .Append(speaker)
            .ToArray();
        await file.SaveCoreLockedAsync(updated, cancellationToken).ConfigureAwait(false);
        return speaker;
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveAsync(string unknownId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unknownId);
        using var _ = await VoiceprintVaultLock.AcquireAsync(path, cancellationToken).ConfigureAwait(false);
        if (!File.Exists(path))
        {
            return false;
        }

        UnknownSpeaker[] current = await file.LoadCoreLockedAsync(cancellationToken).ConfigureAwait(false);
        UnknownSpeaker[] kept = current
            .Where(s => !string.Equals(s.UnknownId, unknownId, StringComparison.Ordinal))
            .ToArray();
        if (kept.Length == current.Length)
        {
            return false;
        }

        if (kept.Length == 0)
        {
            file.ClearFileLocked();
            return true;
        }

        await file.SaveCoreLockedAsync(kept, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Deletes the store file without needing the encryption key.</summary>
    public async ValueTask<bool> ClearAsync(CancellationToken cancellationToken = default)
    {
        using var _ = await VoiceprintVaultLock.AcquireAsync(path, cancellationToken).ConfigureAwait(false);
        return file.ClearFileLocked();
    }

    internal static ValueTask<UnknownSpeaker[]?> ReadForRotationAsync(
        string path,
        IVaultSecretStore vault,
        string keyName,
        CancellationToken cancellationToken)
        => EncryptedJsonFile<UnknownSpeaker>.ReadForRotationAsync(
            path,
            vault,
            keyName,
            EncryptionPurpose,
            JsonUnknownSpeakerStore.JsonOptions,
            cancellationToken);

    internal static ValueTask WriteWithKeyAsync(
        string path,
        UnknownSpeaker[] items,
        byte[] keyId,
        byte[] key,
        CancellationToken cancellationToken)
        => EncryptedJsonFile<UnknownSpeaker>.WriteWithKeyAsync(
            path,
            items,
            EncryptionPurpose,
            JsonUnknownSpeakerStore.JsonOptions,
            keyId,
            key,
            cancellationToken);

    internal static ValueTask ClearFileAsync(string path, CancellationToken cancellationToken)
        => EncryptedJsonVoiceprintStore.ClearFileAsync(path, cancellationToken);

    private static void Validate(UnknownSpeaker speaker)
    {
        ArgumentNullException.ThrowIfNull(speaker);
        ArgumentException.ThrowIfNullOrWhiteSpace(speaker.UnknownId);
        ArgumentException.ThrowIfNullOrWhiteSpace(speaker.EmbeddingModelId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(speaker.Dimension);
        ArgumentNullException.ThrowIfNull(speaker.Embeddings);
        ArgumentNullException.ThrowIfNull(speaker.Sources);
    }
}
