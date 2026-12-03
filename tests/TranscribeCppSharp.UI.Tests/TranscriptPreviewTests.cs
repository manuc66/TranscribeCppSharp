using TranscribeCppSharp.Audio;
using TranscribeCppSharp.UI.Services;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// The live preview shown while a run is in flight: one line per finished
/// segment, so a growing transcript does not read as one continuous block.
/// </summary>
public class TranscriptPreviewTests
{
    private static MergedSegment Segment(int seconds, string text, int speaker = 0)
        => new(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(seconds + 2), text, speaker);

    [Fact]
    public void EachSegmentGetsItsOwnLineStartingAtItsPositionInTheFile()
    {
        string preview = TranscriptPreview.Build(
        [
            Segment(0, "Hello there."),
            Segment(65, "General Kenobi."),
        ]);

        Assert.Equal("[00:00:00] Hello there.\n[00:01:05] General Kenobi.", preview);
    }

    [Fact]
    public void SpeakerIdsAreShownOnceTheRunReportsMoreThanOneSpeaker()
    {
        string oneSpeaker = TranscriptPreview.Build(
        [
            Segment(0, "Hello.", speaker: 1),
            Segment(2, "Again.", speaker: 1),
        ]);
        Assert.Equal("[00:00:00] Hello.\n[00:00:02] Again.", oneSpeaker);

        string twoSpeakers = TranscriptPreview.Build(
        [
            Segment(0, "Hello.", speaker: 1),
            Segment(2, "Hi.", speaker: 2),
        ]);
        Assert.Equal("[00:00:00] Speaker 1: Hello.\n[00:00:02] Speaker 2: Hi.", twoSpeakers);
    }

    [Fact]
    public void NoFinishedSegmentYieldsAnEmptyPreview()
    {
        Assert.Equal(string.Empty, TranscriptPreview.Build([]));
    }

    [Fact]
    public void SegmentTextIsTrimmed()
    {
        string preview = TranscriptPreview.Build([Segment(0, "  padded  ")]);

        Assert.Equal("[00:00:00] padded", preview);
    }
}
