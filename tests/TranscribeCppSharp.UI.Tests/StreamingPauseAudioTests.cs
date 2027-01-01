using TranscribeCppSharp;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.UI.Services;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// Runs the streaming pause detection on real speech audio, not synthetic
/// levels: excerpts of <c>test-audio/jfk.wav</c> (public-domain JFK speech from
/// the whisper.cpp samples) are joined with known silences, optionally under a
/// synthetic noise bed, and the detected block boundaries are compared with
/// where the silence ends.
/// </summary>
/// <remarks>
/// The level-based fallback is exercised on clean speech (fixture, chunk sizes,
/// natural pauses); the noisy fixtures use the Silero VAD tracker that the app
/// uses when the VAD model is available. Set <c>TRANSCRIBE_PAUSE_AUDIO</c> to
/// any recording decodable by the wrapper (for example a public-domain LibriVox
/// or CC0 Commons file) to run the same fixture on another voice; the VAD tests
/// need <c>test-models/silero-vad-v6.2-F32.gguf</c> and skip without it. The
/// fixture is built in memory, so no generated audio is committed. Skipped when
/// the speech file is missing, as with the other tests that use
/// <c>test-audio</c>.
/// </remarks>
public class StreamingPauseAudioTests
{
    private const int SampleRate = 16000;

    // One 50 ms capture chunk.
    private const int ChunkSamples = 800;

    private static readonly string SpeechPath = ResolveSpeechPath();

    private static string ResolveSpeechPath()
    {
        string? overridePath = Environment.GetEnvironmentVariable("TRANSCRIBE_PAUSE_AUDIO");
        if (!string.IsNullOrEmpty(overridePath))
        {
            return overridePath;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TranscribeCppSharp.slnx")))
            {
                return Path.Combine(dir.FullName, "test-audio", "jfk.wav");
            }

            dir = dir.Parent;
        }

        return Path.Combine(AppContext.BaseDirectory, "jfk.wav");
    }

    [Fact]
    public void DetectedBoundariesLandAtTheConfiguredSilencesInRealSpeech()
    {
        if (!File.Exists(SpeechPath))
        {
            Assert.Skip($"test audio missing ({SpeechPath})");
        }

        Fixture fixture = FixtureFactory.Build(SpeechPath);

        AssertBoundaries(Detect(fixture.Pcm, pauseSeconds: 1.0), fixture.ExpectedAtOneSecond);
        AssertBoundaries(Detect(fixture.Pcm, pauseSeconds: 2.0), fixture.ExpectedAtTwoSeconds);
        AssertEmpty(Detect(fixture.Pcm, pauseSeconds: 0));
    }

    [Fact]
    public void VadBoundariesSurviveStationaryAndFluctuatingBackgroundNoise()
    {
        if (!File.Exists(SpeechPath))
        {
            Assert.Skip($"test audio missing ({SpeechPath})");
        }

        string vadModel = VadModelPath();
        if (!File.Exists(vadModel))
        {
            Assert.Skip($"VAD model missing ({vadModel}); run scripts/run-integration-tests.sh");
        }

        Fixture clean = FixtureFactory.Build(SpeechPath);
        Fixture stationary = FixtureFactory.WithNoise(clean, seed: 42, fluctuate: false);
        Fixture fluctuating = FixtureFactory.WithNoise(clean, seed: 7, fluctuate: true);

        AssertBoundaries(DetectWithVad(vadModel, stationary.Pcm, pauseSeconds: 1.0), clean.ExpectedAtOneSecond, earliestOffset: 0);
        AssertBoundaries(DetectWithVad(vadModel, fluctuating.Pcm, pauseSeconds: 1.0), clean.ExpectedAtOneSecond, earliestOffset: 0);
        AssertEmpty(DetectWithVad(vadModel, stationary.Pcm, pauseSeconds: 0));
    }

