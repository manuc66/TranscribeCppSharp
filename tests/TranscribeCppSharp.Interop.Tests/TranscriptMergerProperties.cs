using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.Audio;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Properties of the seam merge. The examples in
/// <see cref="TranscriptMergerTests"/> pin the cases; these check the rule for
/// every ordered transcript the model can return.
/// </summary>
/// <remarks>
/// Spec (docs/diarization.md, docs/server.md): a segment is kept when its
/// absolute start is at or after <c>lastEnd - 500 ms</c>; timestamps are shifted
/// by the window's start; segments are emitted in input order; the last kept end
/// is the seam for the next window. Out-of-order transcripts are not supported
/// and are not generated here. <c>retain:false</c> keeps the seam bookkeeping
/// but stores nothing.
/// </remarks>
public class TranscriptMergerProperties
{
    private const long ToleranceMs = TranscriptMerger.SeamToleranceMs;
    private const long NothingKeptYet = long.MinValue / 2;
    private const int WindowLength = WindowPlanner.SampleRate * 10;

    [Property(MaxTest = 300)]
    public bool Shift_AddsTheOffsetAndPreservesTheRest(
        int offsetSeed,
        int startSeed,
        int durationSeed,
        string? text,
        int speakerId,
        int probabilitySeed)
    {
        var window = new AudioWindow(offsetSeed & 0x7FFFFFFF, WindowLength);
        long start = (startSeed & 0x7FFFFFFF) % 1_000_000;
        long end = start + 1 + ((durationSeed & 0x7FFFFFFF) % 1_000_000);
        float probability = ((probabilitySeed & 0x7FFFFFFF) % 101) / 100f;

        var word = new WordResult(TimeSpan.FromMilliseconds(start), TimeSpan.FromMilliseconds(end), text ?? string.Empty);
        var speaker = new SpeakerSegmentResult(
            TimeSpan.FromMilliseconds(start),
            TimeSpan.FromMilliseconds(end),
            speakerId,
            probability);

        WordResult shiftedWord = TranscriptMerger.Shift(window, word);
        SpeakerSegmentResult shiftedSpeaker = TranscriptMerger.Shift(window, speaker);

        Assert.Equal(TimeSpan.FromMilliseconds(start + window.StartMs), shiftedWord.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(end + window.StartMs), shiftedWord.End);
        Assert.Equal(word.Text, shiftedWord.Text);

        Assert.Equal(TimeSpan.FromMilliseconds(start + window.StartMs), shiftedSpeaker.Start);
        Assert.Equal(TimeSpan.FromMilliseconds(end + window.StartMs), shiftedSpeaker.End);
        Assert.Equal(speakerId, shiftedSpeaker.SpeakerId);
        Assert.Equal(probability, shiftedSpeaker.Probability);

        return true;
    }

    [Property(MaxTest = 150)]
    public bool FirstWindow_KeepsEverySegmentShiftedByItsOffset(int offsetSeed, int[] seeds, string?[] texts)
    {
        var window = new AudioWindow(offsetSeed & 0x7FFFFFFF, WindowLength);
        SegmentResult[] segments = BuildSegments(seeds, texts);
        var merger = new TranscriptMerger();

        IReadOnlyList<MergedSegment> kept = merger.Add(window, TranscriptOf(segments));

        Assert.Equal(segments.Length, kept.Count);
        Assert.Equal(segments.Length, merger.Segments.Count);

        for (int i = 0; i < segments.Length; i++)
        {
            long start = (long)segments[i].Start.TotalMilliseconds + window.StartMs;
            long end = (long)segments[i].End.TotalMilliseconds + window.StartMs;

            Assert.Equal(TimeSpan.FromMilliseconds(start), kept[i].Start);
            Assert.Equal(TimeSpan.FromMilliseconds(end), kept[i].End);
            Assert.Equal(segments[i].Text, kept[i].Text);
            Assert.Equal(segments[i].SpeakerId, kept[i].SpeakerId);
            Assert.Equal(kept[i], merger.Segments[i]);
        }

        return true;
    }

