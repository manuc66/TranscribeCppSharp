using FsCheck;
using FsCheck.Fluent;
using TranscribeCppSharp.UI.Services;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// Properties of <see cref="PauseDetector"/>, the rule behind the streaming
/// Block pause setting: for arbitrary chunk sequences and pause durations, a
/// boundary is reported on exactly the chunks that the configured rule
/// describes, independent of how the audio is split into chunks.
/// </summary>
/// <remarks>
/// Driven through FsCheck's fluent API from xUnit v3 facts, because
/// FsCheck.Xunit depends on xUnit v2 packages this project cannot reference.
/// </remarks>
public class StreamingPauseProperties
{
    private const double Speech = 0.2;
    private const double Silence = 0.001;
    private const int SampleRate = 16000;

    /// <summary>Chunks are arbitrary ints normalised to 1..4800 samples.</summary>
    private static int[] Normalize(int[] raw)
        => raw.Select(value => (Math.Abs(value) % 4800) + 1).ToArray();

    /// <summary>
    /// The executable spec: track whether speech was heard and how many silent
    /// samples followed it; a boundary is due on a speech chunk exactly when at
    /// least pauseSeconds worth of silent samples accumulated before it.
    /// </summary>
    [Fact]
    public void ABoundaryIsReportedExactlyWhenSpeechResumesAfterTheConfiguredSilence()
    {
        Prop.ForAll<int[], int>(
            (rawChunks, rawPause) =>
            {
                // 0..2.9 s in tenths; 0 disables blocks.
                double pauseSeconds = (Math.Abs(rawPause) % 30) / 10.0;
                int[] chunks = Normalize(rawChunks);
                var detector = new PauseDetector(pauseSeconds);

                bool heardSpeech = false;
                long silentSamples = 0;
                foreach (int samples in chunks)
                {
                    bool speech = samples % 2 == 0;
                    bool expected = pauseSeconds > 0
                        && speech
                        && heardSpeech
                        && silentSamples >= pauseSeconds * SampleRate;

                    bool actual = detector.Add(speech ? Speech : Silence, samples);
                    Assert.Equal(expected, actual);

                    if (speech)
                    {
                        heardSpeech = true;
                        silentSamples = 0;
                    }
                    else if (heardSpeech)
                    {
                        silentSamples += samples;
                    }
                }

                return true;
            }).Check(Config.QuickThrowOnFailure.WithMaxTest(1000));
    }

    /// <summary>
    /// Any chunking of exactly the configured silence must count: the rule is
    /// about total time, not about how the capture loop happened to split it.
    /// </summary>
    [Fact]
    public void AnySplitOfExactlyTheConfiguredSilenceCountsAsAPause()
    {
        Prop.ForAll<int[]>(
            rawChunks =>
            {
                if (rawChunks.Length == 0)
                {
                    return true;
                }

                int[] parts = ScaleToTotal(rawChunks, SampleRate);
                var detector = new PauseDetector(1.0);
                Assert.False(detector.Add(Speech, 800)); // speech was heard
                foreach (int part in parts)
                {
                    Assert.False(detector.Add(Silence, part));
                }

                Assert.True(detector.Add(Speech, 800));
                return true;
            }).Check(Config.QuickThrowOnFailure.WithMaxTest(2000));
    }

    /// <summary>
    /// The counterexample the split property found: 5334 + 5333 + 5333 samples
    /// is exactly one second at 16 kHz, but summed as seconds the chunks give
    /// 0.9999999999999999 and used to miss the boundary.
    /// </summary>
    [Fact]
    public void AOneSecondSilenceSplitIntoThreeUnevenChunksCountsAsAPause()
    {
        var detector = new PauseDetector(1.0);
        Assert.False(detector.Add(Speech, 800));
        Assert.False(detector.Add(Silence, 5334));
        Assert.False(detector.Add(Silence, 5333));
        Assert.False(detector.Add(Silence, 5333));
        Assert.True(detector.Add(Speech, 800));
    }

    /// <summary>
    /// Splits <paramref name="total"/> proportionally to arbitrary weights,
    /// keeping every part at least one sample. The parts always sum to the
    /// total, so the generated silence is exactly the threshold length.
    /// </summary>
    private static int[] ScaleToTotal(int[] weights, int total)
    {
        int count = Math.Min(weights.Length, total);
        long weightSum = weights.Take(count).Sum(value => (long)(Math.Abs(value) % 10000) + 1);
        var parts = new int[count];
        int assigned = 0;
        for (int i = 0; i < count; i++)
        {
            long weight = (long)(Math.Abs(weights[i]) % 10000) + 1;
            double share = (double)weight / weightSum * (total - count);
            int extra = (int)share;
            parts[i] = 1 + extra;
            assigned += extra;
        }

        parts[0] += (total - count) - assigned;
        return parts;
    }

    /// <summary>A zero or negative pause disables block splitting for any input.</summary>
    [Fact]
    public void ADisabledPauseNeverReportsABoundary()
    {
        Prop.ForAll<int[], int>(
            (rawChunks, rawPause) =>
            {
                double pauseSeconds = -Math.Abs(rawPause) % 50 / 10.0;
                var detector = new PauseDetector(pauseSeconds);
                foreach (int samples in Normalize(rawChunks))
                {
                    bool speech = samples % 2 == 0;
                    Assert.False(detector.Add(speech ? Speech : Silence, samples));
                }

                return true;
            }).Check(Config.QuickThrowOnFailure.WithMaxTest(300));
    }
}
