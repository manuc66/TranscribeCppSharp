using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Streaming end-of-turn detection against the real SAVA weights
/// (Q8_0, ~28.5 MB, handy-computer/sava-gguf; fetched by
/// scripts/run-integration-tests.sh). SAVA streams 40 ms frames, returns a
/// speech probability per frame (lookahead 3), has TRANSCRIBE_ROLE_VAD as
/// well as TRANSCRIBE_ROLE_TURN, and its default threshold is 0.9.
/// </summary>
public class SavaTurnStreamingTests
{
    private static string SavaPath => Path.Combine(TestConfig.RepoRoot, "test-models", "sava-Q8_0.gguf");

    private static bool Ready => File.Exists(SavaPath) && File.Exists(TestConfig.AudioPath);

    private static float[] Pcm() => PcmExtensions.ReadWavToPcm(TestConfig.AudioPath);

    private static Model LoadSava()
        => Model.Load(SavaPath, p => p.WithBackend(BackendRequest.BackendCpu));

    [SkippableFact]
    public void SavaServesTurnAndVadRoles_StreamingInfo()
    {
        Skip.IfNot(Ready, "SAVA model or audio not present.");

        using var model = LoadSava();

        Assert.True(model.Roles.HasFlag(TranscribeRole.Turn));
        Assert.True(model.Roles.HasFlag(TranscribeRole.Vad));

        var info = model.GetTurnInfo();
        Assert.Equal(16000, info.SampleRate);
        Assert.Equal(640, info.FrameSamples);   // 40 ms @ 16 kHz
        Assert.Equal(0, info.MaxAudioMs);       // no limit
        Assert.True(info.HasSpeech);            // per-frame speech probs; no separate VAD needed
        Assert.Equal(0.9, info.Threshold, 3);   // SAVA default cut-off
    }

    [SkippableFact]
    public void ClipRun_OnSava_ReturnsPerFrameProbsAndSpeech()
    {
        Skip.IfNot(Ready, "SAVA model or audio not present.");

        using var model = LoadSava();
        using var turn = model.CreateTurnSession();

        var pcm = Pcm();
        var result = turn.Run(pcm);

        Assert.InRange(result.P, 0f, 1f);
        Assert.Equal(result.P >= model.GetTurnInfo().Threshold, result.Ended);
        Assert.NotEmpty(result.Probabilities);                 // streaming model also returns per-frame turn probs in run
        Assert.NotEmpty(result.SpeechProbabilities);           // has_speech
        Assert.Equal(0, result.FirstFrame);
        Assert.Equal(0, result.SpeechFirstFrame);
        Assert.All(result.Probabilities, p => Assert.InRange(p, 0f, 1f));
        Assert.All(result.SpeechProbabilities, p => Assert.InRange(p, 0f, 1f));
    }

    [SkippableFact]
    public void StreamingFeed_Flush_Reset_TrackFrames()
    {
        Skip.IfNot(Ready, "SAVA model or audio not present.");

        using var model = LoadSava();
        using var turn = model.CreateTurnSession();

        var pcm = Pcm();
        int chunk = 1600; // 100 ms
        int totalTurn = 0, totalSpeech = 0;

        for (int off = 0; off < pcm.Length; off += chunk)
        {
            int len = Math.Min(chunk, pcm.Length - off);
            turn.Feed(pcm.AsSpan(off, len));
            var r = turn.ReadResult();
            totalTurn += r.Probabilities.Count;
            totalSpeech += r.SpeechProbabilities.Count;
        }

        turn.Flush();
        var flushed = turn.ReadResult();
        totalTurn += flushed.Probabilities.Count;
        totalSpeech += flushed.SpeechProbabilities.Count;

        int frames = pcm.Length / model.GetTurnInfo().FrameSamples;
        // one turn prob per frame; every frame eventually speech-judged; flush drains lookahead
        Assert.Equal(frames, totalTurn);
        Assert.Equal(frames, totalSpeech);

        // Reset restarts at frame 0
        turn.Reset();
        turn.Feed(pcm.AsSpan(0, chunk));
        Assert.Equal(0, turn.ReadResult().FirstFrame);
    }

    [SkippableFact]
    public void FeedBatch_MatchesFeedingEachSessionIndividually()
    {
        Skip.IfNot(Ready, "SAVA model or audio not present.");

        using var model = LoadSava();
        var slice = Pcm().AsSpan(0, 1600).ToArray();

        using var a = model.CreateTurnSession();
        using var b = model.CreateTurnSession();
        using var aRef = model.CreateTurnSession();
        using var bRef = model.CreateTurnSession();

        // reference: feed each individually
        aRef.Feed(slice);
        bRef.Feed(slice);
        var aRefR = aRef.ReadResult();
        var bRefR = bRef.ReadResult();

        // batch
        TurnSession.FeedBatch(
            new[] { a, b },
            new[] { slice, slice },
            new[] { slice.Length, slice.Length });
        var aBatch = a.ReadResult();
        var bBatch = b.ReadResult();

        Assert.Equal(aRefR.Probabilities, aBatch.Probabilities);
        Assert.Equal(aRefR.SpeechProbabilities, aBatch.SpeechProbabilities);
        Assert.Equal(aRefR.P, aBatch.P);
        Assert.Equal(bRefR.Probabilities, bBatch.Probabilities);
        Assert.Equal(bRefR.SpeechProbabilities, bBatch.SpeechProbabilities);
        Assert.Equal(bRefR.P, bBatch.P);
    }

    [SkippableFact]
    public void FeedBatch_RejectsDistinctSessionViolation()
    {
        Skip.IfNot(Ready, "SAVA model or audio not present.");

        using var model = LoadSava();
        using var a = model.CreateTurnSession();
        var slice = Pcm().AsSpan(0, 1600).ToArray();

        // repeated session -> invalid; streams unchanged
        Assert.Throws<ArgumentException>(() => TurnSession.FeedBatch(
            new[] { a, a },
            new[] { slice, slice },
            new[] { slice.Length, slice.Length }));
    }
}
