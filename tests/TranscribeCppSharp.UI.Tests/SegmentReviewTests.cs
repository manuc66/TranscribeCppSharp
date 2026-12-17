using System.Collections.ObjectModel;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// A controllable segment player for the review tests: records the interval it
/// was asked to play and can end playback on demand, without starting a process.
/// </summary>
internal sealed class FakeSegmentPlaybackControl : ISegmentPlayer, ISegmentPlaybackControl
{
    public bool Result { get; set; } = true;

    public string? Error { get; set; }

    public int Calls { get; private set; }

    public (string AudioPath, TimeSpan Start, TimeSpan End)? Last { get; private set; }

    public bool IsPlaying { get; private set; }

    public event Action? PlaybackEnded;

    public event Action<TimeSpan>? PositionChanged;

    public bool TryPlay(string audioPath, TimeSpan start, TimeSpan endTime, out string? failure)
    {
        Calls++;
        Last = (audioPath, start, endTime);
        if (!Result)
        {
            failure = Error;
            return false;
        }

        IsPlaying = true;
        failure = null;
        return true;
    }

    public void StopPlayback()
    {
        if (!IsPlaying)
        {
            return;
        }

        IsPlaying = false;
        PlaybackEnded?.Invoke();
    }

    /// <summary>Ends the excerpt as a finished process would.</summary>
    public void Finish()
    {
        if (!IsPlaying)
        {
            return;
        }

        IsPlaying = false;
        PlaybackEnded?.Invoke();
    }

    /// <summary>Reports a media-timeline position as ffplay's status line would.</summary>
    public void ReportPosition(TimeSpan position) => PositionChanged?.Invoke(position);
}

/// <summary>
/// The review grid wraps raw segments for selection and playback state without
/// replacing or modifying them, and marks the row that is playing.
/// </summary>
[Collection("UiGlobalState")]
public class SegmentReviewTests
{
    private static void WithViewModel(
        ISegmentPlayer player,
        Action<TranscriptionViewModel, string> test)
    {
        string? previous = ModelStore.CacheRootOverride;
        ModelStore.CacheRootOverride = Path.Combine(
            Path.GetTempPath(), "tcsharp-review-panel-" + Guid.NewGuid().ToString("N"));
        using var settings = new UiSettingsScope();
        string audio = Path.Combine(
            Path.GetTempPath(), "tcsharp-review-panel-" + Guid.NewGuid().ToString("N") + ".wav");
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

    private static MergedSegment Segment(double start, double end, int speaker, string text)
        => new(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), text, speaker);

    [Fact]
    public void ReviewRowsWrapTheRawSegmentsAndRebuildWhenTheResultChanges()
    {
        WithViewModel(new FakeSegmentPlaybackControl(), (viewModel, _) =>
        {
            MergedSegment first = Segment(1, 2, 0, "first");
            MergedSegment second = Segment(3, 4, 1, "second");
            viewModel.Result = new TranscriptionResult { FullText = "first second", Segments = [first, second] };
            viewModel.Segments = new ObservableCollection<MergedSegment> { first, second };

            Assert.Equal(2, viewModel.ReviewSegments.Count);
            Assert.Same(first, viewModel.ReviewSegments[0].Segment);
            Assert.Same(second, viewModel.ReviewSegments[1].Segment);
            Assert.Equal("first", viewModel.ReviewSegments[0].Text);
            Assert.Equal(1, viewModel.ReviewSegments[1].SpeakerId);

            // The raw collection is the same object, and a new result gets fresh
            // rows rather than mutating the old ones.
            Assert.Same(first, viewModel.Segments[0]);
            SegmentReviewItem oldRow = viewModel.ReviewSegments[0];
            MergedSegment only = Segment(5, 6, 0, "only");
            viewModel.Segments = new ObservableCollection<MergedSegment> { only };

            Assert.Single(viewModel.ReviewSegments);
            Assert.NotSame(oldRow, viewModel.ReviewSegments[0]);
            Assert.Same(only, viewModel.ReviewSegments[0].Segment);
            Assert.Null(viewModel.SelectedReviewSegment);
            Assert.Null(viewModel.PlayingReviewSegment);
        });
    }