    [Fact]
    public void VadFindsTheNaturalPausesInJfkWithAndWithoutNoise()
    {
        if (!File.Exists(SpeechPath))
        {
            Assert.Skip($"test audio missing ({SpeechPath})");
        }

        if (Environment.GetEnvironmentVariable("TRANSCRIBE_PAUSE_AUDIO") is not null)
        {
            Assert.Skip("natural pause positions are pinned for test-audio/jfk.wav only");
        }

        string vadModel = VadModelPath();
        if (!File.Exists(vadModel))
        {
            Assert.Skip($"VAD model missing ({vadModel}); run scripts/run-integration-tests.sh");
        }

        float[] speech = AudioLoader.Load(SpeechPath);
        Fixture clean = FixtureFactory.Build(SpeechPath);
        float[] noisy = AddNoiseBed(speech, clean.SpeechDisplay * 0.45, seed: 42, fluctuate: false);

        foreach (float[] pcm in new[] { speech, noisy })
        {
            List<double> detected = DetectWithVad(vadModel, pcm, pauseSeconds: 1.0);
            Assert.Equal(2, detected.Count);
            Assert.InRange(detected[0], 3.1, 3.7);
            Assert.InRange(detected[1], 5.2, 5.8);
            AssertEmpty(DetectWithVad(vadModel, pcm, pauseSeconds: 2.0));
        }
    }

    [Fact]
    public void ChunkSizeDoesNotChangeWhereTheBlocksStart()
    {
        if (!File.Exists(SpeechPath))
        {
            Assert.Skip($"test audio missing ({SpeechPath})");
        }

        Fixture fixture = FixtureFactory.Build(SpeechPath);
        foreach (int chunk in new[] { 160, 800, 1600 })
        {
            AssertBoundaries(Detect(fixture.Pcm, pauseSeconds: 1.0, chunk), fixture.ExpectedAtOneSecond);
        }
    }

    /// <summary>
    /// jfk.wav is not one uninterrupted speech: it has two natural pauses of
    /// about 1.1 s (roughly 2.1-3.2 s and 4.25-5.3 s, around -40 dBFS). With
    /// Block pause = 1 s both are detected, about 0.35 s into the resumed
    /// speech; with 2 s neither is.
    /// </summary>
    [Fact]
    public void NaturalPausesInTheJfkRecordingAreDetected()
    {
        if (!File.Exists(SpeechPath))
        {
            Assert.Skip($"test audio missing ({SpeechPath})");
        }

        if (Environment.GetEnvironmentVariable("TRANSCRIBE_PAUSE_AUDIO") is not null)
        {
            Assert.Skip("natural pause positions are pinned for test-audio/jfk.wav only");
        }

        float[] speech = AudioLoader.Load(SpeechPath);
        List<double> detected = Detect(speech, pauseSeconds: 1.0);

        Assert.Equal(2, detected.Count);
        Assert.InRange(detected[0], 3.35, 3.75);
        Assert.InRange(detected[1], 5.45, 5.85);
        AssertEmpty(Detect(speech, pauseSeconds: 2.0));
    }

    private sealed record Fixture(
        float[] Pcm,
        double[] ExpectedAtOneSecond,
        double[] ExpectedAtTwoSeconds,
        double SpeechDisplay);

    /// <summary>
    /// Four 1.5 s excerpts of the speech separated by 1.5 s, 0.5 s and 2.5 s of
    /// silence. With Block pause = 1 s the 0.5 s gap must not split (short
    /// enough to leave room for quiet speech edges around the gap); the other
    /// two must, during the resumed speech.
    /// </summary>
    private static class FixtureFactory
    {
        private const double ExcerptSeconds = 1.5;

