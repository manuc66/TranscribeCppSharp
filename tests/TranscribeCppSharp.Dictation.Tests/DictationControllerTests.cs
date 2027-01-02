using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

internal sealed class FakeShortcut : IGlobalShortcut
{
    public string Description { get; set; } = "fake shortcut";

    public bool SupportsRelease { get; set; } = true;

    public event Action? Pressed;
    public event Action? Released;
    public event Action<string>? StatusChanged;

    public int StartCount { get; private set; }
    public int ConfigureCount { get; private set; }
    public int DisposeCount { get; private set; }
    public string? LastParentWindow { get; private set; }

    public void RaisePress() => Pressed?.Invoke();

    public void RaiseRelease() => Released?.Invoke();

    public void RaiseStatus(string status) => StatusChanged?.Invoke(status);

    public Task StartAsync(string parentWindow)
    {
        StartCount++;
        LastParentWindow = parentWindow;
        return Task.CompletedTask;
    }

    public Task ConfigureAsync(string parentWindow)
    {
        ConfigureCount++;
        LastParentWindow = parentWindow;
        return Task.CompletedTask;
    }

    public void Dispose() => DisposeCount++;
}

internal sealed class FakeEngine : IDictationEngine
{
    private readonly object gate = new();
    private TaskCompletionSource<string>? result;

    public bool SupportsVocabulary { get; set; }

    public string? LoadWarning { get; set; }

    public int DisposeCount { get; private set; }
    public int DictateCount { get; private set; }
    public int LastUtteranceSeconds { get; private set; }
    public IReadOnlyList<string> LastVocabulary { get; private set; } = [];
    public string? LastLanguage { get; private set; }
    public CancellationToken LastToken { get; private set; }
    public string CancelText { get; set; } = "cancelled";
    public Exception? NextFailure { get; set; }

    public Task<string> DictateAsync(
        int utteranceSeconds,
        Action<float>? onLevel,
        IReadOnlyList<string> vocabulary,
        string? language,
        CancellationToken cancellationToken)
    {
        DictateCount++;
        LastUtteranceSeconds = utteranceSeconds;
        LastVocabulary = vocabulary;
        LastLanguage = language;
        LastToken = cancellationToken;
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            result = tcs;
        }

        if (NextFailure is { } failure)
        {
            NextFailure = null;
            tcs.TrySetException(failure);
            return tcs.Task;
        }

        cancellationToken.Register(() => tcs.TrySetResult(CancelText));
        return tcs.Task;
    }

    public void Complete(string text)
    {
        lock (gate)
        {
            result?.TrySetResult(text);
        }
    }

    public void Fail(Exception exception)
    {
        lock (gate)
        {
            result?.TrySetException(exception);
        }
    }

    public void Dispose() => DisposeCount++;
}

internal sealed class FakeEngineLoader : IDictationEngineLoader
{
    public List<string> Paths { get; } = [];
    public List<bool> CpuFlags { get; } = [];
    public List<FakeEngine> Engines { get; } = [];
    public List<VadLoadSettings?> VadSettings { get; } = [];
    public Func<string, bool, FakeEngine> Factory { get; set; } = (_, _) => new FakeEngine();
    public ManualResetEventSlim? LoadGate { get; set; }
    public TaskCompletionSource? LoadEntered { get; set; }

    public IDictationEngine Load(string modelPath, bool cpuOnly, VadLoadSettings? vad = null)
    {
        Paths.Add(modelPath);
        CpuFlags.Add(cpuOnly);
        VadSettings.Add(vad);
        LoadEntered?.TrySetResult();
        LoadGate?.Wait(TimeSpan.FromSeconds(5));
        FakeEngine engine = Factory(modelPath, cpuOnly);
        Engines.Add(engine);
        return engine;
    }
}

