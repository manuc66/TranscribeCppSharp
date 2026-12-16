namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Authenticated encryption for vault-backed local stores.
/// Format (TCSVP002): magic(8) | keyId(16) | nonce(12) | tag(16) | ciphertext.
/// </summary>
internal static class VaultCipher
{
    internal const int KeySize = 32;
    internal const int KeyIdSize = 16;

    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static ReadOnlySpan<byte> Magic => "TCSVP002"u8;

    internal static bool HasMagic(ReadOnlySpan<byte> data)
        => data.Length >= Magic.Length && data[..Magic.Length].SequenceEqual(Magic);

    internal static byte[] ReadKeyId(ReadOnlySpan<byte> data)
    {
        const int HeaderLength = 8 + KeyIdSize + NonceSize + TagSize;
        if (data.Length < HeaderLength || !HasMagic(data))
        {
            throw new InvalidDataException("Not a vault-encrypted voiceprint document.");
        }

        return data.Slice(Magic.Length, KeyIdSize).ToArray();
    }

    internal static byte[] Encrypt(
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> keyId,
        string purpose)
    {
        ValidateKey(key);
        ValidateKeyId(keyId);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
        byte[] ciphertext = GC.AllocateUninitializedArray<byte>(plaintext.Length);
        byte[] tag = new byte[TagSize];
        byte[] associatedData = AssociatedData(keyId, purpose);
        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
        }

        byte[] output = new byte[Magic.Length + KeyIdSize + NonceSize + TagSize + ciphertext.Length];
        Magic.CopyTo(output);
        keyId.CopyTo(output.AsSpan(Magic.Length));
        nonce.CopyTo(output.AsSpan(Magic.Length + KeyIdSize));
        tag.CopyTo(output.AsSpan(Magic.Length + KeyIdSize + NonceSize));
        ciphertext.CopyTo(output.AsSpan(Magic.Length + KeyIdSize + NonceSize + TagSize));
        CryptographicOperations.ZeroMemory(associatedData);
        return output;
    }

    internal static byte[] Decrypt(
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> keyId,
        string purpose)
    {
        ValidateKey(key);
        ValidateKeyId(keyId);
        const int HeaderLength = 8 + KeyIdSize + NonceSize + TagSize;
        if (data.Length < HeaderLength
            || !HasMagic(data)
            || !data.Slice(Magic.Length, KeyIdSize).SequenceEqual(keyId))
        {
            throw new InvalidDataException("Not a vault-encrypted voiceprint document for this key.");
        }

        ReadOnlySpan<byte> nonce = data.Slice(Magic.Length + KeyIdSize, NonceSize);
        ReadOnlySpan<byte> tag = data.Slice(Magic.Length + KeyIdSize + NonceSize, TagSize);
        ReadOnlySpan<byte> ciphertext = data[HeaderLength..];
        byte[] plaintext = GC.AllocateUninitializedArray<byte>(ciphertext.Length);
        byte[] associatedData = AssociatedData(keyId, purpose);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
            return plaintext;
        }
        catch (CryptographicException ex)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new InvalidDataException("The encrypted voiceprint file cannot be decrypted with the key in the OS vault.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    internal static void ValidateKey(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeySize)
        {
            throw new InvalidDataException(
                $"The voiceprint key in the OS vault is {key.Length} bytes; expected {KeySize} bytes.");
        }
    }

    internal static void ValidateKeyId(ReadOnlySpan<byte> keyId)
    {
        if (keyId.Length != KeyIdSize)
        {
            throw new InvalidDataException(
                $"The voiceprint key identifier is {keyId.Length} bytes; expected {KeyIdSize} bytes.");
        }
    }

    private static byte[] AssociatedData(ReadOnlySpan<byte> keyId, string purpose)
    {
        if (string.IsNullOrWhiteSpace(purpose))
        {
            throw new ArgumentException("Encryption purpose must not be empty.", nameof(purpose));
        }

        byte[] purposeBytes = Encoding.UTF8.GetBytes(purpose);
        byte[] result = new byte[Magic.Length + KeyIdSize + 1 + purposeBytes.Length];
        Magic.CopyTo(result);
        keyId.CopyTo(result.AsSpan(Magic.Length));
        result[Magic.Length + KeyIdSize] = (byte)'|';
        purposeBytes.CopyTo(result.AsSpan(Magic.Length + KeyIdSize + 1));
        CryptographicOperations.ZeroMemory(purposeBytes);
        return result;
    }
}
