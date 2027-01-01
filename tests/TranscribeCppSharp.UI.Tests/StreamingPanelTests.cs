using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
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
        Assert.Equal("Options — commit: Auto · utterance: 30 s", viewModel.OptionsSummary);

        viewModel.SelectedCommitPolicy = StreamCommitPolicy.StreamCommitStablePrefix;
        viewModel.UtteranceSeconds = 10;
        viewModel.MoonshineMinDecodeIntervalMs = 100;
        Assert.Equal(
            "Options — commit: Stable Prefix · utterance: 10 s · family extensions set",
            viewModel.OptionsSummary);

        viewModel.ResetExtensionsCommand.Execute(null);
        Assert.Equal("Options — commit: Stable Prefix · utterance: 10 s", viewModel.OptionsSummary);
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
    public void InputLevelMapsSilenceToZeroAndScalesQuietSpeechIntoTheBar()
    {
        Assert.Equal(0, TranscriptionService.InputLevel([]));
        Assert.Equal(0, TranscriptionService.InputLevel([0f, 0f, 0f]));
        // RMS of ±0.25 is 0.25; the display scale takes its square root.
        Assert.Equal(0.5, TranscriptionService.InputLevel([0.25f, -0.25f]), 6);
        Assert.InRange(TranscriptionService.InputLevel([0.01f, -0.01f]), 0.09, 0.11);
    }

    /// <summary>Yields two updates, with a gate between them so a test can act mid-run.</summary>
    private sealed class ScriptedStreamingService : ITranscriptionService
    {
        private readonly TaskCompletionSource _gate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _gate.TrySetResult();

        public Task<TranscriptionResult> TranscribeAsync(
            string audioPath, string modelPath, TranscriptionOptions options,
            IProgress<double>? progress = null, IProgress<string>? liveText = null, IProgress<TranscriptionPhase>? phase = null, IProgress<TranscriptionStep>? step = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public async IAsyncEnumerable<StreamUpdate> StreamTranscribeAsync(
            string modelPath, StreamOptions options,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new StreamUpdate
            {
                FullText = "hello world te",
                CommittedText = "hello world",
                TentativeText = "te",
                AudioLevel = 0.5,
            };

            await _gate.Task.WaitAsync(cancellationToken);

            yield return new StreamUpdate
            {
                FullText = "hello world again",
                CommittedText = "hello world again",
                TentativeText = string.Empty,
                IsFinal = true,
            };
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
