using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using TranscribeCppSharp.UI.Views;
using Xunit;

// Interop has its own Task and StreamUpdate; the ones this file means are these.
using Task = System.Threading.Tasks.Task;
using StreamUpdate = TranscribeCppSharp.UI.Models.StreamUpdate;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// The Streaming tab reads as one transcript, keeps its options out of the way
/// in a collapsible group that still says what is in effect, and shows live
/// capture feedback (status phases and a microphone level).
/// </summary>
[Collection("UiGlobalState")]
public class StreamingPanelTests
{
    /// <summary>A cache whose probe never loads weights, whatever is on disk.</summary>
    private static ModelCapabilityCache StreamingCache()
        => new()
        {
            Probe = _ => new ModelCapabilitySnapshot(
                Architecture: "moonshine_streaming",
                Variant: "test",
                Roles: TranscribeRole.Asr,
                SupportsTranslate: false,
                SupportsLanguageDetect: false,
                SupportsStreaming: true,
                SupportsSpecDecode: false,
                Features: new HashSet<Feature>(),
                Languages: [],
                TranslateTargetLanguages: []),
        };

    private static StreamingViewModel ViewModel(ITranscriptionService? service = null)
        => new(service ?? new StubTranscriptionService(), new SettingsViewModel(), StreamingCache());

