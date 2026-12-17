using System.Collections.ObjectModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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
/// The Speakers grid: a row must show its turn's times, and its play button must
/// play that row's span.
/// </summary>
/// <remarks>
/// Both halves were broken together: the time columns formatted a
/// <see cref="TimeSpan"/> with a numeric format and rendered empty, and the only
/// play button was the per-speaker sample, so a row could not be heard. The test
/// reads the arranged grid, not the view model alone, because the empty cells
/// came from the binding.
/// </remarks>
[Collection("UiGlobalState")]
public class SpeakerTurnPlaybackTests
{
    /// <summary>Records the span instead of starting a process.</summary>
    private sealed class RecordingSegmentPlayer : ISegmentPlayer
    {
        public (TimeSpan Start, TimeSpan End)? LastSpan { get; private set; }

        public bool TryPlay(string audioPath, TimeSpan start, TimeSpan endTime, out string? failure)
        {
            failure = null;
            LastSpan = (start, endTime);
            return true;
        }
    }

    [AvaloniaFact]
    public void A_Speaker_Turn_Shows_Its_Times_And_Its_Play_Button_Plays_That_Turn()
    {
        string? previous = ModelStore.CacheRootOverride;
        ModelStore.CacheRootOverride = Path.Combine(
            Path.GetTempPath(), "tcsharp-turns-" + Guid.NewGuid().ToString("N"));
        using var settings = new UiSettingsScope();
        string audio = Path.Combine(
            Path.GetTempPath(), "tcsharp-turns-" + Guid.NewGuid().ToString("N") + ".wav");
        File.WriteAllBytes(audio, []);
        try
        {
            var player = new RecordingSegmentPlayer();
            var transcription = new TranscriptionViewModel(
                new StubTranscriptionService(),
                new SettingsViewModel(),
                new ModelCapabilityCache(),
                player);

            var root = new MainWindowViewModel(
                transcription,
                new StreamingViewModel(new StubTranscriptionService(), new SettingsViewModel(), new ModelCapabilityCache()),
                new BatchViewModel(new StubTranscriptionService(), new SettingsViewModel()),
                new ModelManagerViewModel(),
                new SettingsViewModel(),
                new HistoryViewModel());
            var window = new MainWindow { DataContext = root };
            window.Show();

            var result = new TranscriptionResult
            {
                FullText = "first second",
                Segments =
                [
                    new MergedSegment(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(7), "first", 1),
                    new MergedSegment(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(12), "second", 2),
                ],
                SpeakerSegments =
                [
                    new SpeakerSegmentResult(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(7), 1, float.NaN),
                    new SpeakerSegmentResult(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(12), 2, float.NaN),
                ],
            };
            transcription.Result = result;
            transcription.SpeakerSegments = new ObservableCollection<SpeakerSegmentResult>(result.SpeakerSegments);
            transcription.AudioPath = audio;
            transcription.HasResult = true;

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // The Speakers tab is materialized only once selected.
            var tabs = window.GetVisualDescendants().OfType<TabControl>()
                .First(t => AutomationProperties.GetAutomationId(t) == "transcription-results");
            tabs.SelectedItem = tabs.Items.OfType<TabItem>()
                .First(t => AutomationProperties.GetName(t) == "Transcript speakers");

            for (int i = 0; i < 5; i++)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            DataGrid grid = window.GetVisualDescendants().OfType<DataGrid>()
                .First(g => AutomationProperties.GetAutomationId(g) == "transcription-speakers-grid");

            List<string?> texts = grid.GetVisualDescendants().OfType<TextBlock>()
                .Select(t => t.Text).ToList();
            Assert.Contains("00:00:05", texts);
            Assert.Contains("00:00:07", texts);

            // The first play button of the grid belongs to the first row and must
            // play that row's span, not the speaker's longest turn.
            Button play = grid.GetVisualDescendants().OfType<Button>()
                .First(b => AutomationProperties.GetName(b) == "Play speaker turn");
            Assert.True(play.Command!.CanExecute(play.CommandParameter));
            play.Command.Execute(play.CommandParameter);

            Assert.Equal((TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(7)), player.LastSpan);
        }
        finally
        {
            ModelStore.CacheRootOverride = previous;
            File.Delete(audio);
        }
    }
}
