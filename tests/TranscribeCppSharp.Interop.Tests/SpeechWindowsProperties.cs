using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.SharedSource;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Properties of the VAD-to-window planner. The examples in
/// <see cref="SpeechWindowsTests"/> pin the cases; these check the rules for
/// arbitrary intervals, padding and gaps.
/// </summary>
/// <remarks>
/// Spec (docs/cli.md and the planner's remarks): the minimum applies to the raw
/// speech before padding; padding is clamped to the file; intervals separated by
/// at most the merge gap become one; the result is sorted and split with the ASR
/// overlap; a window never leaves the file. No speech means no window.
/// </remarks>
public class SpeechWindowsProperties
{
    private const int Rate = WindowPlanner.SampleRate;
    private const int OverlapSamples = WindowPlanner.OverlapSamples;

    [Property(MaxTest = 100)]
    public bool Windows_AreSortedAndInsideTheFile(
        int totalSeed,
        int windowSeed,
        int paddingSeed,
        int gapSeed,
        int minSeed,
        int[] intervalSeeds)
    {
        long total = 1000 + ((totalSeed & 0x7FFFFFFF) % 30_000);
        int maxWindowMs = 1001 + ((windowSeed & 0x7FFFFFFF) % 4000);
        int paddingMs = (paddingSeed & 0x7FFFFFFF) % 500;
        int mergeGapMs = (gapSeed & 0x7FFFFFFF) % 2000;
        int minSpeechMs = (minSeed & 0x7FFFFFFF) % 500;

        SpeechInterval[] intervals = BuildIntervals(intervalSeeds, total);
        IReadOnlyList<AudioWindow> windows = SpeechWindows.Plan(
            intervals, total, maxWindowMs, paddingMs, mergeGapMs, minSpeechMs);

        long maxWindowSamples = (long)maxWindowMs * Rate / 1000;
        long previousOffset = -1;

        foreach (AudioWindow window in windows)
        {
            Assert.True(window.OffsetSamples >= 0);
            Assert.True(window.LengthSamples > 0);
            Assert.True(window.LengthSamples <= maxWindowSamples);
            Assert.True((long)window.OffsetSamples + window.LengthSamples <= total);
            Assert.True(
                window.OffsetSamples >= previousOffset,
                $"windows must be in file order; {window.OffsetSamples} followed {previousOffset}");
            previousOffset = window.OffsetSamples;
        }

        return true;
    }

    [Property(MaxTest = 60)]
    public bool EveryPaddedInterval_IsCoveredByAWindow(
        int totalSeed,
        int windowSeed,
        int paddingSeed,
        int gapSeed,
        int minSeed,
        int[] intervalSeeds)
    {
        // Small file: every sample is checked, not a sample of them.
        long total = 500 + ((totalSeed & 0x7FFFFFFF) % 4500);
        int maxWindowMs = 1001 + ((windowSeed & 0x7FFFFFFF) % 4000);
        int paddingMs = (paddingSeed & 0x7FFFFFFF) % 500;
        int mergeGapMs = (gapSeed & 0x7FFFFFFF) % 2000;
        int minSpeechMs = (minSeed & 0x7FFFFFFF) % 500;

        SpeechInterval[] intervals = BuildIntervals(intervalSeeds, total);
        IReadOnlyList<AudioWindow> windows = SpeechWindows.Plan(
            intervals, total, maxWindowMs, paddingMs, mergeGapMs, minSpeechMs);

        long padding = Math.Max(0, paddingMs) * (long)Rate / 1000;
        long minimum = Math.Max(0, minSpeechMs) * (long)Rate / 1000;

        foreach (SpeechInterval interval in intervals)
        {
            long rawStart = Math.Min(interval.StartSample, interval.EndSample);
            long rawEnd = Math.Max(interval.StartSample, interval.EndSample);
            if (rawEnd - rawStart < minimum)
            {
                continue; // dropped as noise, before padding
            }

            long start = Math.Max(0, rawStart - padding);
            long end = Math.Min(total, rawEnd + padding);
            if (end - start <= 0)
            {
                continue; // entirely outside the file
            }

            for (long sample = start; sample < end; sample++)
            {
                Assert.True(
                    IsCovered(windows, sample),
                    $"sample {sample} of a kept interval [{start},{end}) is not in any window");
            }
        }

        return true;
    }

