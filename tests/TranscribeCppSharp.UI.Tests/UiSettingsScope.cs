using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.Voiceprint;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// Points the UI's persisted state — settings and transcript history — at
/// temporary files and an in-memory vault for the duration of a test.
/// </summary>
/// <remarks>
/// A run records its model in the settings file and saves its result to history.
/// Without this the test would write to the developer's real files, and on a
/// machine or CI runner without a Secret Service keyring the history save would
/// replace the status the test is asserting on. The path is unique per scope, so
/// two scopes can never share a file even if they overlap.
/// </remarks>
internal sealed class UiSettingsScope : IDisposable
{
    private readonly string? _previous = UiSettings.FilePathOverride;
    private readonly string? _previousHistoryDirectory = TranscriptionHistory.DirectoryOverride;
    private readonly IVaultSecretStore? _previousVault = TranscriptionHistory.VaultOverride;
    private readonly string _historyDirectory = Path.Combine(
        Path.GetTempPath(),
        "tcsharp-ui-history-" + Guid.NewGuid().ToString("N"));
    private readonly bool _ownsHistory;

    public UiSettingsScope()
    {
        UiSettings.FilePathOverride = Path.Combine(
            Path.GetTempPath(),
            "tcsharp-ui-settings-" + Guid.NewGuid().ToString("N"),
            "ui-settings.json");

        // A test that already opened a HistoryDirectoryScope owns the history
        // location and vault; do not shadow them. Otherwise isolate this test
        // from the developer's real history and OS keyring.
        if (_previousHistoryDirectory is null && _previousVault is null)
        {
            TranscriptionHistory.DirectoryOverride = _historyDirectory;
            TranscriptionHistory.VaultOverride = new TestVaultSecretStore();
            _ownsHistory = true;
        }
    }

    public void Dispose()
    {
        UiSettings.FilePathOverride = _previous;
        if (!_ownsHistory)
        {
            return;
        }

        TranscriptionHistory.DirectoryOverride = _previousHistoryDirectory;
        TranscriptionHistory.VaultOverride = _previousVault;
        try
        {
            if (Directory.Exists(_historyDirectory))
            {
                Directory.Delete(_historyDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A test that leaves a file open should not fail on cleanup.
        }
    }
}