internal sealed class FakeInjector : ITextInjector
{
    public bool Succeeds { get; set; } = true;
    public string? Error { get; set; }
    public List<string> Received { get; } = [];
    public ManualResetEventSlim? Gate { get; set; }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool TryInject(string text, out string? error)
    {
        Received.Add(text);
        Entered.TrySetResult();
        Gate?.Wait(TimeSpan.FromSeconds(5));
        error = Succeeds ? null : Error ?? "inject failed";
        return Succeeds;
    }
}

internal sealed class FakeFocusProvider : IFocusedAppProvider
{
    public Func<string?> Get { get; set; } = () => null;

    public string? GetFocusedAppId() => Get();
}

internal sealed class StatusRecorder
{
    private readonly object gate = new();
    private readonly List<string> statuses = [];
    private readonly List<(Func<string, bool> Predicate, TaskCompletionSource<string> Completion)> waiters = [];

    public IReadOnlyList<string> All
    {
        get
        {
            lock (gate)
            {
                return [.. statuses];
            }
        }
    }

    public void Add(string status)
    {
        List<TaskCompletionSource<string>> completed = [];
        lock (gate)
        {
            statuses.Add(status);
            for (int i = waiters.Count - 1; i >= 0; i--)
            {
                if (waiters[i].Predicate(status))
                {
                    completed.Add(waiters[i].Completion);
                    waiters.RemoveAt(i);
                }
            }
        }

        foreach (TaskCompletionSource<string> completion in completed)
        {
            completion.TrySetResult(status);
        }
    }

    public Task<string> WaitForNext(Func<string, bool> predicate, int timeoutMs = 5000)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            waiters.Add((predicate, tcs));
        }

        return tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
    }
}

internal sealed class ControllerHarness : IDisposable
{
    public FakeShortcut Shortcut { get; } = new();
    public FakeEngineLoader Loader { get; } = new();
    public FakeInjector Injector { get; } = new();
    public List<string> Clipboard { get; } = [];
    public StatusRecorder Status { get; } = new();
    public FakeFocusProvider Focus { get; } = new();
    public List<(DictationUiState State, float Level)> UiStates { get; } = [];
    public List<string> ParentWindowCalls { get; } = [];
    public DictationController Controller { get; }

    public ControllerHarness(
        ShortcutMode mode = ShortcutMode.Toggle,
        TextPipeline? pipeline = null,
        bool supportsRelease = true,
        bool injectorSucceeds = true,
        IReadOnlyList<string>? warnings = null,
        DictationHistoryStore? historyStore = null,
        IFocusedAppProvider? focusProvider = null,
        Func<Task<string>>? parentWindowProvider = null,
        string modelPath = "model.gguf",
        bool cpuOnly = false,
        int utteranceSeconds = 15,
        string? language = null)
    {
        Shortcut.SupportsRelease = supportsRelease;
        Injector.Succeeds = injectorSucceeds;
        var options = new DictationOptions(modelPath, cpuOnly, utteranceSeconds, mode, AutoPaste: true, History: false);
        var output = new DictationOutput(Injector, Clipboard.Add, "fake clipboard");
        var dependencies = new DictationControllerDependencies(
            Shortcut,
            Loader,
            output,
            pipeline ?? new TextPipeline(TextPipelineConfig.Default),
            focusProvider ?? Focus,
            historyStore,
            warnings ?? []);
        Controller = new DictationController(
            options,
            Status.Add,
            dependencies,
            parentWindowProvider,
            (state, level) => UiStates.Add((state, level)),
            language);
    }

    public void Dispose()
    {
        Controller.Dispose();
    }
}

