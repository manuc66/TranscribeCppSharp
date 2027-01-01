using DictationPoc;
using TranscribeCppSharp;
using TranscribeCppSharp.Interop;
using Task = System.Threading.Tasks.Task;

namespace TrayDictationPoc;

/// <summary>
/// Wires the global shortcut to one live dictation at a time and copies the
/// result to the clipboard.
/// </summary>
internal sealed class DictationController : IDisposable
{
    private readonly string _modelPath;
    private readonly bool _cpuOnly;
    private readonly int _utteranceSeconds;
    private readonly Action<string> _status;
    private readonly Func<Task<string>>? _parentWindowProvider;
    private readonly Action<DictationUiState, float>? _state;
    private readonly IGlobalShortcut _shortcut;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Model? _model;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public DictationController(string modelPath, bool cpuOnly, int utteranceSeconds, Action<string> status, Func<Task<string>>? parentWindowProvider = null, Action<DictationUiState, float>? state = null)
    {
        _modelPath = modelPath;
        _cpuOnly = cpuOnly;
        _utteranceSeconds = utteranceSeconds;
        _status = status;
        _parentWindowProvider = parentWindowProvider;
        _state = state;
        _shortcut = ShortcutFactory.Create();
        _shortcut.Triggered += OnTriggered;
        _shortcut.StatusChanged += status;
    }

    public string ShortcutDescription => _shortcut.Description;

    public async Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string parentWindow = _parentWindowProvider is null ? string.Empty : await _parentWindowProvider().ConfigureAwait(false);
        await _shortcut.StartAsync(parentWindow).ConfigureAwait(false);
    }

    public async Task ConfigureShortcutAsync()
    {
        try
        {
            string parentWindow = _parentWindowProvider is null ? string.Empty : await _parentWindowProvider().ConfigureAwait(false);
            await _shortcut.ConfigureAsync(parentWindow).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
        {
            _status($"Could not configure shortcut: {ex.Message}");
        }
    }

    public void Toggle()
    {
        CancellationTokenSource? cts = _cts;
        if (cts is not null)
        {
            cts.Cancel();
            return;
        }

        _ = RunOnceAsync();
    }

    private void OnTriggered() => Toggle();

    private async Task RunOnceAsync()
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            if (_model is null)
            {
                _state?.Invoke(DictationUiState.Loading, 0f);
                _status("Loading model…");
                Backends.InitDefault();
                _model = Model.Load(_modelPath, p =>
                {
                    if (_cpuOnly)
                    {
                        p.WithBackend(BackendRequest.BackendCpu);
                    }
                });
            }

            using var cts = new CancellationTokenSource();
            _cts = cts;
            _status("Listening… (shortcut or menu stops)");
            _state?.Invoke(DictationUiState.Listening, 0f);

            string text;
            try
            {
                var engine = new DictationEngine(_model);
                text = await engine.DictateAsync(
                    StreamCommitPolicy.StreamCommitStablePrefix,
                    _utteranceSeconds,
                    cts.Token,
                    onLevel: level => _state?.Invoke(DictationUiState.Listening, level)).ConfigureAwait(false);
            }
            finally
            {
                _state?.Invoke(DictationUiState.Processing, 0f);
                _cts = null;
            }

            if (text.Length == 0)
            {
                _status("No text transcribed.");
                _state?.Invoke(DictationUiState.NoText, 0f);
                return;
            }

            try
            {
                ClipboardWriter.Write(text);
                _status($"Copied {text.Length} chars to clipboard.");
                _state?.Invoke(DictationUiState.Copied, 0f);
            }
            catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
            {
                _status($"Clipboard failed: {ex.Message}");
                _state?.Invoke(DictationUiState.Error, 0f);
            }
        }
        catch (Exception ex) when (ex is TranscribeException or InvalidOperationException or DllNotFoundException or PlatformNotSupportedException or OperationCanceledException)
        {
            _status($"Error: {ex.Message}");
            _state?.Invoke(DictationUiState.Error, 0f);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts?.Cancel();
        _shortcut.Triggered -= OnTriggered;
        _shortcut.Dispose();
        _model?.Dispose();
        _gate.Dispose();
    }
}
