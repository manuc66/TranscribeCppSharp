namespace TranscribeCppSharp.Voiceprint.Tests;

using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using TranscribeCppSharp.Voiceprint;
using Xunit;

public sealed class ReDimNet2SpeakerEmbedderTests
{
    [Fact]
    public void FrontendMatchesOfficialReferenceValues()
    {
        float[] pcm = Tone();

        float[] features = ReDimNet2MelFrontend.ComputeMel(pcm);

        Assert.Equal(72 * 96, features.Length);
        Assert.Equal(1.6733930f, features[0 * 96 + 0], precision: 2);
        Assert.Equal(0.2173693f, features[10 * 96 + 20], precision: 2);
        Assert.Equal(0.2082353f, features[35 * 96 + 50], precision: 2);
        Assert.Equal(-1.3011138f, features[20 * 96 + 10], precision: 2);
        Assert.Equal(-0.5469856f, features[71 * 96 + 95], precision: 2);
    }

    [Fact]
    public void FrontendAlignsTimeAndAppliesTemporalCmn()
    {
        float[] tone = Tone();
        var pcm = new float[16_160];
        Array.Copy(tone, pcm, tone.Length);
        float[] features = ReDimNet2MelFrontend.ComputeMel(pcm);
        const int frames = 100;

        Assert.Equal(72 * frames, features.Length);
        for (int mel = 0; mel < 72; mel++)
        {
            double sum = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                float value = features[(mel * frames) + frame];
                Assert.True(float.IsFinite(value));
                sum += value;
            }

            Assert.Equal(0, sum, precision: 4);
        }
    }

    [Fact]
    public void FrontendRejectsInvalidDurationAndSamples()
    {
        Assert.Throws<ArgumentException>(() => ReDimNet2MelFrontend.ComputeMel(new float[15_999]));
        Assert.Throws<ArgumentException>(() => ReDimNet2MelFrontend.ComputeMel(new float[480_001]));
        float[] nonFinite = Tone();
        nonFinite[100] = float.NaN;
        Assert.Throws<ArgumentException>(() => ReDimNet2MelFrontend.ComputeMel(nonFinite));
    }

    [Fact]
    public void ModelHashMismatchIsRejectedBeforeInference()
    {
        string path = Path.Combine(Path.GetTempPath(), $"redimnet-invalid-{Guid.NewGuid():N}.onnx");
        File.WriteAllText(path, "not an onnx model");

        try
        {
            Assert.Throws<ArgumentException>(() => new ReDimNet2SpeakerEmbedder(path, "redimnet2-b6-test", modelSha256: new string('0', 64)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [ReDimNet2Fact]
    public async Task RealModelProducesFiniteUnitNormEmbedding()
    {
        string modelPath = RequiredEnvironment("TRANSCRIBE_REDIMNET_MODEL");
        using var embedder = new ReDimNet2SpeakerEmbedder(modelPath, "redimnet2-b6-test", numThreads: 1);

        float[] embedding = await embedder.EmbedAsync(Tone());

        Assert.Equal(16_000, embedder.SampleRate);
        Assert.Equal(192, embedder.Dimension);
        Assert.Equal(192, embedding.Length);
        double norm = 0;
        foreach (float value in embedding)
        {
            Assert.True(float.IsFinite(value));
            norm += value * value;
        }

        Assert.Equal(1, Math.Sqrt(norm), precision: 4);
    }

    [BothBackendsFact]
    public async Task BothBackendsCanShareOneNativeRuntime()
    {
        string sherpaModel = RequiredEnvironment("TRANSCRIBE_SHERPA_MODEL");
        string redimNetModel = RequiredEnvironment("TRANSCRIBE_REDIMNET_MODEL");
        using var sherpa = new SherpaOnnxSpeakerEmbedder(sherpaModel, "sherpa-test", numThreads: 1);
        using var redimNet = new ReDimNet2SpeakerEmbedder(redimNetModel, "redimnet-test", numThreads: 1);

        float[] sherpaEmbedding = await sherpa.EmbedAsync(Tone());
        float[] redimNetEmbedding = await redimNet.EmbedAsync(Tone());

        Assert.Equal(256, sherpaEmbedding.Length);
        Assert.Equal(192, redimNetEmbedding.Length);
    }

    [Fact]
    public void FrontendIsInvariantToGainSignAndConstantOffset()
    {
        float[] pcm = Tone();
        float[] baseline = ReDimNet2MelFrontend.ComputeMel(pcm);
        float[] scaled = ReDimNet2MelFrontend.ComputeMel(pcm.Select(value => value * 0.25f).ToArray());
        float[] negated = ReDimNet2MelFrontend.ComputeMel(pcm.Select(value => -value).ToArray());
        float[] offset = ReDimNet2MelFrontend.ComputeMel(pcm.Select(value => value + 0.1f).ToArray());

        // The frontend normalizes the waveform and subtracts the temporal mean
        // per Mel bin, so a positive gain, a sign flip and a DC offset must not
        // change the features beyond float rounding.
        AssertClose(baseline, scaled, 1e-3);
        AssertClose(baseline, negated, 1e-3);
        AssertClose(baseline, offset, 1e-3);
    }

    [ReDimNet2Fact]
    [Trait("Category", "Stress")]
    public async Task RepeatedLoadInferDisposeDoesNotGrowHandles()
    {
        string modelPath = RequiredEnvironment("TRANSCRIBE_REDIMNET_MODEL");
        int before = HandleCount();

        for (int i = 0; i < 20; i++)
        {
            using var embedder = new ReDimNet2SpeakerEmbedder(modelPath, "redimnet2-b6-test", numThreads: 1);
            _ = await embedder.EmbedAsync(Tone());
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int after = HandleCount();
        if (before >= 0 && after >= 0)
        {
            Assert.True(after <= before + 32, $"handle count grew from {before} to {after}");
        }
    }

    private static int HandleCount()
    {
        if (OperatingSystem.IsWindows())
        {
            return Process.GetCurrentProcess().HandleCount;
        }

        return OperatingSystem.IsLinux() && Directory.Exists("/proc/self/fd")
            ? Directory.GetFiles("/proc/self/fd").Length
            : -1;
    }

    private static void AssertClose(float[] expected, float[] actual, double tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(
                Math.Abs(expected[i] - actual[i]) <= tolerance,
                $"feature {i} differs: {expected[i]} vs {actual[i]}");
        }
    }

    private static float[] Tone()
    {
        var samples = new float[16_000];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (0.2f * MathF.Sin((2 * MathF.PI * 440 * i) / 16_000))
                + (0.1f * MathF.Sin((2 * MathF.PI * 997 * i) / 16_000))
                + (0.03f * MathF.Sin((2 * MathF.PI * 2111 * i) / 16_000));
        }

        return samples;
    }

    private static string RequiredEnvironment(string name)
        => Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"{name} is required.");

    private sealed class ReDimNet2FactAttribute : FactAttribute
    {
        public ReDimNet2FactAttribute()
        {
            string? modelPath = Environment.GetEnvironmentVariable("TRANSCRIBE_REDIMNET_MODEL");
            if (!File.Exists(modelPath))
            {
                Skip = "Set TRANSCRIBE_REDIMNET_MODEL to a dynamic ReDimNet2-B6 ONNX model to run the real-model test.";
            }
        }
    }

    private sealed class BothBackendsFactAttribute : FactAttribute
    {
        public BothBackendsFactAttribute()
        {
            if (!File.Exists(Environment.GetEnvironmentVariable("TRANSCRIBE_SHERPA_MODEL"))
                || !File.Exists(Environment.GetEnvironmentVariable("TRANSCRIBE_REDIMNET_MODEL")))
            {
                Skip = "Set TRANSCRIBE_SHERPA_MODEL and TRANSCRIBE_REDIMNET_MODEL to run the native-runtime coexistence test.";
            }
        }
    }
}
