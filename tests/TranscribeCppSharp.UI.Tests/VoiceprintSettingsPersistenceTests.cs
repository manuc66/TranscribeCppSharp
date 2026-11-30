using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

[Collection("UiGlobalState")]
public sealed class VoiceprintSettingsPersistenceTests
{
    [Fact]
    public void DefaultsKeepResNet34AndNoModelPath()
    {
        using var scope = new UiSettingsScope();

        VoiceprintSettings settings = UiSettings.LoadVoiceprintSettings();

        Assert.Equal(VoiceprintBackend.ResNet34, settings.Backend);
        Assert.Equal(string.Empty, settings.ModelPath);
        Assert.Equal("tidyvoicex_samresnet34@hr16-ONNX-sherpa-1.13.8", settings.ModelId);
        Assert.Null(settings.ModelSha256);
    }

    [Fact]
    public void ReDimNetSelectionAndModelProvenanceRoundTrip()
    {
        using var scope = new UiSettingsScope();
        var expected = new VoiceprintSettings(
            VoiceprintBackend.ReDimNet,
            "/models/redimnet.onnx",
            "redimnet2-b6-vb2-vox2-lm",
            "abc123");

        UiSettings.SaveVoiceprintSettings(expected);
        VoiceprintSettings actual = UiSettings.LoadVoiceprintSettings();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void UnknownBackendFallsBackToResNet34()
    {
        using var scope = new UiSettingsScope();
        Directory.CreateDirectory(Path.GetDirectoryName(UiSettings.FilePath)!);
        File.WriteAllText(UiSettings.FilePath, """
        {
          "voiceprint": {
            "backend": "future-backend",
            "modelPath": "/models/future.onnx",
            "modelId": "future"
          }
        }
        """);

        VoiceprintSettings settings = UiSettings.LoadVoiceprintSettings();

        Assert.Equal(VoiceprintBackend.ResNet34, settings.Backend);
        Assert.Equal("/models/future.onnx", settings.ModelPath);
        Assert.Equal("future", settings.ModelId);
    }
}