    private static void WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            Thread.Sleep(10);
        }

        Assert.Fail("the condition never became true");
    }

    private static Control WithId(Control view, string id)
        => view.GetLogicalDescendants()
            .OfType<Control>()
            .First(c => AutomationProperties.GetAutomationId(c) == id);

    [AvaloniaFact]
    public void TheTranscriptIsOneFlowWithTentativeInItalics()
    {
        using var settings = new UiSettingsScope();
        var viewModel = ViewModel();
        var view = new StreamingView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1100, Height = 900 };
        window.Show();

        viewModel.CommittedText = "hello world";
        viewModel.TentativeText = " te";

        var block = Assert.IsType<SelectableTextBlock>(WithId(view, "streaming-transcript"));
        var runs = block.Inlines!.OfType<Run>().ToList();
        Assert.Equal(2, runs.Count);
        Assert.Equal("hello world", runs[0].Text);
        Assert.NotEqual(FontStyle.Italic, runs[0].FontStyle);
        Assert.Equal(" te", runs[1].Text);
        Assert.Equal(FontStyle.Italic, runs[1].FontStyle);
    }

    /// <summary>
    /// The transcript row takes the space the window gives it. It used to be an
    /// Auto row sized to its content, which left the star-sized row to the
    /// legend below it, so a long transcript grew the panel instead of scrolling
    /// inside it.
    /// </summary>
    [AvaloniaFact]
    public void TheTranscriptFillsTheAvailableHeight()
    {
        using var settings = new UiSettingsScope();
        var view = new StreamingView { DataContext = ViewModel() };
        var window = new Window { Content = view, Width = 1100, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var scroller = Assert.IsType<ScrollViewer>(
            view.GetLogicalDescendants().OfType<ScrollViewer>().First(s => s.Name == "TranscriptScroller"));
        Assert.True(scroller.Bounds.Height > 250,
            $"the transcript got {scroller.Bounds.Height:0}px of a 900px window");
    }

    [AvaloniaFact]
    public void TheEmptyTranscriptShowsAHintUntilTextArrives()
    {
        using var settings = new UiSettingsScope();
        var viewModel = ViewModel();
        var view = new StreamingView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1100, Height = 900 };
        window.Show();

        var hint = Assert.IsType<TextBlock>(WithId(view, "streaming-transcript-hint"));
        Assert.True(hint.IsVisible);
        Assert.Contains("Start", hint.Text, StringComparison.OrdinalIgnoreCase);

        viewModel.CommittedText = "hello";
        Assert.False(hint.IsVisible);
    }

    [AvaloniaFact]
    public void OptionsAreCollapsedByDefaultAndTheHeaderSummarisesWhatIsInEffect()
    {
        using var settings = new UiSettingsScope();
        var viewModel = ViewModel();
        var view = new StreamingView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1100, Height = 900 };
        window.Show();

        var options = Assert.IsType<Expander>(WithId(view, "streaming-options"));
        Assert.False(options.IsExpanded);
        Assert.Equal("Options — commit: Auto · utterance: 30 s · block pause: 1 s", viewModel.OptionsSummary);

        viewModel.SelectedCommitPolicy = StreamCommitPolicy.StreamCommitStablePrefix;
        viewModel.UtteranceSeconds = 10;
        viewModel.BlockPauseSeconds = 2.5;
        viewModel.MoonshineMinDecodeIntervalMs = 100;
        Assert.Equal(
            "Options — commit: Stable Prefix · utterance: 10 s · block pause: 2.5 s · family extensions set",
            viewModel.OptionsSummary);

        viewModel.BlockPauseSeconds = 0;
        Assert.Contains("block pause: off", viewModel.OptionsSummary, StringComparison.Ordinal);
        viewModel.ResetExtensionsCommand.Execute(null);
        Assert.DoesNotContain("family extensions", viewModel.OptionsSummary, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task ARunShowsStartingThenListeningAndDrivesTheMicrophoneMeter()
    {
        using var settings = new UiSettingsScope();
        var service = new ScriptedStreamingService();
        var viewModel = ViewModel(service);
        var view = new StreamingView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1100, Height = 900 };
        window.Show();

        WaitUntil(() => !viewModel.IsCheckingCapabilities);
        Task run = viewModel.StartStreamingCommand.ExecuteAsync(null);
        WaitUntil(() => viewModel.CommittedText == "hello world");

        Assert.Equal("Listening — speak now.", viewModel.StatusMessage);
        Assert.Equal(0.5, viewModel.AudioLevel, 3);
        var meter = Assert.IsType<ProgressBar>(WithId(view, "streaming-level"));
        Assert.True(meter.IsEffectivelyVisible);
        Assert.Equal(0.5, meter.Value, 3);

        service.Release();
        await run;

        Assert.Equal("Streaming complete.", viewModel.StatusMessage);
        Assert.Equal(0, viewModel.AudioLevel);
        Assert.False(meter.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task APauseSplitsTheTranscriptIntoBlocksAndTheMenuCopiesOne()
    {
        using var settings = new UiSettingsScope();
        var service = new ScriptedStreamingService(
        [
            new StreamUpdate { CommittedText = "first block" },
            new StreamUpdate { CommittedText = "first block", PauseBoundary = true },
            new StreamUpdate { CommittedText = "first block second block", IsFinal = true },
        ], gateAfter: -1);
        var viewModel = ViewModel(service);
        viewModel.BlockPauseSeconds = 2.5;
        var view = new StreamingView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1100, Height = 900 };
        window.Show();

        WaitUntil(() => !viewModel.IsCheckingCapabilities);
        await viewModel.StartStreamingCommand.ExecuteAsync(null);

        Assert.Equal(2.5, service.LastOptions!.BlockPauseSeconds);
        Assert.Equal(2, viewModel.CommittedBlocks.Count);
        Assert.Equal("first block", viewModel.CommittedBlocks[0]);
        Assert.Equal(" second block", viewModel.CommittedBlocks[1]);
        Assert.Equal("first block\n\n second block", viewModel.BuildCopyText());

        var block = Assert.IsType<SelectableTextBlock>(WithId(view, "streaming-transcript"));
        Assert.Contains("\n\n", block.Inlines!.OfType<Run>().Select(r => r.Text));

        var button = Assert.IsType<Button>(WithId(view, "streaming-copy-block"));
        Assert.True(button.IsEnabled);
        var menu = Assert.IsType<MenuFlyout>(button.Flyout);
        menu.ShowAt(button);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, menu.Items.Count);

        var first = Assert.IsType<MenuItem>(menu.Items[0]);
        Assert.Contains("first block", first.Header?.ToString(), StringComparison.Ordinal);
        first.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, first));
        for (int i = 0; i < 10 && !viewModel.StatusMessage.Contains("block 1", StringComparison.OrdinalIgnoreCase); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Assert.Equal("first block", await window.Clipboard!.TryGetTextAsync());
        Assert.Contains("block 1", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public void SelectionCanStartInTheBlankAreaBelowTheText()
    {
        using var settings = new UiSettingsScope();
        var viewModel = ViewModel();
        viewModel.CommittedText = "hello world";
        var view = new StreamingView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1100, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var block = Assert.IsType<SelectableTextBlock>(WithId(view, "streaming-transcript"));
        Assert.True(block.Bounds.Height > 200,
            $"the selectable block is only {block.Bounds.Height:0}px tall, so blank area below misses it");

        Point below = block.TranslatePoint(new Point(block.Bounds.Width / 2, block.Bounds.Height - 20), window)!.Value;
        Point onText = block.TranslatePoint(new Point(10, 8), window)!.Value;
        window.MouseDown(below, MouseButton.Left);
        window.MouseMove(onText, RawInputModifiers.LeftMouseButton);
        window.MouseUp(onText, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.NotEmpty(block.SelectedText);
    }

    // 0.3 s of audio: above PauseDetector.MinSpeechSeconds so one chunk
    // establishes speech or resumes it after a pause.
    private const int SpeechChunkSamples = 4800;

    [Fact]
    public void APauseIsSpeechThenTheConfiguredSilenceThenSpeech()
    {
        var detector = new PauseDetector(1.0);
        Assert.False(detector.Add(0.001, 800)); // silence before any speech
        Assert.False(detector.Add(0.4, SpeechChunkSamples)); // speech
        for (int i = 0; i < 19; i++)
        {
            Assert.False(detector.Add(0.001, 800)); // 0.95 s: too short
        }

        Assert.False(detector.Add(0.4, SpeechChunkSamples));
        for (int i = 0; i < 21; i++)
        {
            Assert.False(detector.Add(0.001, 800)); // 1.05 s: a pause
        }

        Assert.True(detector.Add(0.4, SpeechChunkSamples));
        Assert.False(detector.Add(0.4, SpeechChunkSamples)); // once, on the resuming chunk

        // The threshold is the configured duration, not the default.
        var longer = new PauseDetector(2.0);
        longer.Add(0.4, SpeechChunkSamples);
        for (int i = 0; i < 21; i++)
        {
            longer.Add(0.001, 800); // 1.05 s, below 2 s
        }

        Assert.False(longer.Add(0.4, SpeechChunkSamples));
        for (int i = 0; i < 41; i++)
        {
            longer.Add(0.001, 800); // 2.05 s
        }

        Assert.True(longer.Add(0.4, SpeechChunkSamples));

        // Zero disables block splitting altogether.
        var off = new PauseDetector(0);
        off.Add(0.4, SpeechChunkSamples);
        for (int i = 0; i < 100; i++)
        {
            off.Add(0.001, 800);
        }

        Assert.False(off.Add(0.4, SpeechChunkSamples));
    }

    [Fact]
    public void ASpeechLevelPauseIsDetectedOverFluctuatingBackgroundNoise()
    {
        var detector = new PauseDetector(1.0);
        for (int i = 0; i < 10; i++)
        {
            detector.Add(i % 2 == 0 ? 0.13 : 0.17, 800); // ambient noise
        }

        for (int i = 0; i < 30; i++)
        {
            Assert.False(detector.Add(i % 2 == 0 ? 0.38 : 0.42, 800)); // speech
        }

        for (int i = 0; i < 40; i++)
        {
            Assert.False(detector.Add(i % 2 == 0 ? 0.13 : 0.17, 800)); // 2 s pause in noise
        }

        bool boundary = false;
        for (int i = 0; i < 10; i++)
        {
            boundary |= detector.Add(i % 2 == 0 ? 0.38 : 0.42, 800);
        }

        Assert.True(boundary);
    }

    [Fact]
    public void AShortNoiseBlipInsideAPauseDoesNotEndIt()
    {
        var detector = new PauseDetector(1.0);
        Assert.False(detector.Add(0.4, SpeechChunkSamples));
        for (int i = 0; i < 30; i++)
        {
            Assert.False(detector.Add(0.001, 800)); // 1.5 s pause
        }

        Assert.False(detector.Add(0.4, 800)); // 50 ms blip, below MinSpeechSeconds
        Assert.False(detector.Add(0.001, 800));
        Assert.True(detector.Add(0.4, SpeechChunkSamples));
    }

    [Fact]
    public void VadPauseTrackerCountsSilenceFramesIncludingHysteresisAndResumeFrame()
    {
        const int frame = 512; // 32 ms at 16 kHz
        var tracker = new VadPauseTracker(1.0, 16000, frame);

        Assert.False(tracker.Add(0.1f)); // silence before any speech
        Assert.False(tracker.Add(0.8f)); // speech
        for (int i = 0; i < 32; i++)
        {
            float probability = i % 3 == 0 ? 0.4f : 0.2f; // 0.4 is the hysteresis band
            Assert.False(tracker.Add(probability));
        }

        // The first 0.4 frame keeps the speaking state; the next 31 frames are
        // silence (15872) and the resuming frame reaches 1 s.
        Assert.True(tracker.Add(0.8f));
        Assert.False(tracker.Add(0.8f)); // once, on the resuming frame

        for (int i = 0; i < 10; i++)
        {
            Assert.False(tracker.Add(0.2f)); // 0.32 s, below 1 s
        }

        Assert.False(tracker.Add(0.8f));
        Assert.False(new VadPauseTracker(0, 16000, frame).Add(0.8f));
    }

    [AvaloniaFact]
    public void InputLevelMapsSilenceToZeroAndScalesQuietSpeechIntoTheBar()
    {
        Assert.Equal(0, TranscriptionService.InputLevel([]));
        Assert.Equal(0, TranscriptionService.InputLevel([0f, 0f, 0f]));
        // RMS of ±0.25 is 0.25; the display scale takes its square root.
        Assert.Equal(0.5, TranscriptionService.InputLevel([0.25f, -0.25f]), 6);
        Assert.InRange(TranscriptionService.InputLevel([0.01f, -0.01f]), 0.09, 0.11);
    }

    /// <summary>
    /// Yields scripted updates. The default script runs two updates with a gate
    /// between them so a test can act mid-run.
    /// </summary>
    private sealed class ScriptedStreamingService : ITranscriptionService
    {
        private readonly IReadOnlyList<StreamUpdate> _updates;
        private readonly int _gateAfter;
        private readonly TaskCompletionSource _gate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ScriptedStreamingService(IReadOnlyList<StreamUpdate>? updates = null, int gateAfter = 1)
        {
            _updates = updates ??
            [
                new StreamUpdate
                {
                    FullText = "hello world te",
                    CommittedText = "hello world",
                    TentativeText = "te",
                    AudioLevel = 0.5,
                },
                new StreamUpdate
                {
                    FullText = "hello world again",
                    CommittedText = "hello world again",
                    TentativeText = string.Empty,
                    IsFinal = true,
                },
            ];
            _gateAfter = gateAfter;
        }

        public StreamOptions? LastOptions { get; private set; }

        public void Release() => _gate.TrySetResult();

        public Task<TranscriptionResult> TranscribeAsync(
            string audioPath, string modelPath, TranscriptionOptions options,
            IProgress<double>? progress = null, IProgress<string>? liveText = null, IProgress<TranscriptionPhase>? phase = null, IProgress<TranscriptionStep>? step = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public async IAsyncEnumerable<StreamUpdate> StreamTranscribeAsync(
            string modelPath, StreamOptions options,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            for (int i = 0; i < _updates.Count; i++)
            {
                if (i == _gateAfter)
                {
                    await _gate.Task.WaitAsync(cancellationToken);
                }

                yield return _updates[i];
            }
        }

        public Task<MemoryProbeResult> ProbeMemoryAsync(
            string audioPath, string modelPath, TranscriptionOptions options,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<List<BatchItemResult>> BatchTranscribeAsync(
            IReadOnlyList<string> audioPaths, string modelPath, TranscriptionOptions options,
            IProgress<int>? progress = null, IProgress<BatchFileStep>? fileStepProgress = null,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