        public static Fixture Build(string path)
        {
            float[] speech = AudioLoader.Load(path);
            double[] starts = SelectSpeechStarts(speech, count: 4, ExcerptSeconds);
            float[] first = Excerpt(speech, starts[0]);
            float[] second = Excerpt(speech, starts[1]);
            float[] third = Excerpt(speech, starts[2]);
            float[] fourth = Excerpt(speech, starts[3]);

            var parts = new List<(float[] Samples, bool IsSpeech)>();
            parts.Add((first, true));
            parts.Add((Gap(1.5), false));
            parts.Add((second, true));
            parts.Add((Gap(0.5), false));
            parts.Add((third, true));
            parts.Add((Gap(2.5), false));
            parts.Add((fourth, true));

            var pcm = new List<float>();
            double speechRmsSum = 0;
            int speechSamples = 0;
            double cursor = 0;
            var atOneSecond = new List<double>();
            var atTwoSeconds = new List<double>();
            double[] gapsBefore = [1.5, 0.5, 2.5];
            int gapIndex = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                (float[] samples, bool isSpeech) = parts[i];
                if (isSpeech)
                {
                    foreach (float sample in samples)
                    {
                        speechRmsSum += (double)sample * sample;
                    }

                    speechSamples += samples.Length;
                }
                else
                {
                    double gap = gapsBefore[gapIndex++];
                    double speechStart = cursor + gap;
                    // Detected ~0.3 s into the resumed speech; allow one chunk.
                    if (gap >= 1.0)
                    {
                        atOneSecond.Add(speechStart);
                    }

                    if (gap >= 2.0)
                    {
                        atTwoSeconds.Add(speechStart);
                    }
                }

                pcm.AddRange(samples);
                cursor += samples.Length / (double)SampleRate;
            }

            double speechDisplay = Math.Sqrt(Math.Sqrt(speechRmsSum / speechSamples));
            return new Fixture([.. pcm], [.. atOneSecond], [.. atTwoSeconds], speechDisplay);
        }

        /// <summary>
        /// Adds a noise bed whose display level is 45% of the speech's, so the
        /// speech stays above the 1.5x adaptive threshold while the old fixed
        /// 0.04 floor would have been swamped by it.
        /// </summary>
        public static Fixture WithNoise(Fixture clean, int seed, bool fluctuate)
        {
            double noiseDisplay = clean.SpeechDisplay * 0.45;
            double noiseRms = noiseDisplay * noiseDisplay;
            float amplitude = (float)(noiseRms * Math.Sqrt(3));
            var pcm = new float[clean.Pcm.Length];
            var random = new Lcg(seed);
            float factor = 1;
            for (int i = 0; i < pcm.Length; i++)
            {
                if (i % ChunkSamples == 0)
                {
                    factor = fluctuate ? (float)random.Between(0.8, 1.2) : 1f;
                }

                float noise = (float)((random.NextUnit() * 2.0) - 1.0) * amplitude * factor;
                pcm[i] = clean.Pcm[i] + noise;
            }

            return clean with { Pcm = pcm };
        }

        /// <summary>
        /// Picks non-overlapping windows with the most energy in the recording,
        /// so the fixture works for any speech file (not only one with known
        /// timestamps): a quiet passage would otherwise make the "speech"
        /// excerpt a pause of its own.
        /// </summary>
        private static double[] SelectSpeechStarts(float[] speech, int count, double seconds)
        {
            int window = (int)(seconds * SampleRate);
            if (speech.Length < window * count)
            {
                throw new InvalidOperationException(
                    $"{SpeechPath} is too short for {count} excerpts of {seconds} s");
            }

            const double StepSeconds = 0.1;
            var candidates = new List<(int Start, double Energy)>();
            for (int start = 0; start + window <= speech.Length; start += (int)(StepSeconds * SampleRate))
            {
                double sum = 0;
                ReadOnlySpan<float> slice = speech.AsSpan(start, window);
                foreach (float sample in slice)
                {
                    sum += (double)sample * sample;
                }

                candidates.Add((start, sum / window));
            }

            var chosen = new List<int>();
            int minGap = (int)(0.5 * SampleRate);
            foreach ((int start, _) in candidates.OrderByDescending(candidate => candidate.Energy))
            {
                if (chosen.All(other => Math.Abs(other - start) >= window + minGap))
                {
                    chosen.Add(start);
                    if (chosen.Count == count)
                    {
                        break;
                    }
                }
            }

            chosen.Sort();
            return chosen.Select(start => start / (double)SampleRate).ToArray();
        }

