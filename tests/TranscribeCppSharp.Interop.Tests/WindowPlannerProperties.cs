using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.Audio;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Properties of the windowing math: what must hold for every accepted plan,
/// not only for the examples in <see cref="WindowPlannerTests"/>.
/// </summary>
/// <remarks>
/// Spec decisions (2026-12-12, see the local plan): windows are at most
/// <c>windowMs</c> long; the last one may be shorter but must still carry more
/// than the 1 s overlap when there is more than one; an absurdly large
/// <c>windowMs</c> is accepted and yields a single window (the multiplication
/// must stay in <see cref="long"/>); error messages are not part of the
/// contract, only success and failure are.
/// </remarks>
public class WindowPlannerProperties
{
    private const int SamplesPerMs = WindowPlanner.SampleRate / 1000; // 16

    [Property(MaxTest = 200)]
    public bool AcceptedPlan_CoversTheAudioWithoutStalling(int totalSeed, int windowSeed)
    {
        // Keep the plan small enough to run hundreds of cases per test run:
        // 1.001-30 s windows, at most four windows of audio.
        int windowMs = 1001 + ((windowSeed & 0x7FFFFFFF) % 29_000);
        int windowSamples = windowMs * SamplesPerMs;
        int total = 1 + ((totalSeed & 0x7FFFFFFF) % (windowSamples * 4));

        Assert.True(
            WindowPlanner.TryPlan(total, windowMs, out var windows, out string? error),
            $"a {windowMs}ms window over {total} samples should be accepted");
        Assert.Null(error);
        Assert.NotEmpty(windows);

        Assert.Equal(0, windows[0].OffsetSamples);

        AudioWindow last = windows[^1];
        Assert.Equal(total, last.OffsetSamples + last.LengthSamples);

        for (int i = 0; i < windows.Count; i++)
        {
            AudioWindow window = windows[i];
            Assert.True(window.LengthSamples > 0);
            Assert.True(window.LengthSamples <= windowSamples);
            Assert.Equal((long)window.OffsetSamples * 1000 / WindowPlanner.SampleRate, window.StartMs);

            if (i < windows.Count - 1)
            {
                // Every window except the tail is full, and the next one starts
                // later while still overlapping this one: no gap, no stall.
                Assert.Equal(windowSamples, window.LengthSamples);
                Assert.True(windows[i + 1].OffsetSamples > window.OffsetSamples);
                Assert.True(
                    windows[i + 1].OffsetSamples <= window.OffsetSamples + window.LengthSamples,
                    "the windows must overlap, not leave a gap");
            }
        }

        if (windows.Count > 1)
        {
            Assert.True(
                last.LengthSamples > WindowPlanner.OverlapSamples,
                "the tail must still carry more than the overlap");
        }

        return true;
    }

    [Property(MaxTest = 100)]
    public bool NonPositiveAudio_IsRejected(int totalSeed, int windowSeed)
    {
        if (totalSeed > 0)
        {
            return true; // only the rejected branch is under test here
        }

        int windowMs = 1001 + ((windowSeed & 0x7FFFFFFF) % 29_000);

        Assert.False(WindowPlanner.TryPlan(totalSeed, windowMs, out var windows, out string? error));
        Assert.Empty(windows);
        Assert.False(string.IsNullOrEmpty(error));

        return true;
    }

    [Property(MaxTest = 100)]
    public bool WindowsThatLeaveNoRoomForTheOverlap_AreRejected(int totalSeed, int windowSeed)
    {
        int total = 1 + ((totalSeed & 0x7FFFFFFF) % 1_000_000);
        int windowMs = (windowSeed & 0x7FFFFFFF) % (WindowPlanner.OverlapMs + 1); // 0..1000

        Assert.False(WindowPlanner.TryPlan(total, windowMs, out var windows, out string? error));
        Assert.Empty(windows);
        Assert.False(string.IsNullOrEmpty(error));

        return true;
    }

    [Property(MaxTest = 20)]
    public bool AHugeWindow_DoesNotOverflow(int totalSeed)
    {
        int total = 1 + ((totalSeed & 0x7FFFFFFF) % 1_000_000);

        // 2e9 * 16000 overflows a 32-bit multiplication; the planner casts to
        // long before scaling, so both values must still produce one window.
        foreach (int windowMs in new[] { 2_000_000_000, int.MaxValue })
        {
            Assert.True(WindowPlanner.TryPlan(total, windowMs, out var windows, out string? error));
            Assert.Null(error);
            AudioWindow window = Assert.Single(windows);
            Assert.Equal(0, window.OffsetSamples);
            Assert.Equal(total, window.LengthSamples);
            Assert.Equal(0, window.StartMs);
        }

        return true;
    }

    [Fact]
    public void AudioAtTheIntLimit_StillEndsExactlyAtTheTotal()
    {
        // Offset + length is computed in long; this would wrap if either side
        // were an int. The plan itself stays small (a 300 s window over ~37 h).
        Assert.True(WindowPlanner.TryPlan(int.MaxValue, 300_000, out var windows, out _));

        AudioWindow last = windows[^1];
        Assert.Equal(int.MaxValue, last.OffsetSamples + last.LengthSamples);
        Assert.True(last.OffsetSamples > 0);
    }
}
