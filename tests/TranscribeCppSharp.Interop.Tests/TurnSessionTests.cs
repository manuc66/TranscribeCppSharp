using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// End-of-turn detection against the real Smart Turn v3.2 weights
/// (Q8_0, ~10.6 MB, handy-computer/smart-turn-v3.2-gguf; fetched by
/// scripts/run-integration-tests.sh). The model serves TRANSCRIBE_ROLE_TURN,
/// so every path through <see cref="TurnSession"/> runs against the real
/// native library, not a stub. NOT speaker identification.
/// </summary>
public class TurnSessionTests
{
    private static string TurnPath => Path.Combine(TestConfig.RepoRoot, "test-models", "smart-turn-v3.2-Q8_0.gguf");

    private static string AskOnlyPath => Path.Combine(TestConfig.RepoRoot, "test-models", "ggml-tiny.bin");

    private static bool Ready => File.Exists(TurnPath) && File.Exists(TestConfig.AudioPath);

    private static float[] Pcm() => PcmExtensions.ReadWavToPcm(TestConfig.AudioPath);

    private static Model LoadTurn()
        => Model.Load(TurnPath, p => p.WithBackend(BackendRequest.BackendCpu));

    [SkippableFact]
    public void TheModelServesTheTurnRole_AndReportsItsInfo()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();

        Assert.True(model.Roles.HasFlag(TranscribeRole.Turn));
        Assert.False(model.Roles.HasFlag(TranscribeRole.Asr));

        var info = model.GetTurnInfo();
        Assert.Equal(16000, info.SampleRate);
        Assert.Equal(8000, info.MaxAudioMs);   // Smart Turn v3.2 scores the last 8 s
        Assert.Equal(0, info.FrameSamples);    // not streaming
        Assert.False(info.HasSpeech);          // no per-frame speech probs
        Assert.Equal(0.5, info.Threshold, 3);  // recommended cut-off
    }

    [SkippableFact]
    public void SessionInfo_MatchesModelInfo()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();

        Assert.Equal(model.GetTurnInfo(), turn.GetInfo());
    }

    [SkippableFact]
    public void Run_OnRealSpeech_ReturnsAProbabilityAndConsistentEnded()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();
        var threshold = model.GetTurnInfo().Threshold;

        var result = turn.Run(Pcm());

        Assert.False(float.IsNaN(result.P));
        Assert.InRange(result.P, 0f, 1f);
        // ended is exactly "p reached the threshold"
        Assert.Equal(result.P >= threshold, result.Ended);
        // real speech clip ending in a full stop -> turn ended
        Assert.True(result.Ended, $"expected turn ended; P={result.P}");
        // Smart Turn v3.2 is clip-only, no per-frame streaming output
        Assert.Empty(result.Probabilities);
        Assert.Equal(0, result.FirstFrame);
        Assert.Empty(result.SpeechProbabilities);
        Assert.Equal(0, result.SpeechFirstFrame);

        // same session, second run is independent
        var again = turn.Run(Pcm());
        Assert.Equal(result.P, again.P, 4);
    }

    [SkippableFact]
    public void Run_Threshold_IsHonoured()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();

        var pcm = Pcm();
        var baseP = turn.Run(pcm).P;

        // threshold above p -> not ended; threshold below p -> ended
        Assert.False(turn.Run(pcm, p => p.WithThreshold(1.0)).Ended);
        Assert.True(turn.Run(pcm, p => p.WithThreshold(0.0)).Ended);
        // negative uses the model default
        Assert.Equal(baseP >= model.GetTurnInfo().Threshold, turn.Run(pcm, p => p.WithThreshold(-1)).Ended);
    }

    [SkippableFact]
    public void Timings_AreReported()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();
        _ = turn.Run(Pcm());

        var t = turn.GetTimings();
        Assert.NotNull(t);
        Assert.True(t!.LoadMs >= 0f);
        Assert.True(t.MelMs >= 0f);
        Assert.True(t.EncodeMs >= 0f);
        Assert.Equal(0f, t.DecodeMs);  // Smart Turn: decode_ms = 0
    }

    [SkippableFact]
    public void NonStreamingModel_Feed_ThrowsNotImplemented()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();

        var ex = Assert.Throws<TranscribeException>(() => turn.Feed(Pcm()));
        Assert.Equal(Status.ErrNotImplemented, ex.StatusCode);
    }

    [SkippableFact]
    public void CreateTurnSession_OnNonTurnModel_ThrowsUnsupportedRole()
    {
        Skip.IfNot(File.Exists(AskOnlyPath) && File.Exists(TestConfig.AudioPath), "Whisper tiny model or audio not present.");

        using var model = Model.Load(AskOnlyPath, p => p.WithBackend(BackendRequest.BackendCpu));

        Assert.False(model.Roles.HasFlag(TranscribeRole.Turn));
        var ex = Assert.Throws<TranscribeException>(() => model.CreateTurnSession());
        Assert.Equal(Status.ErrUnsupportedRole, ex.StatusCode);
    }

    [SkippableFact]
    public void Run_RejectsEmptyAndInvalidAudio()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();

        Assert.Throws<ArgumentOutOfRangeException>(() => turn.Run(ReadOnlySpan<float>.Empty));
        Assert.Throws<TranscribeException>(() => turn.Run(new float[] { float.NaN, 0f, 0f }));
    }
}
