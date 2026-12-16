using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.Voiceprint;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// Points <see cref="TranscriptionHistory"/> at a temporary directory for the
/// duration of a test, and deletes it afterwards.
/// </summary>
internal sealed class HistoryDirectoryScope : IDisposable
{
    private readonly string? _previous = TranscriptionHistory.DirectoryOverride;
    private readonly IVaultSecretStore? _previousVault = TranscriptionHistory.VaultOverride;

    public HistoryDirectoryScope()
    {
        DirectoryPath = Path.Combine(
            Path.GetTempPath(), "tcsharp-history-" + Guid.NewGuid().ToString("N"));
        TranscriptionHistory.DirectoryOverride = DirectoryPath;
        TranscriptionHistory.VaultOverride = Vault;
    }

    public string DirectoryPath { get; }

    internal TestVaultSecretStore Vault { get; } = new();

    public void Dispose()
    {
        TranscriptionHistory.DirectoryOverride = _previous;
        TranscriptionHistory.VaultOverride = _previousVault;
        try
        {
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch (IOException)
        {
            // A test that leaves a file open should not fail on cleanup.
        }
    }
}
