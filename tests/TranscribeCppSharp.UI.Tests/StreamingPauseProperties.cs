using FsCheck;
using FsCheck.Fluent;
using TranscribeCppSharp.UI.Services;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// Properties of <see cref="PauseDetector"/>, the rule behind the streaming
/// Block pause setting: for arbitrary speech, background noise and pause
/// durations, a boundary is reported when speech resumes after the configured
/// pause, independent of how the audio is split into chunks.
/// </summary>
/// <remarks>
/// Driven through FsCheck's fluent API from xUnit v3 facts, because
/// FsCheck.Xunit depends on xUnit v2 packages this project cannot reference.
/// </remarks>
public class StreamingPauseProperties
{
    private const double Speech = 0.4;
    private const double Silence = 0.001;

    // Enough above the minimum speech duration (0.3 s) to count as speech in
    // one chunk, both to establish speech and to resume after a pause.
    private const int SpeechChunk = 4800;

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
                // 0.5..3.4 s in tenths.
                double pauseSeconds = 0.5 + (Math.Abs(rawPause) % 30) / 10.0;
                int[] chunks = rawChunks.Select(value => (Math.Abs(value) % 4800) + 1).ToArray();
                var detector = new PauseDetector(pauseSeconds);
                long target = (long)(pauseSeconds * 16000);

                Assert.False(detector.Add(Speech, SpeechChunk)); // speech established

                long silentSamples = 0;
                foreach (int samples in chunks)
                {
                    Assert.False(detector.Add(Silence, samples));
                    silentSamples += samples;
                }

                // Resume with a long speech chunk: a boundary is due only when
                // the accumulated silence reached the configured duration.
                Assert.Equal(silentSamples >= target, detector.Add(Speech, SpeechChunk));
                return true;
            }).Check(Config.QuickThrowOnFailure.WithMaxTest(500));
    }

    /// <summary>
    /// Background noise must not hide a pause: speech clearly above the
    /// ambient level, then a pause at the ambient level, then speech again,
    /// must report a boundary even when the ambient noise is well above the
    /// old fixed 0.04 floor.
    /// </summary>
    [Fact]
    public void APauseIsDetectedInStationaryOrFluctuatingBackgroundNoise()
    {
        Prop.ForAll<int, int, int>(
            (rawNoise, rawSpeech, rawPause) =>
            {
                double noise = 0.10 + (Math.Abs(rawNoise) % 200) / 1000.0;
                double speech = noise * (1.8 + (Math.Abs(rawSpeech) % 13) / 10.0);
                double pauseSeconds = 1.5 + (Math.Abs(rawPause) % 9) / 10.0;
                var random = new Lcg(unchecked(rawNoise ^ (rawSpeech << 1) ^ (rawPause << 2)));

                var detector = new PauseDetector(1.0);
                const int chunk = 800;

                // 0.5 s of ambient noise before anyone speaks.
                for (int i = 0; i < 10; i++)
                {
                    Assert.False(detector.Add(noise * random.Between(0.8, 1.2), chunk));
                }

                // 1.5 s of speech.
                for (int i = 0; i < 30; i++)
                {
                    Assert.False(detector.Add(speech * random.Between(0.85, 1.15), chunk));
                }

                // The pause: ambient noise only.
                int pauseChunks = (int)Math.Ceiling(pauseSeconds * 20);
                for (int i = 0; i < pauseChunks; i++)
                {
                    Assert.False(detector.Add(noise * random.Between(0.8, 1.2), chunk));
                }

                // Speech resumes: the boundary is due within the first 0.5 s
                // (the detector waits for sustained speech before reporting it).
                bool boundary = false;
                for (int i = 0; i < 10; i++)
                {
                    boundary |= detector.Add(speech * random.Between(0.85, 1.15), chunk);
                }

                Assert.True(boundary);
                return true;
            }).Check(Config.QuickThrowOnFailure.WithMaxTest(500));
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

                int[] parts = ScaleToTotal(rawChunks, 16000);
                var detector = new PauseDetector(1.0);
                Assert.False(detector.Add(Speech, SpeechChunk)); // speech was heard
                foreach (int part in parts)
                {
                    Assert.False(detector.Add(Silence, part));
                }

                Assert.True(detector.Add(Speech, SpeechChunk));
                return true;
            }).Check(Config.QuickThrowOnFailure.WithMaxTest(2000));
    }

    /// <summary>A zero or negative pause disables block splitting for any input.</summary>
    [Fact]
    public void ADisabledPauseNeverReportsABoundary()
    {
        Prop.ForAll<int[], int>(
            (rawChunks, rawPause) =>
            {
                double pauseSeconds = -(Math.Abs(rawPause) % 50) / 10.0;
                var detector = new PauseDetector(pauseSeconds);
                foreach (int samples in Normalize(rawChunks))
                {
                    double level = samples % 2 == 0 ? Speech : Silence;
                    Assert.False(detector.Add(level, samples));
                }

                return true;
            }).Check(Config.QuickThrowOnFailure.WithMaxTest(300));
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
        Assert.False(detector.Add(Speech, SpeechChunk));
        Assert.False(detector.Add(Silence, 5334));
        Assert.False(detector.Add(Silence, 5333));
        Assert.False(detector.Add(Silence, 5333));
        Assert.True(detector.Add(Speech, SpeechChunk));
    }

    private static int[] Normalize(int[] raw)
        => raw.Select(value => (Math.Abs(value) % 4800) + 1).ToArray();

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

    /// <summary>Small deterministic pseudo-random source, so FsCheck shrinks the inputs.</summary>
    private struct Lcg(int seed)
    {
        private int _state = seed;

        public double Between(double low, double high)
        {
            _state = unchecked((_state * 1103515245) + 12345);
            double unit = ((_state >> 8) & 0xFFFF) / 65535.0;
            return low + ((high - low) * unit);
        }
    }
}