    [Property(MaxTest = 150)]
    public bool Seam_MatchesTheReferenceModel(int[] firstSeeds, string?[] firstTexts, int[] secondSeeds, string?[] secondTexts)
    {
        SegmentResult[] firstSegments = BuildSegments(firstSeeds, firstTexts);
        SegmentResult[] secondSegments = BuildSegments(secondSeeds, secondTexts);

        var firstWindow = new AudioWindow(0, WindowLength);
        var firstMerger = new TranscriptMerger();
        IReadOnlyList<MergedSegment> keptFirst = firstMerger.Add(firstWindow, TranscriptOf(firstSegments));
        long lastEnd = keptFirst.Count == 0
            ? NothingKeptYet
            : (long)keptFirst[^1].End.TotalMilliseconds;

        // Start the second window one overlap before the first one ended, so
        // its segments land on both sides of the seam.
        long secondStartMs = Math.Max(0, lastEnd - 1000);
        var secondWindow = new AudioWindow((int)(secondStartMs * WindowPlanner.SampleRate / 1000), WindowLength);
        Assert.Equal(secondStartMs, secondWindow.StartMs);

        IReadOnlyList<MergedSegment> keptSecond = firstMerger.Add(secondWindow, TranscriptOf(secondSegments));
        List<MergedSegment> expected = Reference(secondSegments, secondWindow.StartMs, lastEnd);

        Assert.Equal(expected, keptSecond);
        Assert.Equal(keptFirst.Concat(keptSecond), firstMerger.Segments);

        // The same windows through a non-retaining merger must keep the same
        // segments, but store none of them.
        var nonRetaining = new TranscriptMerger(retain: false);
        Assert.Equal(keptFirst, nonRetaining.Add(firstWindow, TranscriptOf(firstSegments)));
        Assert.Equal(keptSecond, nonRetaining.Add(secondWindow, TranscriptOf(secondSegments)));
        Assert.Empty(nonRetaining.Segments);
        Assert.Equal(string.Empty, nonRetaining.BuildText());

        return true;
    }

    [Property(MaxTest = 150)]
    public bool BuildText_JoinsTheTrimmedTexts(string?[] texts)
    {
        SegmentResult[] segments = texts
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select((text, index) => new SegmentResult(
                TimeSpan.FromMilliseconds(index * 1000),
                TimeSpan.FromMilliseconds((index * 1000) + 500),
                text!,
                index))
            .ToArray();

        var merger = new TranscriptMerger();
        merger.Add(new AudioWindow(0, WindowLength), TranscriptOf(segments));

        string expected = string.Join(" ", segments.Select(segment => segment.Text.Trim())).Trim();
        Assert.Equal(expected, merger.BuildText());

        return true;
    }

    // --- fixtures -----------------------------------------------------------

    private static Transcript TranscriptOf(IEnumerable<SegmentResult> segments)
        => new() { Segments = segments.ToArray() };

    /// <summary>Ordered, non-overlapping segments, as a model returns them.</summary>
    private static SegmentResult[] BuildSegments(int[] seeds, string?[] texts)
    {
        int count = Math.Min(seeds.Length, texts.Length);
        var segments = new SegmentResult[count];
        long cursor = 0;

        for (int i = 0; i < count; i++)
        {
            int seed = seeds[i];
            long start = cursor + ((seed & 0x7F) % 100);
            long duration = 50 + (((seed >> 8) & 0x7F) % 500);
            long end = start + duration;

            segments[i] = new SegmentResult(
                TimeSpan.FromMilliseconds(start),
                TimeSpan.FromMilliseconds(end),
                texts[i] ?? string.Empty,
                i);

            cursor = end + (((seed >> 16) & 0x7F) % 100);
        }

        return segments;
    }

    private static List<MergedSegment> Reference(IEnumerable<SegmentResult> segments, long windowStartMs, long lastEndMs)
    {
        var kept = new List<MergedSegment>();

        foreach (SegmentResult segment in segments)
        {
            long start = (long)segment.Start.TotalMilliseconds + windowStartMs;
            long end = (long)segment.End.TotalMilliseconds + windowStartMs;

            if (start < lastEndMs - ToleranceMs)
            {
                continue;
            }

            lastEndMs = end;
            kept.Add(new MergedSegment(
                TimeSpan.FromMilliseconds(start),
                TimeSpan.FromMilliseconds(end),
                segment.Text,
                segment.SpeakerId));
        }

        return kept;
    }
}