/// <summary>Example tests for the dictation controller orchestration.</summary>
public class DictationControllerTests
{
    private static async Task WaitIdleAsync(ControllerHarness harness)
    {
        Task? run = harness.Controller.CurrentRunTask;
        if (run is not null)
        {
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task ToggleModePressLoadsModelDictatesAndPastes()
    {
        using var harness = new ControllerHarness();
        Task<string> pasted = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
        FakeEngine engine = new() { SupportsVocabulary = true };
        harness.Loader.Factory = (_, _) => engine;

        harness.Shortcut.RaisePress();

        Assert.Equal(1, engine.DictateCount);
        Assert.Equal(["model.gguf"], harness.Loader.Paths);
        Assert.Equal(15, engine.LastUtteranceSeconds);
        engine.Complete("hello world");

        Assert.Equal("Pasted 11 chars.", await pasted);
        Assert.Equal(["hello world"], harness.Injector.Received);
        Assert.Empty(harness.Clipboard);
        Assert.Equal(DictationUiState.Pasted, harness.UiStates[^1].State);
        Assert.Contains(harness.Status.All, s => s.StartsWith("Listening", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ToggleSecondPressCancelsAndDeliversTheFinalText()
    {
        using var harness = new ControllerHarness();
        FakeEngine engine = new() { CancelText = "stopped text" };
        harness.Loader.Factory = (_, _) => engine;
        Task<string> pasted = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));

        harness.Shortcut.RaisePress();
        harness.Shortcut.RaisePress();

        Assert.True(engine.LastToken.IsCancellationRequested);
        Assert.Equal("Pasted 12 chars.", await pasted);
        Assert.Equal(["stopped text"], harness.Injector.Received);
    }

    [Fact]
    public async Task HoldModeRepeatedPressIsIgnoredAndReleaseStops()
    {
        using var harness = new ControllerHarness(mode: ShortcutMode.Hold);
        FakeEngine engine = new() { CancelText = "held" };
        harness.Loader.Factory = (_, _) => engine;
        Task<string> pasted = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));

        harness.Shortcut.RaisePress();
        harness.Shortcut.RaisePress();
        Assert.Equal(1, engine.DictateCount);
        Assert.False(engine.LastToken.IsCancellationRequested);

        harness.Shortcut.RaiseRelease();

        Assert.True(engine.LastToken.IsCancellationRequested);
        Assert.Equal("Pasted 4 chars.", await pasted);
        Assert.Equal(["held"], harness.Injector.Received);
    }

    [Fact]
    public async Task HoldFallsBackToToggleWhenTheBackendHasNoRelease()
    {
        using var harness = new ControllerHarness(mode: ShortcutMode.Hold, supportsRelease: false);
        FakeEngine engine = new() { CancelText = "fallback" };
        harness.Loader.Factory = (_, _) => engine;

        Assert.Contains(harness.Status.All, s => s.Contains("Hold mode is unavailable", StringComparison.Ordinal));
        Assert.Contains("toggle", harness.Controller.ShortcutDescription, StringComparison.Ordinal);

        Task<string> pasted = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
        harness.Shortcut.RaisePress();
        harness.Shortcut.RaiseRelease();
        Assert.False(engine.LastToken.IsCancellationRequested);
        harness.Shortcut.RaisePress();

        Assert.True(engine.LastToken.IsCancellationRequested);
        Assert.Equal("Pasted 8 chars.", await pasted);
        Assert.Equal(1, engine.DictateCount);
    }

    [Fact]
    public async Task PressDuringFinalisationReportsBusyAndNextActivationStartsCleanly()
    {
        using var harness = new ControllerHarness(mode: ShortcutMode.Hold);
        FakeEngine engine = new() { CancelText = "first" };
        harness.Loader.Factory = (_, _) => engine;
        harness.Injector.Gate = new ManualResetEventSlim(false);

        harness.Shortcut.RaisePress();
        harness.Shortcut.RaiseRelease();
        await harness.Injector.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<string> busy = harness.Status.WaitForNext(s => s.Contains("Busy", StringComparison.Ordinal));
        harness.Shortcut.RaisePress();
        Assert.Contains("Busy", await busy);

        Task<string> pasted = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
        harness.Injector.Gate.Set();
        await pasted;
        await WaitIdleAsync(harness);

        Task<string> second = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
        harness.Shortcut.RaisePress();
        Assert.Equal(2, engine.DictateCount);
        engine.Complete("second");
        Assert.Equal("Pasted 6 chars.", await second);
    }

    [Fact]
    public async Task EngineFailureReportsErrorAndResetsTheTrigger()
    {
        using var harness = new ControllerHarness();
        FakeEngine engine = new();
        harness.Loader.Factory = (_, _) => engine;

        Task<string> error = harness.Status.WaitForNext(s => s.StartsWith("Error", StringComparison.Ordinal));
        harness.Shortcut.RaisePress();
        engine.Fail(new InvalidOperationException("boom"));
        Assert.Contains("boom", await error);
        Assert.Equal(DictationUiState.Error, harness.UiStates[^1].State);
        await WaitIdleAsync(harness);

        Task<string> pasted = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
        harness.Shortcut.RaisePress();
        Assert.Equal(2, engine.DictateCount);
        engine.Complete("ok");
        Assert.Equal("Pasted 2 chars.", await pasted);
    }

    [Fact]
    public async Task ClipboardFallbackIsUsedWhenInjectionFails()
    {
        using var harness = new ControllerHarness(injectorSucceeds: false);
        harness.Injector.Error = "no wtype";
        FakeEngine engine = new();
        harness.Loader.Factory = (_, _) => engine;
        Task<string> delivered = harness.Status.WaitForNext(s => s.Contains("clipboard", StringComparison.OrdinalIgnoreCase));

        harness.Shortcut.RaisePress();
        engine.Complete("hello");

        Assert.Contains("no wtype", await delivered);
        Assert.Equal(["hello"], harness.Clipboard);
        Assert.Equal(DictationUiState.Copied, harness.UiStates[^1].State);
    }

    [Fact]
    public async Task PipelineErrorDeliversRawTextAndReportsItInStatus()
    {
        var rule = new ReplacementRule("(a+)+$", "x", Regex: true, MatchCase: true);
        var pipeline = new TextPipeline(
            new TextPipelineConfig(1, new CleanupOptions(), [rule], []),
            TimeSpan.FromMilliseconds(1));
        using var harness = new ControllerHarness(pipeline: pipeline);
        FakeEngine engine = new();
        harness.Loader.Factory = (_, _) => engine;
        string input = new string('a', 40) + "!";
        Task<string> delivered = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));

