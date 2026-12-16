namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Stores a named secret in the operating-system credential vault
/// (Windows DPAPI, macOS Keychain, Linux Secret Service).
/// </summary>
/// <remarks>
/// Secrets are encrypted/protected by the OS and are never written into the
/// application's data directory by this interface. A missing vault or key must
/// fail rather than silently fall back to plaintext.
/// </remarks>
public interface IVaultSecretStore
{
    /// <summary>Reads the secret stored under <paramref name="name"/>, or null when none exists.</summary>
    ValueTask<byte[]?> TryGetAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Stores or replaces the secret under <paramref name="name"/>.</summary>
    ValueTask SetAsync(string name, byte[] secret, CancellationToken cancellationToken = default);

    /// <summary>Deletes the secret under <paramref name="name"/>; returns whether one was removed.</summary>
    ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken = default);
}
