using DictationPoc;
using TranscribeCppSharp;
using TranscribeCppSharp.Interop;
using Task = System.Threading.Tasks.Task;

namespace TrayDictationPoc;

/// <summary>
/// Wires the global shortcut to one live dictation at a time and delivers the
/// result through <see cref="DictationOutput"/> (auto-paste, or clipboard when
/// auto-paste is disabled, unavailable or failed).
/// </summary>
internal sealed class DictationController : IDisposable
{
    private readonly string _modelPath;
    private readonly bool _cpuOnly;
    private readonly int _utteranceSeconds;
    private readonly Action<string> _status;
    private readonly Func<Task<string>>? _parentWindowProvider;
    private readonly Action<DictationUiState, float>? _uiState;
    private readonly IGlobalShortcut _shortcut;
    private readonly DictationOutput _output;
    private readonly TextPipeline _pipeline;
    private readonly TriggerStateMachine _trigger;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Model? _model;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public DictationController(
        DictationOptions options,
        Action<string> status,
        Func<Task<string>>? parentWindowProvider = null,
        Action<DictationUiState, float>? uiState = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _modelPath = options.ModelPath;
        _cpuOnly = options.CpuOnly;
        _utteranceSeconds = options.UtteranceSeconds;
        _status = status;
        _parentWindowProvider = parentWindowProvider;
        _uiState = uiState;
        _shortcut = ShortcutFactory.Create(options.Mode);
        _shortcut.Pressed += OnPressed;
        _shortcut.Released += OnReleased;
        _shortcut.StatusChanged += status;
        _output = DictationOutput.Create(options.AutoPaste);
        _pipeline = TextPipeline.FromFile(options.ConfigPath, out string? configWarning);
        ConfigWarning = configWarning;
        ShortcutMode effective = ShortcutSelection.EffectiveMode(options.Mode, _shortcut.SupportsRelease);
        _trigger = new TriggerStateMachine(effective);
        string? fallback = ShortcutSelection.FallbackMessage(options.Mode, _shortcut.SupportsRelease);
        if (fallback is not null)
        {
            _status(fallback);
        }
    }

    public string ShortcutDescription
        => $"{_shortcut.Description} — {(_trigger.Mode == ShortcutMode.Hold ? "hold to talk" : "toggle")}";

    /// <summary>Config load/validation problem reported once at startup, or null.</summary>
    public string? ConfigWarning { get; }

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

    public void Toggle() => Dispatch(TriggerEvent.Toggle);

    private void OnPressed() => Dispatch(TriggerEvent.Press);

    private void OnReleased() => Dispatch(TriggerEvent.Release);

    private void Dispatch(TriggerEvent trigger)
    {
        CancellationTokenSource? startCts = null;
        CancellationTokenSource? stopCts = null;
        bool busy = false;

        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            TriggerAction action = _trigger.Handle(trigger);
            if (action == TriggerAction.Start)
            {
                if (_cts is not null)
                {
                    // The previous run is still finishing its finalisation.
                    // Reset to idle so the next activation starts cleanly.
                    _trigger.Reset();
                    busy = true;
                }
                else
                {
                    _cts = new CancellationTokenSource();
                    startCts = _cts;
                }
            }
            else if (action == TriggerAction.Stop)
            {
                stopCts = _cts;
            }
        }

        if (busy)
        {
            _status("Busy — previous dictation is still finishing.");
            return;
        }

        if (startCts is not null)
        {
            _ = RunOnceAsync(startCts);
        }

        if (stopCts is not null)
        {
            try
            {
                stopCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The run finished between Dispatch and Cancel.
            }
        }
    }

    private async Task RunOnceAsync(CancellationTokenSource cts)
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
        {
            bool clear;
            lock (_stateLock)
            {
                clear = ReferenceEquals(_cts, cts);
                if (clear)
                {
                    _cts = null;
                    _trigger.Reset();
                }
            }

            if (clear)
            {
                cts.Dispose();
            }

            _status("Busy — could not start dictation.");
            return;
        }

        try
        {
            if (_model is null)
            {
                _status("Loading model…");
                _uiState?.Invoke(DictationUiState.Loading, 0f);
                Backends.InitDefault();
                _model = Model.Load(_modelPath, p =>
                {
                    if (_cpuOnly)
                    {
                        p.WithBackend(BackendRequest.BackendCpu);
                    }
                });
            }

            _status(_trigger.Mode == ShortcutMode.Hold
                ? "Listening… (release the shortcut or use the menu to stop)"
                : "Listening… (shortcut or menu stops)");
            _uiState?.Invoke(DictationUiState.Listening, 0f);

            string text;
            try
            {
                var engine = new DictationEngine(_model);
                text = await engine.DictateAsync(
                    StreamCommitPolicy.StreamCommitStablePrefix,
                    _utteranceSeconds,
                    cts.Token,
                    onLevel: level => _uiState?.Invoke(DictationUiState.Listening, level)).ConfigureAwait(false);
            }
            finally
            {
                _uiState?.Invoke(DictationUiState.Processing, 0f);
            }

            TextPipelineResult processed = _pipeline.Run(text, new TextPipelineContext(null));
            OutputResult result = _output.Deliver(processed.Text);
            string status = processed.Success
                ? result.Status
                : $"{result.Status} (output pipeline error: {processed.Error})";
            _status(status);
            _uiState?.Invoke(result.Kind switch
            {
                OutputKind.Pasted => DictationUiState.Pasted,
                OutputKind.ClipboardOnly => DictationUiState.Copied,
                OutputKind.Empty => DictationUiState.NoText,
                _ => DictationUiState.Error,
            }, 0f);
        }
        catch (Exception ex) when (ex is TranscribeException or InvalidOperationException or DllNotFoundException or PlatformNotSupportedException or OperationCanceledException)
        {
            _status($"Error: {ex.Message}");
            _uiState?.Invoke(DictationUiState.Error, 0f);
        }
        finally
        {
            bool clear = false;
            lock (_stateLock)
            {
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                    _trigger.Reset();
                    clear = true;
                }
            }

            if (clear)
            {
                cts.Dispose();
            }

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
        CancellationTokenSource? cts;
        _uiState?.Invoke(DictationUiState.Idle, 0f);
        lock (_stateLock)
        {
            cts = _cts;
            _cts = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished.
            }
        }

        _shortcut.Pressed -= OnPressed;
        _shortcut.Released -= OnReleased;
        _shortcut.Dispose();
        _model?.Dispose();
        _gate.Dispose();
    }
}
