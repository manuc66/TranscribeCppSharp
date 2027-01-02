using TranscribeCppSharp.Dictation.Vad;
using TranscribeCppSharp.Interop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>
/// Real Silero VAD integration for the streaming endpoint detector. Skipped
/// when the pinned VAD model or the test WAV is absent (the integration script
/// downloads both before CI runs).
/// </summary>
public class SileroVadEndpointDetectorIntegrationTests
{
    [SkippableFact]
    public void SpeechThenAppendedSilenceRaisesStartedAndEnded()
    {
        string? root = FindRepoRoot();
        Skip.IfNot(root is not null, "Repository test assets not found.");

        string modelPath = Path.Combine(root!, "test-models", "silero-vad-v6.2-F32.gguf");
        string wavPath = Path.Combine(root!, "test-audio", "jfk.wav");
        Skip.IfNot(File.Exists(modelPath), "Silero VAD model not present.");
        Skip.IfNot(File.Exists(wavPath), "jfk.wav not present.");

        Backends.InitDefault();
        using Model vadModel = Model.Load(modelPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using VadSession session = vadModel.CreateVadSession();
        VadSession.VadInfo info = vadModel.GetVadInfo();
        var detector = new SileroVadEndpointDetector(
            session,
            info.FrameSamples,
            info.SampleRate,
            new VadEndpointOptions(MinSpeechMs: 100, MinSilenceMs: 300, HangoverMs: 0));

        float[] pcm = PcmExtensions.ReadWavToPcm(wavPath);
        int chunkSamples = info.SampleRate / 10; // 100 ms chunks, like the capture loop

        bool started = false;
        bool ended = false;
        for (int offset = 0; offset < pcm.Length; offset += chunkSamples)
        {
            int count = Math.Min(chunkSamples, pcm.Length - offset);
            VadEndpointUpdate update = detector.Observe(pcm.AsSpan(offset, count));
            started |= update.SpeechStarted;
            ended |= update.SpeechEnded;
        }

        // Append 1.5 s of silence to force the trailing-silence endpoint.
        float[] silence = new float[info.SampleRate * 3 / 2];
        for (int offset = 0; offset < silence.Length; offset += chunkSamples)
        {
            int count = Math.Min(chunkSamples, silence.Length - offset);
            VadEndpointUpdate update = detector.Observe(silence.AsSpan(offset, count));
            started |= update.SpeechStarted;
            ended |= update.SpeechEnded;
        }

        Assert.True(started, "Silero did not report a speech start on jfk.wav");
        Assert.True(ended, "The appended silence did not produce a VAD endpoint");
    }

    private static string? FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "test-models"))
                && Directory.Exists(Path.Combine(directory.FullName, "test-audio")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
