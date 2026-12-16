namespace TranscribeCppSharp.Voiceprint;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Shared encrypted-file mechanics for the vault-backed voiceprint and
/// unknown-speaker stores. Callers hold the store's <see cref="VoiceprintVaultLock"/>.
/// </summary>
internal sealed class EncryptedJsonFile<T>
    where T : class
{
    internal const int MaxDocumentBytes = 64 * 1024 * 1024;

    private static ReadOnlySpan<byte> LegacyV1Magic => "TCSVP001"u8;

    private readonly string path;
    private readonly IVaultSecretStore vault;
    private readonly string keyName;
    private readonly string purpose;
    private readonly JsonSerializerOptions jsonOptions;

    public EncryptedJsonFile(
        string path,
        IVaultSecretStore vault,
        string keyName,
        string purpose,
        JsonSerializerOptions jsonOptions)
    {
        this.path = path;
        this.vault = vault;
        this.keyName = keyName;
        this.purpose = purpose;
        this.jsonOptions = jsonOptions;
    }

    public async ValueTask<T[]> LoadCoreLockedAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        byte[] raw = await ReadBoundedAsync(path, cancellationToken).ConfigureAwait(false);
        if (raw.Length == 0)
        {
            return [];
        }

        if (VaultCipher.HasMagic(raw))
        {
            return await DecodeEncryptedLockedAsync(raw, cancellationToken).ConfigureAwait(false);
        }

        if (raw.AsSpan().StartsWith(LegacyV1Magic))
        {
            throw new InvalidDataException(
                "The saved voiceprint store uses an obsolete encrypted format (TCSVP001); re-enroll the voices.");
        }

        T[] legacy;
        try
        {
            legacy = JsonSerializer.Deserialize<T[]>(raw, jsonOptions) ?? [];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }

        if (legacy.Length == 0)
        {
            File.Delete(path);
            return legacy;
        }

        await SaveCoreLockedAsync(legacy, cancellationToken).ConfigureAwait(false);
        return legacy;
    }

    public async ValueTask SaveCoreLockedAsync(T[] items, CancellationToken cancellationToken)
    {
        if (items.Length == 0)
        {
            DeleteIfExists();
            return;
        }

        byte[] plaintext = SerializeBounded(items);
        try
        {
            (byte[] keyId, byte[] key) = await VaultKeyRing
                .GetOrCreateActiveKeyAsync(vault, keyName, cancellationToken)
                .ConfigureAwait(false);
            byte[] encrypted = VaultCipher.Encrypt(plaintext, key, keyId, purpose);
            await OwnerOnlyJsonFile.WriteAllBytesAsync(path, encrypted, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public bool ClearFileLocked()
    {
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    public static async ValueTask<T[]?> ReadForRotationAsync(
        string path,
        IVaultSecretStore vault,
        string keyName,
        string purpose,
        JsonSerializerOptions jsonOptions,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        byte[] raw = await ReadBoundedAsync(path, cancellationToken).ConfigureAwait(false);
        if (raw.Length == 0)
        {
            return null;
        }

        byte[] plaintext;
        if (VaultCipher.HasMagic(raw))
        {
            byte[] keyId = VaultCipher.ReadKeyId(raw);
            byte[] key = await VaultKeyRing.TryGetExistingAsync(
                vault,
                VaultKeyRing.KeySecretName(keyName, keyId),
                cancellationToken).ConfigureAwait(false)
                ?? throw new VoiceprintVaultException(
                    "The voiceprint encryption key is missing from the OS vault; saved voices cannot be decrypted.");
            plaintext = VaultCipher.Decrypt(raw, key, keyId, purpose);
        }
        else
        {
            if (raw.AsSpan().StartsWith(LegacyV1Magic))
            {
                throw new InvalidDataException(
                    "The saved voiceprint store uses an obsolete encrypted format (TCSVP001); re-enroll the voices.");
            }

            plaintext = raw;
            raw = [];
        }

        try
        {
            return JsonSerializer.Deserialize<T[]>(plaintext, jsonOptions) ?? [];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    public static async ValueTask WriteWithKeyAsync(
        string path,
        T[] items,
        string purpose,
        JsonSerializerOptions jsonOptions,
        byte[] keyId,
        byte[] key,
        CancellationToken cancellationToken)
    {
        if (items.Length == 0)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return;
        }

        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(items, jsonOptions);
        if (plaintext.Length > MaxDocumentBytes)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new InvalidDataException(
                $"The encrypted store would be {plaintext.Length} bytes, above the {MaxDocumentBytes} byte limit.");
        }

        try
        {
            byte[] encrypted = VaultCipher.Encrypt(plaintext, key, keyId, purpose);
            await OwnerOnlyJsonFile.WriteAllBytesAsync(path, encrypted, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private async ValueTask<T[]> DecodeEncryptedLockedAsync(byte[] raw, CancellationToken cancellationToken)
    {
        byte[] keyId = VaultCipher.ReadKeyId(raw);
        byte[] key = await VaultKeyRing.TryGetExistingAsync(
            vault,
            VaultKeyRing.KeySecretName(keyName, keyId),
            cancellationToken).ConfigureAwait(false)
            ?? throw new VoiceprintVaultException(
                "The voiceprint encryption key is missing from the OS vault; saved voices cannot be decrypted. Re-enroll them.");
        byte[] plaintext = VaultCipher.Decrypt(raw, key, keyId, purpose);
        try
        {
            return JsonSerializer.Deserialize<T[]>(plaintext, jsonOptions) ?? [];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private byte[] SerializeBounded(T[] items)
    {
        byte[] plaintext = JsonSerializer.SerializeToUtf8Bytes(items, jsonOptions);
        if (plaintext.Length > MaxDocumentBytes)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new InvalidDataException(
                $"The encrypted store would be {plaintext.Length} bytes, above the {MaxDocumentBytes} byte limit.");
        }

        return plaintext;
    }

    private static async ValueTask<byte[]> ReadBoundedAsync(string path, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"The voiceprint store is {info.Length} bytes, above the {MaxDocumentBytes} byte limit.");
        }

        return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
    }

    private void DeleteIfExists()
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
