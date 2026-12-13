using TranscribeCppSharp.Interop;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// The native role checks: asking a model for a session or info structure it
/// does not serve must surface <see cref="Status.ErrUnsupportedRole"/>, not a
/// zeroed result or a crash.
/// </summary>
public class RoleErrorTests
{
    [SkippableFact]
    public void AnAsrModelRefusesSessionsAndInfoForRolesItDoesNotServe()
    {
        Skip.IfNot(File.Exists(TestConfig.ModelPath), "Test model not present.");

        using var model = Model.Load(TestConfig.ModelPath, p => p.WithBackend(BackendRequest.BackendCpu));

        AssertUnsupported(model, TranscribeRole.Diarize, () => model.CreateDiarizeSession().Dispose());
        AssertUnsupported(model, TranscribeRole.Langid, () => model.CreateLangIdSession().Dispose());
        AssertUnsupported(model, TranscribeRole.Vad, () => model.CreateVadSession().Dispose());
        AssertUnsupported(model, TranscribeRole.Turn, () => model.CreateTurnSession().Dispose());

        AssertUnsupported(model, TranscribeRole.Diarize, () => model.GetDiarizeInfo());
        AssertUnsupported(model, TranscribeRole.Langid, () => model.GetLangIdInfo());
        AssertUnsupported(model, TranscribeRole.Vad, () => model.GetVadInfo());
        AssertUnsupported(model, TranscribeRole.Turn, () => model.GetTurnInfo());
    }

    [SkippableFact]
    public void NonAsrModelsRefuseAnAsrSession()
    {
        string[] paths =
        [
            Path.Combine(TestConfig.RepoRoot, "test-models", "diar_streaming_sortformer_4spk-v2.1-Q8_0.gguf"),
            Path.Combine(TestConfig.RepoRoot, "test-models", "lang-id-voxlingua107-ecapa-Q8_0.gguf"),
            Path.Combine(TestConfig.RepoRoot, "test-models", "silero-vad-v6.2-F32.gguf"),
            Path.Combine(TestConfig.RepoRoot, "test-models", "smart-turn-v3.2-Q8_0.gguf"),
        ];

        int checkedModels = 0;
        foreach (string path in paths.Where(File.Exists))
        {
            using var model = Model.Load(path, p => p.WithBackend(BackendRequest.BackendCpu));
            if (model.Roles.HasFlag(TranscribeRole.Asr))
            {
                continue;
            }

            TranscribeException ex = Assert.Throws<TranscribeException>(() => model.CreateSession().Dispose());
            Assert.Equal(Status.ErrUnsupportedRole, ex.StatusCode);
            checkedModels++;
        }

        Skip.If(checkedModels == 0, "No non-ASR test model is present.");
    }

    [Fact]
    public void ALocalFileThatIsNotAModelIsRefusedByTheNativeLoader()
    {
        using var temp = new TempWorkspace();
        string path = temp.WriteText("not-a-model.gguf", "this is not a GGUF file");

        TranscribeException ex = Assert.Throws<TranscribeException>(() => Model.Load(path));

        Assert.NotEqual(Status.Ok, ex.StatusCode);
    }

    private static void AssertUnsupported(Model model, TranscribeRole role, Action create)
    {
        if (model.Roles.HasFlag(role))
        {
            return; // A model that serves the role is not the case under test.
        }

        TranscribeException ex = Assert.Throws<TranscribeException>(create);
        Assert.Equal(Status.ErrUnsupportedRole, ex.StatusCode);
    }
}
