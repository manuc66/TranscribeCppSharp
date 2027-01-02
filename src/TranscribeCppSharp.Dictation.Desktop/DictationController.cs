using System.Diagnostics;
using TranscribeCppSharp;
using TranscribeCppSharp.Dictation;
using Task = System.Threading.Tasks.Task;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Wires the global shortcut to one live dictation at a time and delivers the
/// result through <see cref="DictationOutput"/> (auto-paste, or clipboard when
/// auto-paste is disabled, unavailable or failed).
/// </summary>
internal sealed class DictationController : IDisposable
{
    private string _modelPath;
    private string? _language;
    private readonly bool _cpuOnly;
    private readonly int _utteranceSeconds;
    private readonly bool _vadEnabled;
    private readonly string? _vadModel;
    private readonly Action<string> _status;
    private readonly Func<Task<string>>? _parentWindowProvider;
    private readonly Action<DictationUiState, float>? _uiState;
    private readonly IGlobalShortcut _shortcut;
    private readonly IDictationEngineLoader _engineLoader;
    private readonly DictationOutput _output;
    private readonly TextPipeline _pipeline;
    private readonly IFocusedAppProvider? _focusProvider;
    private readonly DictationHistoryStore? _historyStore;
    private readonly TriggerStateMachine _trigger;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IDictationEngine? _engine;
    private CancellationTokenSource? _cts;
    private IReadOnlyList<string> _vocabularyTerms = [];
    private bool _disposed;

    /// <summary>The run started by the last activation, for deterministic tests.</summary>
    internal Task? CurrentRunTask { get; private set; }

    public DictationController(
        DictationOptions options,
        Action<string> status,
        Func<Task<string>>? parentWindowProvider = null,
        Action<DictationUiState, float>? uiState = null,
        string? language = null)
        : this(
            options,
            status,
            DictationControllerDependencies.CreateDefault(options),
            parentWindowProvider,
            uiState,
            language)
    {
    }

