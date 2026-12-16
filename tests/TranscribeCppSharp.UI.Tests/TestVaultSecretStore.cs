using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TranscribeCppSharp.Voiceprint;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>In-memory vault for UI tests; never touches the real OS keychain.</summary>
internal sealed class TestVaultSecretStore : IVaultSecretStore
{
    private readonly Dictionary<string, byte[]> _secrets = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public ValueTask<byte[]?> TryGetAsync(string name, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return new ValueTask<byte[]?>(_secrets.TryGetValue(name, out byte[]? value) ? (byte[])value.Clone() : null);
        }
    }

    public ValueTask SetAsync(string name, byte[] secret, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _secrets[name] = (byte[])secret.Clone();
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return new ValueTask<bool>(_secrets.Remove(name));
        }
    }
}
