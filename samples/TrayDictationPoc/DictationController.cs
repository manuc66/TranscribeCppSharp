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
    private readonly Action<bool, float>? _meter;
    private readonly IGlobalShortcut _shortcut;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Model? _model;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public DictationController(string modelPath, bool cpuOnly, int utteranceSeconds, Action<string> status, Func<Task<string>>? parentWindowProvider = null, Action<bool, float>? meter = null)
    {
        _modelPath = modelPath;
        _cpuOnly = cpuOnly;
        _utteranceSeconds = utteranceSeconds;
        _status = status;
        _parentWindowProvider = parentWindowProvider;
        _meter = meter;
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
            _meter?.Invoke(true, 0f);

            string text;
            try
            {
                var engine = new DictationEngine(_model);
                text = await engine.DictateAsync(
                    StreamCommitPolicy.StreamCommitStablePrefix,
                    _utteranceSeconds,
                    cts.Token,
                    onLevel: level => _meter?.Invoke(true, level)).ConfigureAwait(false);
            }
            finally
            {
                _meter?.Invoke(false, 0f);
                _cts = null;
            }

            if (text.Length == 0)
            {
                _status("No text transcribed.");
                return;
            }

            try
            {
                ClipboardWriter.Write(text);
                _status($"Copied {text.Length} chars to clipboard.");
            }
            catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
            {
                _status($"Clipboard failed: {ex.Message}");
            }
        }
        catch (Exception ex) when (ex is TranscribeException or InvalidOperationException or DllNotFoundException or PlatformNotSupportedException or OperationCanceledException)
        {
            _status($"Error: {ex.Message}");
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
