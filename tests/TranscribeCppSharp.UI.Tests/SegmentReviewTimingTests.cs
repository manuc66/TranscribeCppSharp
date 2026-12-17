using System.Collections.ObjectModel;
using Avalonia.Headless.XUnit;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// A segment the model reported no interval for: the review row shows no time
/// and nothing is played, instead of playing from the window start.
/// </summary>
/// <remarks>
/// The windowed run shifts every segment by its window's start, so a segment
/// whose native start and end are both zero lands on the window start with an
/// empty duration. Granite and MOSS do that (measured on the repository's test
/// asset); playing such a row would play whatever starts that window.
/// </remarks>
[Collection("UiGlobalState")]
public class SegmentReviewTimingTests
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

    private static void WithViewModel(Action<TranscriptionViewModel, RecordingSegmentPlayer> test)
    {
        string? previous = ModelStore.CacheRootOverride;
        ModelStore.CacheRootOverride = Path.Combine(
            Path.GetTempPath(), "tcsharp-review-" + Guid.NewGuid().ToString("N"));
        using var settings = new UiSettingsScope();
        try
        {
            var player = new RecordingSegmentPlayer();
            var viewModel = new TranscriptionViewModel(
                new StubTranscriptionService(), new SettingsViewModel(), new ModelCapabilityCache(), player);
            test(viewModel, player);
        }
        finally
        {
            ModelStore.CacheRootOverride = previous;
        }
    }

    [Fact]
    public void A_Row_Without_Timing_Shows_No_Time()
    {
        var item = new SegmentReviewItem(
            new MergedSegment(TimeSpan.FromSeconds(29), TimeSpan.FromSeconds(29), "words", 1));

        Assert.False(item.HasTiming);
        Assert.Equal(string.Empty, item.StartText);
        Assert.Equal(string.Empty, item.EndText);
        Assert.Contains("no timing", item.PlayHint);
    }

    [Fact]
    public void A_Timed_Row_Shows_Its_Interval()
    {
        var item = new SegmentReviewItem(
            new MergedSegment(TimeSpan.FromSeconds(65), TimeSpan.FromSeconds(70), "words", 1));

        Assert.True(item.HasTiming);
        Assert.Equal("00:01:05", item.StartText);
        Assert.Equal("00:01:10", item.EndText);
    }

    [AvaloniaFact]
    public void Playing_A_Row_Without_Timing_Is_Refused_With_A_Reason()
    {
        WithViewModel((viewModel, player) =>
        {
            viewModel.Segments = new ObservableCollection<MergedSegment>(
            [
                new MergedSegment(TimeSpan.FromSeconds(29), TimeSpan.FromSeconds(29), "words", 1),
            ]);
            SegmentReviewItem item = Assert.Single(viewModel.ReviewSegments);

            bool started = viewModel.PlayReviewSegment(item);

            Assert.False(started);
            Assert.Null(player.LastSpan);
            Assert.Contains("no timing", viewModel.StatusMessage);
        });
    }

    [AvaloniaFact]
    public void Playing_A_Timed_Row_Plays_Its_Span()
    {
        WithViewModel((viewModel, player) =>
        {
            viewModel.AudioPath = Path.GetTempFileName();
            try
            {
                viewModel.Segments = new ObservableCollection<MergedSegment>(
                [
                    new MergedSegment(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(7), "words", 1),
                ]);
                SegmentReviewItem item = Assert.Single(viewModel.ReviewSegments);

                Assert.True(viewModel.PlayReviewSegment(item));
                Assert.Equal((TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(7)), player.LastSpan);
            }
            finally
            {
                File.Delete(viewModel.AudioPath);
            }
        });
    }
}