    internal DictationController(
        DictationOptions options,
        Action<string> status,
        DictationControllerDependencies dependencies,
        Func<Task<string>>? parentWindowProvider = null,
        Action<DictationUiState, float>? uiState = null,
        string? language = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(dependencies);
        ArgumentNullException.ThrowIfNull(dependencies.Shortcut);
        ArgumentNullException.ThrowIfNull(dependencies.EngineLoader);
        ArgumentNullException.ThrowIfNull(dependencies.Output);
        ArgumentNullException.ThrowIfNull(dependencies.Pipeline);

        _modelPath = options.ModelPath;
        _language = language;
        _cpuOnly = options.CpuOnly;
        _utteranceSeconds = options.UtteranceSeconds;
        _vadEnabled = options.VadEnabled;
        _vadModel = options.VadModel;
        _status = status;
        _parentWindowProvider = parentWindowProvider;
        _uiState = uiState;
        _shortcut = dependencies.Shortcut;
        _engineLoader = dependencies.EngineLoader;
        _output = dependencies.Output;
        _pipeline = dependencies.Pipeline;
        _focusProvider = dependencies.FocusProvider;
        _historyStore = dependencies.HistoryStore;
        StartupWarnings = dependencies.StartupWarnings;
        _shortcut.Pressed += OnPressed;
        _shortcut.Released += OnReleased;
        _shortcut.StatusChanged += status;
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

    public string ModelPath => _modelPath;

    public string? Language => _language;

    /// <summary>
    /// Changes the model and language for the next dictation. Returns false while
    /// a dictation is in progress instead of disposing a model in use.
    /// </summary>
    public bool TryUpdateModel(string modelPath, string? language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        if (_disposed || !_gate.Wait(0))
        {
            return false;
        }

        try
        {
            lock (_stateLock)
            {
                if (_cts is not null)
                {
                    return false;
                }

                _modelPath = modelPath;
                _language = language;
                _engine?.Dispose();
                _engine = null;
            }

            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Config and focused-app limitations reported once at startup.</summary>
    public IReadOnlyList<string> StartupWarnings { get; }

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
            CurrentRunTask = RunOnceAsync(startCts);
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
            if (_engine is null)
            {
                _status("Loading model…");
                _uiState?.Invoke(DictationUiState.Loading, 0f);
                VadConfig vadConfig = _pipeline.Config.Vad;
                bool vadEnabled = _vadEnabled || vadConfig.Enabled;
                string vadModelSpec = _vadModel
                    ?? vadConfig.Model
                    ?? DictationOptions.DefaultVadModel;
                _engine = _engineLoader.Load(
                    _modelPath,
                    _cpuOnly,
                    new VadLoadSettings(vadEnabled, vadModelSpec, vadConfig.ToEndpointOptions()));
                if (_engine.LoadWarning is { } vadWarning)
                {
                    _status(vadWarning);
                }

                VocabularyPlan vocabularyPlan = VocabularyPolicy.Decide(
                    _pipeline.Config.Vocabulary,
                    _engine.SupportsVocabulary);
                _vocabularyTerms = vocabularyPlan.Terms;
                if (vocabularyPlan.Warning is not null)
                {
                    _status(vocabularyPlan.Warning);
                }
            }

            // The user released the shortcut (or Dispose ran) while the model was
            // still loading: do not start the microphone/ASR session for nothing.
            if (cts.IsCancellationRequested)
            {
                _status("Cancelled before listening.");
                return;
            }

            _status(_trigger.Mode == ShortcutMode.Hold
                ? "Listening… (release the shortcut or use the menu to stop)"
                : "Listening… (shortcut or menu stops)");
            _uiState?.Invoke(DictationUiState.Listening, 0f);

            string text;
            var stopwatch = Stopwatch.StartNew();
            long durationMs;
            try
            {
                IDictationEngine engine = _engine;
                text = await engine.DictateAsync(
                    _utteranceSeconds,
                    level => _uiState?.Invoke(DictationUiState.Listening, level),
                    _vocabularyTerms,
                    _language,
                    cts.Token).ConfigureAwait(false);
            }
            finally
            {
                stopwatch.Stop();
                _uiState?.Invoke(DictationUiState.Processing, 0f);
            }

            durationMs = stopwatch.ElapsedMilliseconds;
            string? appId = _focusProvider?.GetFocusedAppId();
            TextPipelineResult processed = _pipeline.Run(text, new TextPipelineContext(appId));
            OutputResult result = _output.Deliver(processed.Text);
            string status = processed.Success
                ? result.Status
                : $"{result.Status} (output pipeline error: {processed.Error})";
            if (_historyStore is not null && result.Kind != OutputKind.Empty)
            {
                string? entryError = result.Error;
                if (!processed.Success)
                {
                    entryError = entryError is null ? processed.Error : $"{processed.Error}; {entryError}";
                }

                try
                {
                    _historyStore.Save(new DictationHistoryEntry
                    {
                        SavedAt = DateTimeOffset.Now,
                        RawText = text,
                        DeliveredText = processed.Text,
                        Model = _modelPath,
                        AppId = appId,
                        DurationMs = durationMs,
                        Delivery = DeliveryName(result.Kind),
                        Error = entryError,
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    status = $"{status} (history save failed: {ex.Message})";
                }
            }

            _status(status);
            _uiState?.Invoke(result.Kind switch
            {
                OutputKind.Pasted => DictationUiState.Pasted,
                OutputKind.ClipboardOnly => DictationUiState.Copied,
                OutputKind.Empty => DictationUiState.NoText,
                _ => DictationUiState.Error,
            }, 0f);
        }
        catch (OperationCanceledException)
        {
            // User-initiated cancellation (or Dispose): not an error worth an
            // "Error:" status; the run simply ends without a delivery.
            _status("Cancelled.");
        }
        catch (Exception ex) when (ex is TranscribeException or InvalidOperationException or DllNotFoundException or PlatformNotSupportedException)
        {
            _status($"Error: {ex.Message}");
            _uiState?.Invoke(DictationUiState.Error, 0f);
        }
        catch (Exception ex)
        {
            // Last-resort guard: a fire-and-forget run must never die silently
            // and leave the trigger stuck in the active state.
            _status($"Error: {ex.GetType().Name}: {ex.Message}");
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

            try
            {
                _gate.Release();
            }
            catch (ObjectDisposedException)
            {
                // Dispose ran while this run was finishing; the semaphore is
                // gone, there is nothing left to release.
            }

            if (_disposed)
            {
                // The run was active when Dispose was called, so Dispose deferred
                // native/handle cleanup to here, after the engine is no longer used.
                try
                {
                    _engine?.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed.
                }

                _engine = null;
                try
                {
                    _gate.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed.
                }
            }
        }
    }

    private static string DeliveryName(OutputKind kind) => kind switch
    {
        OutputKind.Pasted => "pasted",
        OutputKind.ClipboardOnly => "clipboard",
        OutputKind.Failed => "failed",
        _ => "empty",
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancellationTokenSource? cts;
        bool runActive;
        _uiState?.Invoke(DictationUiState.Idle, 0f);
        lock (_stateLock)
        {
            // Keep _cts referenced by the in-flight run: its finally clears and
            // disposes it. Nulling it here would make the run skip its cleanup.
            cts = _cts;
            runActive = cts is not null;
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

        if (!runActive)
        {
            // No run can touch the engine or the gate: release them now. When a
            // run is active, RunOnceAsync's finally performs this cleanup after
            // the engine is no longer used.
            _engine?.Dispose();
            _engine = null;
            _gate.Dispose();
        }
    }
}
