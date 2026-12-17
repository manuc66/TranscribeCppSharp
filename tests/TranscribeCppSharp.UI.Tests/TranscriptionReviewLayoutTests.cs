using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using TranscribeCppSharp.UI.Views;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// The reworked Transcription workspace: transcript on the left, segments and
/// the other result views on the right, and clicking a segment row replays it
/// and highlights it while it plays.
/// </summary>
[Collection("UiGlobalState")]
public class TranscriptionReviewLayoutTests
{
    private static void WithViewModel(
        FakeSegmentPlaybackControl player,
        Action<TranscriptionViewModel, string> test)
    {
        string? previous = ModelStore.CacheRootOverride;
        ModelStore.CacheRootOverride = Path.Combine(
            Path.GetTempPath(), "tcsharp-review-layout-" + Guid.NewGuid().ToString("N"));
        using var settings = new UiSettingsScope();
        string audio = Path.Combine(
            Path.GetTempPath(), "tcsharp-review-layout-" + Guid.NewGuid().ToString("N") + ".wav");
        File.WriteAllBytes(audio, []);
        try
        {
            var viewModel = new TranscriptionViewModel(
                new StubTranscriptionService(),
                new SettingsViewModel(),
                new ModelCapabilityCache(),
                player,
                waveformProvider: new FakeWaveformProvider());
            viewModel.AudioPath = audio;
            test(viewModel, audio);
        }
        finally
        {
            File.Delete(audio);
            ModelStore.CacheRootOverride = previous;
        }
    }