        private static float[] Excerpt(float[] speech, double startSeconds)
        {
            int start = (int)Math.Round(startSeconds * SampleRate);
            int count = Math.Min((int)(ExcerptSeconds * SampleRate), speech.Length - start);
            return speech.AsSpan(start, count).ToArray();
        }

        private static float[] Gap(double seconds)
            => new float[(int)(seconds * SampleRate)];
    }

    private static List<double> Detect(float[] pcm, double pauseSeconds, int chunkSamples = ChunkSamples)
    {
        var detector = new PauseDetector(pauseSeconds);
        var boundaries = new List<double>();
        for (int offset = 0; offset < pcm.Length; offset += chunkSamples)
        {
            int count = Math.Min(chunkSamples, pcm.Length - offset);
            ReadOnlySpan<float> chunk = pcm.AsSpan(offset, count);
            double level = TranscriptionService.InputLevel(chunk);
            if (detector.Add(level, count))
            {
                boundaries.Add((offset + count) / (double)SampleRate);
            }
        }

        return boundaries;
    }

    private static List<double> DetectWithVad(string vadModelPath, float[] pcm, double pauseSeconds)
    {
        using Model model = Model.Load(vadModelPath, p => p.WithBackend(BackendRequest.BackendCpu));
        VadSession.VadInfo info = model.GetVadInfo();
        using VadSession vad = model.CreateVadSession();
        var tracker = new VadPauseTracker(pauseSeconds, info.SampleRate, info.FrameSamples);
        var boundaries = new List<double>();
        long samplesCovered = 0;
        for (int offset = 0; offset < pcm.Length; offset += ChunkSamples)
        {
            int count = Math.Min(ChunkSamples, pcm.Length - offset);
            vad.Feed(pcm.AsSpan(offset, count));
            foreach (float probability in vad.ReadResult().Probabilities)
            {
                samplesCovered += info.FrameSamples;
                if (tracker.Add(probability))
                {
                    boundaries.Add(samplesCovered / (double)info.SampleRate);
                }
            }
        }

        return boundaries;
    }

    private static string VadModelPath()
        => Path.Combine(RepoRoot(), "test-models", "silero-vad-v6.2-F32.gguf");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TranscribeCppSharp.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return AppContext.BaseDirectory;
    }

    private static float[] AddNoiseBed(float[] pcm, double noiseDisplay, int seed, bool fluctuate)
    {
        double noiseRms = noiseDisplay * noiseDisplay;
        float amplitude = (float)(noiseRms * Math.Sqrt(3));
        var noisy = new float[pcm.Length];
        var random = new Lcg(seed);
        float factor = 1;
        for (int i = 0; i < pcm.Length; i++)
        {
            if (i % ChunkSamples == 0)
            {
                factor = fluctuate ? (float)random.Between(0.8, 1.2) : 1f;
            }

            noisy[i] = pcm[i] + ((float)((random.NextUnit() * 2.0) - 1.0) * amplitude * factor);
        }

        return noisy;
    }

    private static void AssertBoundaries(
        List<double> detected,
        double[] speechStarts,
        double earliestOffset = 0.2,
        double latestOffset = 0.6)
    {
        Assert.True(
            speechStarts.Length == detected.Count,
            $"expected boundaries at [{string.Join(", ", speechStarts)}], "
            + $"detected [{string.Join(", ", detected.Select(value => value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))}]");
        for (int i = 0; i < speechStarts.Length; i++)
        {
            // The level detector reports after 0.3 s of sustained resumed
            // speech; the VAD reports at the resuming frame (pass earliest 0).
            Assert.InRange(detected[i], speechStarts[i] + earliestOffset, speechStarts[i] + latestOffset);
        }
    }

    private static void AssertEmpty(List<double> detected)
        => Assert.Empty(detected);

    private struct Lcg(int seed)
    {
        private int _state = seed;

        public double NextUnit()
        {
            _state = unchecked((_state * 1103515245) + 12345);
            return ((_state >> 8) & 0xFFFF) / 65535.0;
        }

        public double Between(double low, double high)
            => low + ((high - low) * NextUnit());
    }
}
