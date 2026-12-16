namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Local voiceprint store whose JSON document is encrypted at rest with
/// AES-256-GCM using a versioned key kept in an OS vault
/// (<see cref="IVaultSecretStore"/>).
/// </summary>
/// <remarks>
/// New files are always encrypted. An existing plaintext JSON store is read
/// once and immediately rewritten encrypted; if the vault is unavailable the
/// call fails instead of writing or migrating to plaintext. Operations are
/// serialized across threads and processes by <see cref="VoiceprintVaultLock"/>.
/// </remarks>
public sealed class EncryptedJsonVoiceprintStore : IVoiceprintStore
{
    internal const string DefaultKeyName = "voiceprints";
    internal const string EncryptionPurpose = "voiceprints";
    private readonly EncryptedJsonFile<Voiceprint> file;

    /// <summary>Creates an encrypted voiceprint store using the OS vault and the default key name.</summary>
    public EncryptedJsonVoiceprintStore(string path)
        : this(path, OsVaultSecretStore.Instance, DefaultKeyName)
    {
    }

    /// <summary>Creates an encrypted voiceprint store using the given vault and key name.</summary>
    public EncryptedJsonVoiceprintStore(string path, IVaultSecretStore vault, string keyName = DefaultKeyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
        Path = path;
        file = new EncryptedJsonFile<Voiceprint>(
            path,
            vault,
            keyName,
            EncryptionPurpose,
            JsonVoiceprintStore.JsonOptions);
    }

    private string Path { get; }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Voiceprint>> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var _ = await VoiceprintVaultLock.AcquireAsync(Path, cancellationToken).ConfigureAwait(false);
        return await file.LoadCoreLockedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<Voiceprint> AddOrUpdateAsync(Voiceprint voiceprint, CancellationToken cancellationToken = default)
    {
        Validate(voiceprint);
        using var _ = await VoiceprintVaultLock.AcquireAsync(Path, cancellationToken).ConfigureAwait(false);
        Voiceprint[] current = await file.LoadCoreLockedAsync(cancellationToken).ConfigureAwait(false);
        Voiceprint[] updated = current
            .Where(v => !string.Equals(v.PersonId, voiceprint.PersonId, StringComparison.Ordinal))
            .Append(voiceprint)
            .ToArray();
        await file.SaveCoreLockedAsync(updated, cancellationToken).ConfigureAwait(false);
        return voiceprint;
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveAsync(string personId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(personId);
        using var _ = await VoiceprintVaultLock.AcquireAsync(Path, cancellationToken).ConfigureAwait(false);
        if (!File.Exists(Path))
        {
            return false;
        }

        Voiceprint[] current = await file.LoadCoreLockedAsync(cancellationToken).ConfigureAwait(false);
        Voiceprint[] kept = current
            .Where(v => !string.Equals(v.PersonId, personId, StringComparison.Ordinal))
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
        using var _ = await VoiceprintVaultLock.AcquireAsync(Path, cancellationToken).ConfigureAwait(false);
        return file.ClearFileLocked();
    }

    internal static ValueTask<Voiceprint[]?> ReadForRotationAsync(
        string path,
        IVaultSecretStore vault,
        string keyName,
        CancellationToken cancellationToken)
        => EncryptedJsonFile<Voiceprint>.ReadForRotationAsync(
            path,
            vault,
            keyName,
            EncryptionPurpose,
            JsonVoiceprintStore.JsonOptions,
            cancellationToken);

    internal static ValueTask WriteWithKeyAsync(
        string path,
        Voiceprint[] items,
        byte[] keyId,
        byte[] key,
        CancellationToken cancellationToken)
        => EncryptedJsonFile<Voiceprint>.WriteWithKeyAsync(
            path,
            items,
            EncryptionPurpose,
            JsonVoiceprintStore.JsonOptions,
            keyId,
            key,
            cancellationToken);

    internal static ValueTask ClearFileAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return ValueTask.CompletedTask;
    }

    private static void Validate(Voiceprint voiceprint)
    {
        ArgumentNullException.ThrowIfNull(voiceprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceprint.PersonId);
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceprint.DisplayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceprint.EmbeddingModelId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(voiceprint.Dimension);
        ArgumentNullException.ThrowIfNull(voiceprint.Embeddings);
    }
}