    private static void LoadResult(TranscriptionViewModel viewModel)
    {
        var result = new TranscriptionResult
        {
            FullText = "first segment second segment",
            DetectedLanguage = "en",
            Segments =
            [
                new MergedSegment(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "first segment", 0),
                new MergedSegment(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6), "second segment", 1),
            ],
        };
        viewModel.Result = result;
        viewModel.Segments = new ObservableCollection<MergedSegment>(result.Segments);
        viewModel.HasResult = true;
    }

    private static (Window Window, TranscriptionView View) Show(TranscriptionViewModel viewModel, double width = 1100)
    {
        var view = new TranscriptionView { DataContext = viewModel };
        // Tall enough that the results section (below the form) is inside the
        // window and a headless pointer click actually reaches the row.
        var window = new Window { Content = view, Width = width, Height = 3000 };
        window.Show();
        Settle(window);
        return (window, view);
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static Control Find(TranscriptionView view, string automationId)
        => view.GetLogicalDescendants()
            .OfType<Control>()
            .First(c => AutomationProperties.GetAutomationId(c) == automationId);

    private static Rect BoundsIn(Control control, Window window)
        => control.TranslatePoint(new Point(0, 0), window) is { } origin
            ? new Rect(origin, control.Bounds.Size)
            : default;

    private static void Click(Window window, Control control)
    {
        Settle(window);
        Point at = control.TranslatePoint(
                new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("the control has no position in the window");
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Settle(window);
    }

    [AvaloniaFact]
    public void TranscriptAndSegmentsSitSideBySideWithoutOverlapping()
    {
        WithViewModel(new FakeSegmentPlaybackControl(), (viewModel, _) =>
        {
            LoadResult(viewModel);
            var (window, view) = Show(viewModel);

            Control transcript = Find(view, "transcription-text");
            Control segments = Find(view, "transcription-segments-grid");

            Assert.True(transcript.IsEffectivelyVisible, "the transcript is not visible");
            Assert.True(segments.IsEffectivelyVisible, "the segments grid is not visible");

            Rect transcriptBounds = BoundsIn(transcript, window);
            Rect segmentBounds = BoundsIn(segments, window);
            Assert.True(transcriptBounds.Width > 100, $"transcript width is {transcriptBounds.Width}");
            Assert.True(segmentBounds.Width > 100, $"segments width is {segmentBounds.Width}");
            Assert.False(transcriptBounds.Intersects(segmentBounds), "the two columns overlap");
            Assert.True(
                transcriptBounds.Right <= segmentBounds.Left + 0.5,
                $"the transcript ({transcriptBounds}) is not left of the segments ({segmentBounds})");

            // The same side-by-side shape survives at the window's minimum width.
            window.Width = 640;
            Settle(window);
            Rect narrowTranscript = BoundsIn(transcript, window);
            Rect narrowSegments = BoundsIn(segments, window);
            Assert.True(narrowTranscript.Width > 60, $"narrow transcript width is {narrowTranscript.Width}");
            Assert.True(narrowSegments.Width > 60, $"narrow segments width is {narrowSegments.Width}");
            Assert.False(narrowTranscript.Intersects(narrowSegments), "the columns overlap at 640 px");
        });
    }

    [AvaloniaFact]
    public void ClickingASegmentRowPlaysItAndHighlightsItUntilPlaybackEnds()
    {
        var player = new FakeSegmentPlaybackControl();
        WithViewModel(player, (viewModel, audio) =>
        {
            LoadResult(viewModel);
            var (window, view) = Show(viewModel);

            DataGrid grid = (DataGrid)Find(view, "transcription-segments-grid");
            SegmentReviewItem firstItem = viewModel.ReviewSegments[0];
            DataGridRow row = grid.GetVisualDescendants()
                .OfType<DataGridRow>()
                .First(r => ReferenceEquals(r.DataContext, firstItem));
            TextBlock text = row.GetVisualDescendants()
                .OfType<TextBlock>()
                .First(t => t.Text == "first segment");

            Click(window, text);

            Assert.Equal(1, player.Calls);
            Assert.Equal((audio, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)), player.Last);
            Assert.Same(firstItem, viewModel.SelectedReviewSegment);
            Assert.True(firstItem.IsPlaying);
            Assert.Contains("playing", row.Classes);

            player.Finish();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.False(firstItem.IsPlaying);
            Assert.DoesNotContain("playing", row.Classes);
            Assert.Null(viewModel.PlayingReviewSegment);
        });
    }

    [AvaloniaFact]
    public void ClickingTheWaveformSeeksFromThatPointToTheEnd()
    {
        var player = new FakeSegmentPlaybackControl();
        WithViewModel(player, (viewModel, _) =>
        {
            LoadResult(viewModel);
            var (window, view) = Show(viewModel);

            Control waveform = Find(view, "transcription-waveform");
            Assert.True(waveform.IsEffectivelyVisible, "the waveform is not visible");
            Assert.True(viewModel.CanSeekWaveform);

            Click(window, waveform);

            Assert.Equal(1, player.Calls);
            Assert.NotNull(player.Last);
            Assert.InRange(player.Last.Value.Start.TotalSeconds, 2.7, 3.3);
            Assert.Equal(TimeSpan.FromSeconds(6), player.Last.Value.End);
            Assert.Equal(player.Last.Value.Start, viewModel.PlaybackPosition);
            Assert.True(viewModel.IsAudioPlaying);
        });
    }

    [AvaloniaFact]
    public void ClickingTheRowPlayButtonPlaysTheSegmentOnce()
    {
        var player = new FakeSegmentPlaybackControl();
        WithViewModel(player, (viewModel, _) =>
        {
            LoadResult(viewModel);
            var (window, view) = Show(viewModel);

            DataGrid grid = (DataGrid)Find(view, "transcription-segments-grid");
            SegmentReviewItem firstItem = viewModel.ReviewSegments[0];
            DataGridRow row = grid.GetVisualDescendants()
                .OfType<DataGridRow>()
                .First(r => ReferenceEquals(r.DataContext, firstItem));
            Button play = row.GetVisualDescendants()
                .OfType<Button>()
                .First(b => AutomationProperties.GetName(b) == "Play segment");

            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);

            Assert.Equal(1, player.Calls);
            Assert.True(firstItem.IsPlaying);
        });
    }
}
