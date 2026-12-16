namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Retrieves/creates versioned random 256-bit data keys through an
/// <see cref="IVaultSecretStore"/> and caches key material for the process lifetime.
/// </summary>
internal static class VaultKeyRing
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly ConditionalWeakTable<IVaultSecretStore, Dictionary<string, byte[]>> Cache = new();

    internal static string ActiveSecretName(string keyName) => keyName + ".active";

    internal static string KeySecretName(string keyName, ReadOnlySpan<byte> keyId)
        => keyName + ".key." + Convert.ToHexString(keyId).ToLowerInvariant();

    public static async ValueTask<byte[]?> TryGetExistingAsync(
        IVaultSecretStore vault,
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, byte[]> keys = Cache.GetOrCreateValue(vault);
            if (keys.TryGetValue(name, out byte[]? cached))
            {
                return cached;
            }

            byte[]? existing = await TryReadVaultAsync(vault, name, cancellationToken).ConfigureAwait(false);
            if (existing is null)
            {
                return null;
            }

            VaultCipher.ValidateKey(existing);
            keys[name] = existing;
            return existing;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async ValueTask SetAndCacheAsync(
        IVaultSecretStore vault,
        string name,
        byte[] secret,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(secret);

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteVaultAsync(vault, name, secret, cancellationToken).ConfigureAwait(false);
            Cache.GetOrCreateValue(vault)[name] = secret;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async ValueTask<byte[]?> GetActiveKeyIdAsync(
        IVaultSecretStore vault,
        string keyName,
        CancellationToken cancellationToken = default)
    {
        byte[]? keyId = await TryReadVaultAsync(
            vault,
            ActiveSecretName(keyName),
            cancellationToken).ConfigureAwait(false);
        if (keyId is not null)
        {
            VaultCipher.ValidateKeyId(keyId);
        }

        return keyId;
    }

    public static async ValueTask SetActiveKeyIdAsync(
        IVaultSecretStore vault,
        string keyName,
        byte[] keyId,
        CancellationToken cancellationToken = default)
    {
        VaultCipher.ValidateKeyId(keyId);
        await WriteVaultAsync(vault, ActiveSecretName(keyName), keyId, cancellationToken).ConfigureAwait(false);
    }

    public static async ValueTask<(byte[] KeyId, byte[] Key)> GetOrCreateActiveKeyAsync(
        IVaultSecretStore vault,
        string keyName,
        CancellationToken cancellationToken = default)
    {
        byte[]? keyId = await GetActiveKeyIdAsync(vault, keyName, cancellationToken).ConfigureAwait(false);
        if (keyId is not null)
        {
            byte[]? key = await TryGetExistingAsync(
                vault,
                KeySecretName(keyName, keyId),
                cancellationToken).ConfigureAwait(false);
            if (key is not null)
            {
                return (keyId, key);
            }
        }

        (byte[] newKeyId, byte[] newKey) = await StageNewKeyAsync(vault, keyName, cancellationToken).ConfigureAwait(false);
        await SetActiveKeyIdAsync(vault, keyName, newKeyId, cancellationToken).ConfigureAwait(false);
        return (newKeyId, newKey);
    }

    public static async ValueTask<(byte[] KeyId, byte[] Key)> StageNewKeyAsync(
        IVaultSecretStore vault,
        string keyName,
        CancellationToken cancellationToken = default)
    {
        byte[] keyId = RandomNumberGenerator.GetBytes(VaultCipher.KeyIdSize);
        byte[] key = RandomNumberGenerator.GetBytes(VaultCipher.KeySize);
        await SetAndCacheAsync(
            vault,
            KeySecretName(keyName, keyId),
            key,
            cancellationToken).ConfigureAwait(false);
        return (keyId, key);
    }

    public static async ValueTask DeleteKeyEntryAsync(
        IVaultSecretStore vault,
        string keyName,
        byte[] keyId,
        CancellationToken cancellationToken = default)
    {
        string name = KeySecretName(keyName, keyId);
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, byte[]> keys = Cache.GetOrCreateValue(vault);
            if (keys.Remove(name, out byte[]? cached))
            {
                CryptographicOperations.ZeroMemory(cached);
            }

            await DeleteVaultAsync(vault, name, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async ValueTask DeleteActiveKeyAsync(
        IVaultSecretStore vault,
        string keyName,
        CancellationToken cancellationToken = default)
    {
        byte[]? keyId;
        try
        {
            keyId = await GetActiveKeyIdAsync(vault, keyName, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            // A corrupt pointer must not stop a user from deleting local data.
            keyId = null;
        }

        if (keyId is not null)
        {
            await DeleteKeyEntryAsync(vault, keyName, keyId, cancellationToken).ConfigureAwait(false);
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DeleteVaultAsync(vault, ActiveSecretName(keyName), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async ValueTask<byte[]?> TryReadVaultAsync(
        IVaultSecretStore vault,
        string name,
        CancellationToken cancellationToken)
    {
        try
        {
            return await vault.TryGetAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch (VoiceprintVaultException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new VoiceprintVaultException($"The OS secret vault could not be read: {ex.Message}", ex);
        }
    }

    private static async ValueTask WriteVaultAsync(
        IVaultSecretStore vault,
        string name,
        byte[] secret,
        CancellationToken cancellationToken)
    {
        try
        {
            await vault.SetAsync(name, secret, cancellationToken).ConfigureAwait(false);
        }
        catch (VoiceprintVaultException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new VoiceprintVaultException($"The value could not be stored in the OS secret vault: {ex.Message}", ex);
        }
    }

    private static async ValueTask DeleteVaultAsync(
        IVaultSecretStore vault,
        string name,
        CancellationToken cancellationToken)
    {
        try
        {
            await vault.DeleteAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch (VoiceprintVaultException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new VoiceprintVaultException($"The value could not be removed from the OS secret vault: {ex.Message}", ex);
        }
    }
}