    [AvaloniaFact]
    public void PlayingAReviewRowSelectsItAndMarksItUntilPlaybackEnds()
    {
        var player = new FakeSegmentPlaybackControl();
        WithViewModel(player, (viewModel, audio) =>
        {
            viewModel.Segments = new ObservableCollection<MergedSegment>
            {
                Segment(4, 9, 0, "first"),
                Segment(10, 12, 1, "second"),
            };
            SegmentReviewItem item = viewModel.ReviewSegments[0];

            bool started = viewModel.PlayReviewSegment(item);

            Assert.True(started);
            Assert.Equal((audio, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(9)), player.Last);
            Assert.Same(item, viewModel.SelectedReviewSegment);
            Assert.Same(item, viewModel.PlayingReviewSegment);
            Assert.True(item.IsPlaying);
            Assert.Contains("Playing", viewModel.StatusMessage);

            player.Finish();
            Dispatcher.UIThread.RunJobs();

            Assert.False(item.IsPlaying);
            Assert.Null(viewModel.PlayingReviewSegment);
        });
    }

    [AvaloniaFact]
    public void PlayingAnotherRowClearsThePreviousMark()
    {
        var player = new FakeSegmentPlaybackControl();
        WithViewModel(player, (viewModel, _) =>
        {
            viewModel.Segments = new ObservableCollection<MergedSegment>
            {
                Segment(1, 2, 0, "first"),
                Segment(3, 4, 0, "second"),
            };
            SegmentReviewItem first = viewModel.ReviewSegments[0];
            SegmentReviewItem second = viewModel.ReviewSegments[1];

            viewModel.PlayReviewSegment(first);
            viewModel.PlayReviewSegment(second);

            Assert.False(first.IsPlaying);
            Assert.True(second.IsPlaying);
            Assert.Same(second, viewModel.PlayingReviewSegment);
            Assert.Same(second, viewModel.SelectedReviewSegment);
        });
    }

    [Fact]
    public void AFailedPlayAttemptMarksNoRowAndSaysWhy()
    {
        var player = new FakeSegmentPlaybackControl { Result = false, Error = "ffplay was not found" };
        WithViewModel(player, (viewModel, _) =>
        {
            viewModel.Segments = new ObservableCollection<MergedSegment>
            {
                Segment(1, 2, 0, "first"),
            };
            SegmentReviewItem item = viewModel.ReviewSegments[0];

            bool started = viewModel.PlayReviewSegment(item);

            Assert.False(started);
            Assert.Same(item, viewModel.SelectedReviewSegment);
            Assert.False(item.IsPlaying);
            Assert.Null(viewModel.PlayingReviewSegment);
            Assert.Contains("Cannot play", viewModel.StatusMessage);
            Assert.Contains("ffplay", viewModel.StatusMessage);
        });
    }

    [Fact]
    public void APlayerWithoutLifecycleStillPlaysButDoesNotClaimARowIsPlaying()
    {
        var player = new PlainRecordingPlayer();
        WithViewModel(player, (viewModel, _) =>
        {
            viewModel.Segments = new ObservableCollection<MergedSegment>
            {
                Segment(7, 8, 0, "first"),
            };
            SegmentReviewItem item = viewModel.ReviewSegments[0];

            Assert.True(viewModel.PlayReviewSegment(item));
            Assert.Same(item, viewModel.SelectedReviewSegment);
            Assert.False(item.IsPlaying);
            Assert.Null(viewModel.PlayingReviewSegment);
            Assert.Equal(1, player.Calls);
        });
    }

    [Fact]
    public void FfplayControlStopsQuietlyWhenNothingIsPlaying()
    {
        var player = new FfplaySegmentPlayer();
        int ended = 0;
        player.PlaybackEnded += () => ended++;

        player.StopPlayback();

        Assert.False(player.IsPlaying);
        Assert.Equal(0, ended);
    }

    private sealed class PlainRecordingPlayer : ISegmentPlayer
    {
        public int Calls { get; private set; }

        public bool TryPlay(string audioPath, TimeSpan start, TimeSpan endTime, out string? failure)
        {
            Calls++;
            failure = null;
            return true;
        }
    }
}
