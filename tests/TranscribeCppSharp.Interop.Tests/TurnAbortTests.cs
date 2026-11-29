using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Abort coverage for <see cref="TurnSession"/> against real Smart Turn v3.2:
/// <c>transcribe_turn_set_abort_callback</c>, high-level
/// <see cref="TurnSession.SetAbortCallback"/>, and
/// <see cref="System.Threading.CancellationToken"/> on <see cref="TurnSession.Run"/>.
/// </summary>
public class TurnAbortTests
{
    private static string TurnPath => Path.Combine(TestConfig.RepoRoot, "test-models", "smart-turn-v3.2-Q8_0.gguf");

    private static bool Ready => File.Exists(TurnPath) && File.Exists(TestConfig.AudioPath);

    private static float[] Pcm() => PcmExtensions.ReadWavToPcm(TestConfig.AudioPath);

    private static Model LoadTurn()
        => Model.Load(TurnPath, p => p.WithBackend(BackendRequest.BackendCpu));

    [SkippableFact]
    public void SetAbortCallback_True_AbortsRun()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();

        turn.SetAbortCallback(() => true);

        var ex = Assert.Throws<TranscribeException>(() => turn.Run(Pcm()));
        Assert.Equal(Status.ErrAborted, ex.StatusCode);
    }

    [SkippableFact]
    public void SetAbortCallback_Null_Clears()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();

        turn.SetAbortCallback(() => true);
        turn.SetAbortCallback(null);

        var result = turn.Run(Pcm()); // no abort
        Assert.InRange(result.P, 0f, 1f);
    }

    [SkippableFact]
    public void CancellationToken_Cancelled_ThrowsOperationCanceled()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();

        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => turn.Run(Pcm(), ct: cts.Token));
    }

    [SkippableFact]
    public void UserAbort_DoesNotMapToOperationCanceled_WhenTokenNotCancelled()
    {
        Skip.IfNot(Ready, "Smart Turn v3.2 model or audio not present.");

        using var model = LoadTurn();
        using var turn = model.CreateTurnSession();

        turn.SetAbortCallback(() => true);
        using var cts = new System.Threading.CancellationTokenSource(); // not cancelled

        // aborted by user callback, not by the token -> TranscribeException(ErrAborted), not OperationCanceled
        var ex = Assert.Throws<TranscribeException>(() => turn.Run(Pcm(), ct: cts.Token));
        Assert.Equal(Status.ErrAborted, ex.StatusCode);
        Assert.False(cts.IsCancellationRequested);
    }
}