        harness.Shortcut.RaisePress();
        engine.Complete(input);

        string status = await delivered;
        Assert.Contains("output pipeline error", status, StringComparison.Ordinal);
        Assert.Equal([input], harness.Injector.Received);
    }

    [Fact]
    public async Task AppRulesUseTheFocusedAppProvider()
    {
        var app = new AppRuleSet("code", [new ReplacementRule("foo", "bar")]);
        var pipeline = new TextPipeline(new TextPipelineConfig(1, new CleanupOptions(), [], [app]));
        using var harness = new ControllerHarness(pipeline: pipeline);
        harness.Focus.Get = () => "code";
        FakeEngine engine = new();
        harness.Loader.Factory = (_, _) => engine;
        Task<string> delivered = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));

        harness.Shortcut.RaisePress();
        engine.Complete("foo");

        await delivered;
        Assert.Equal(["bar"], harness.Injector.Received);
    }

    [Fact]
    public async Task VocabularyIsPassedOnlyWhenTheModelSupportsIt()
    {
        TextPipelineConfig config = new(1, new CleanupOptions(), [], [])
        {
            Vocabulary = ["OpenAI", "Manu"],
        };
        var pipeline = new TextPipeline(config);

        using (var unsupported = new ControllerHarness(pipeline: pipeline))
        {
            FakeEngine engine = new() { SupportsVocabulary = false };
            unsupported.Loader.Factory = (_, _) => engine;
            Task<string> delivered = unsupported.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
            unsupported.Shortcut.RaisePress();
            engine.Complete("x");
            await delivered;

            Assert.Empty(engine.LastVocabulary);
            Assert.Contains(unsupported.Status.All, s => s.Contains("ignores", StringComparison.OrdinalIgnoreCase));
        }

        using (var supported = new ControllerHarness(pipeline: pipeline))
        {
            FakeEngine engine = new() { SupportsVocabulary = true };
            supported.Loader.Factory = (_, _) => engine;
            Task<string> delivered = supported.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
            supported.Shortcut.RaisePress();
            engine.Complete("x");
            await delivered;

            Assert.Equal(["OpenAI", "Manu"], engine.LastVocabulary);
            Assert.DoesNotContain(supported.Status.All, s => s.Contains("ignores", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task VadConfigIsMergedIntoTheLoaderSettings()
    {
        var vad = new VadConfig(
            Enabled: true,
            Model: "vad-from-config.gguf",
            Threshold: 0.4f,
            MinSpeechMs: 100,
            MinSilenceMs: 300,
            HangoverMs: 40,
            AutoStop: true);
        var pipeline = new TextPipeline(
            new TextPipelineConfig(1, new CleanupOptions(), [], []) { Vad = vad });
        using var harness = new ControllerHarness(pipeline: pipeline);
        FakeEngine engine = new();
        harness.Loader.Factory = (_, _) => engine;

        harness.Shortcut.RaisePress();

        VadLoadSettings? settings = Assert.Single(harness.Loader.VadSettings);
        Assert.NotNull(settings);
        Assert.True(settings!.Enabled);
        Assert.Equal("vad-from-config.gguf", settings.ModelSpec);
        Assert.NotNull(settings.EndpointOptions);
        Assert.True(settings.EndpointOptions!.AutoStop);
        Assert.Equal(0.4f, settings.EndpointOptions.Threshold, 3);

        Task<string> done = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
        engine.Complete("ok");
        await done;
    }

    [Fact]
    public async Task NonEmptyDictationIsSavedToHistoryAfterDelivery()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tcs-controller-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DictationHistoryStore(dir);
            using var harness = new ControllerHarness(historyStore: store);
            harness.Focus.Get = () => "code";
            FakeEngine engine = new() { CancelText = "saved" };
            harness.Loader.Factory = (_, _) => engine;
            Task<string> delivered = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));

            harness.Shortcut.RaisePress();
            engine.Complete("raw text");

            await delivered;
            DictationHistoryEntry saved = Assert.Single(store.List());
            Assert.Equal("raw text", saved.RawText);
            Assert.Equal("raw text", saved.DeliveredText);
            Assert.Equal("model.gguf", saved.Model);
            Assert.Equal("code", saved.AppId);
            Assert.Equal("pasted", saved.Delivery);
            Assert.NotNull(saved.DurationMs);
            Assert.Null(saved.Error);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task EmptyTextIsNotSavedToHistoryAndDoesNotPaste()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tcs-controller-history-empty-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DictationHistoryStore(dir);
            using var harness = new ControllerHarness(historyStore: store);
            FakeEngine engine = new();
            harness.Loader.Factory = (_, _) => engine;
            Task<string> delivered = harness.Status.WaitForNext(s => s.StartsWith("No text", StringComparison.Ordinal));

            harness.Shortcut.RaisePress();
            engine.Complete("   ");

            await delivered;
            Assert.Empty(store.List());
            Assert.Empty(harness.Injector.Received);
            Assert.Equal(DictationUiState.NoText, harness.UiStates[^1].State);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task TryUpdateModelWhileActiveIsRejectedAndWhileIdleReloadsWithLanguage()
    {
        using var harness = new ControllerHarness();
        FakeEngine first = new();
        FakeEngine second = new();
        int load = 0;
        harness.Loader.Factory = (_, _) => load++ == 0 ? first : second;

        harness.Shortcut.RaisePress();
        Assert.False(harness.Controller.TryUpdateModel("other.gguf", "fr"));

        Task<string> delivered = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
        first.Complete("one");
        await delivered;
        await WaitIdleAsync(harness);

        Assert.True(harness.Controller.TryUpdateModel("other.gguf", "fr"));
        Assert.Equal("other.gguf", harness.Controller.ModelPath);
        Assert.Equal("fr", harness.Controller.Language);
        Assert.Equal(1, first.DisposeCount);

        Task<string> secondDelivered = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
        harness.Shortcut.RaisePress();
        Assert.Equal(["model.gguf", "other.gguf"], harness.Loader.Paths);
        Assert.Equal("fr", second.LastLanguage);
        second.Complete("two");
        await secondDelivered;
    }

    [Fact]
    public async Task DisposeCancelsUnsubscribesAndDefersEngineCleanupUntilRunEnds()
    {
        var harness = new ControllerHarness();
        FakeEngine engine = new() { CancelText = "late" };
        harness.Loader.Factory = (_, _) => engine;

        harness.Shortcut.RaisePress();
        Assert.Equal(1, engine.DictateCount);

        harness.Controller.Dispose();

        Assert.True(engine.LastToken.IsCancellationRequested);
        Assert.Equal(1, harness.Shortcut.DisposeCount);
        Assert.Equal(0, engine.DisposeCount);

        Task? run = harness.Controller.CurrentRunTask;
        Assert.NotNull(run);
        await run!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, engine.DisposeCount);

        harness.Shortcut.RaisePress();
        harness.Shortcut.RaiseRelease();
        harness.Controller.Toggle();
        Assert.Equal(1, engine.DictateCount);
    }

    [Fact]
    public async Task CancellationDuringModelLoadSkipsTheMicrophoneSession()
    {
        using var harness = new ControllerHarness(mode: ShortcutMode.Hold);
        var loadGate = new ManualResetEventSlim(false);
        var loadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Loader.LoadGate = loadGate;
        harness.Loader.LoadEntered = loadEntered;
        FakeEngine engine = new();
        harness.Loader.Factory = (_, _) => engine;

        Task press = Task.Run(() => harness.Shortcut.RaisePress());
        await loadEntered.Task.WaitAsync(TimeSpan.FromSeconds(15));

        harness.Shortcut.RaiseRelease();
        loadGate.Set();
        await press.WaitAsync(TimeSpan.FromSeconds(15));

        Task? run = harness.Controller.CurrentRunTask;
        Assert.NotNull(run);
        await run!.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(0, engine.DictateCount);
        Assert.Contains(
            harness.Status.All,
            s => s.Contains("Cancelled before listening", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnexpectedEngineExceptionReportsErrorAndAllowsAnotherRun()
    {
        using var harness = new ControllerHarness();
        FakeEngine engine = new();
        harness.Loader.Factory = (_, _) => engine;

        Task<string> error = harness.Status.WaitForNext(s => s.StartsWith("Error", StringComparison.Ordinal));
        harness.Shortcut.RaisePress();
        engine.Fail(new NotSupportedException("weird failure"));
        Assert.Contains("weird failure", await error);
        await WaitIdleAsync(harness);

        Task<string> pasted = harness.Status.WaitForNext(s => s.StartsWith("Pasted", StringComparison.Ordinal));
        harness.Shortcut.RaisePress();
        Assert.Equal(2, engine.DictateCount);
        engine.Complete("ok");
        Assert.Equal("Pasted 2 chars.", await pasted);
    }

    [Fact]
    public async Task ShortcutLifecycleAndStatusAreForwarded()
    {
        using var harness = new ControllerHarness(
            parentWindowProvider: () => Task.FromResult("parent-1"));

        await harness.Controller.StartAsync();
        await harness.Controller.ConfigureShortcutAsync();
        harness.Shortcut.RaiseStatus("shortcut status");

        Assert.Equal(1, harness.Shortcut.StartCount);
        Assert.Equal(1, harness.Shortcut.ConfigureCount);
        Assert.Equal("parent-1", harness.Shortcut.LastParentWindow);
        Assert.Contains("shortcut status", harness.Status.All);
    }
}