    [Theory]
    [InlineData(3999, false)]
    [InlineData(4000, true)]
    public void MinimumSpeechBoundary_IsAppliedToTheRawInterval(int length, bool kept)
    {
        // 250 ms at 16 kHz is 4000 samples; padding is zero so it cannot rescue
        // a shorter interval.
        IReadOnlyList<AudioWindow> windows = SpeechWindows.Plan(
            [new SpeechInterval(1000, 1000 + length)],
            20_000,
            maxWindowMs: 5000,
            paddingMs: 0,
            mergeGapMs: 500,
            minSpeechMs: 250);

        Assert.Equal(kept, windows.Count > 0);
    }

    [Theory]
    [InlineData(8000, 1)] // exactly the 500 ms merge gap: merged
    [InlineData(8001, 2)] // one sample more: separate
    public void MergeGapBoundary_IsInclusive(int separation, int expectedWindows)
    {
        IReadOnlyList<AudioWindow> windows = SpeechWindows.Plan(
            [
                new SpeechInterval(1000, 2000),
                new SpeechInterval(2000 + separation, 3000 + separation),
            ],
            100_000,
            maxWindowMs: 5000,
            paddingMs: 0,
            mergeGapMs: 500,
            minSpeechMs: 0);

        Assert.Equal(expectedWindows, windows.Count);
    }

    [Fact]
    public void Padding_ClampsAtBothEndsOfTheFile()
    {
        IReadOnlyList<AudioWindow> windows = SpeechWindows.Plan(
            [new SpeechInterval(100, 1000)],
            totalSamples: 2000,
            maxWindowMs: 5000,
            paddingMs: 200, // 3200 samples, more than either edge
            mergeGapMs: 0,
            minSpeechMs: 0);

        AudioWindow window = Assert.Single(windows);
        Assert.Equal(0, window.OffsetSamples);
        Assert.Equal(2000, window.LengthSamples);
    }

    [Fact]
    public void ReversedIntervals_PlanTheSameAsNormalizedOnes()
    {
        var reversed = SpeechWindows.Plan(
            [new SpeechInterval(3 * Rate, Rate)],
            10 * Rate,
            maxWindowMs: 5000,
            paddingMs: 0,
            mergeGapMs: 0,
            minSpeechMs: 0);
        var normalized = SpeechWindows.Plan(
            [new SpeechInterval(Rate, 3 * Rate)],
            10 * Rate,
            maxWindowMs: 5000,
            paddingMs: 0,
            mergeGapMs: 0,
            minSpeechMs: 0);

        Assert.Equal(normalized, reversed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(-1)]
    public void AWindowThatCannotHoldTheOverlapIsRefused(int maxWindowMs)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SpeechWindows.Plan(
            [new SpeechInterval(0, Rate)],
            10 * Rate,
            maxWindowMs,
            paddingMs: 0,
            mergeGapMs: 0,
            minSpeechMs: 0));
    }

    // --- fixtures -----------------------------------------------------------

    private static SpeechInterval[] BuildIntervals(int[] seeds, long total)
    {
        int count = Math.Min(seeds.Length, 5);
        var intervals = new SpeechInterval[count];

        for (int i = 0; i < count; i++)
        {
            int seed = seeds[i];
            long start = ((seed & 0x7FFFFFFF) % (total + 2000)) - 1000;
            long length = ((seed >> 8) & 0x7FFF) % 3000;
            long end = start + length;

            intervals[i] = (seed & 1) == 0
                ? new SpeechInterval(start, end)
                : new SpeechInterval(end, start);
        }

        return intervals;
    }

    private static bool IsCovered(IReadOnlyList<AudioWindow> windows, long sample)
    {
        foreach (AudioWindow window in windows)
        {
            long start = window.OffsetSamples;
            if (sample >= start && sample < start + window.LengthSamples)
            {
                return true;
            }
        }

        return false;
    }
}
