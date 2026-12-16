using System;
using System.IO;
using System.Threading.Tasks;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.Voiceprint;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace TranscribeCppSharp.UI.Tests;

[Collection("UiGlobalState")]
public sealed class VoiceprintServiceRealModelTests
{
    [Fact]
    public async Task RealVoiceSampleCanBeEnrolledAndRecognizedThroughTheUiService()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("TRANSCRIBE_UI_VOICE_MODEL"))
            || !File.Exists(Environment.GetEnvironmentVariable("TRANSCRIBE_UI_VOICE_WAV")))
        {
            Assert.Skip("Set TRANSCRIBE_UI_VOICE_MODEL and TRANSCRIBE_UI_VOICE_WAV to run the real UI voice-service test.");
            return;
        }

        using var scope = new UiSettingsScope();
        string settingsDirectory = Path.GetDirectoryName(UiSettings.FilePath)!;
        string modelPath = Required("TRANSCRIBE_UI_VOICE_MODEL");
        string wavPath = Required("TRANSCRIBE_UI_VOICE_WAV");
        string backend = Environment.GetEnvironmentVariable("TRANSCRIBE_UI_VOICE_BACKEND") ?? "resnet34";
        var settings = new VoiceprintSettings(
            backend.Equals("redimnet", StringComparison.OrdinalIgnoreCase) ? VoiceprintBackend.ReDimNet : VoiceprintBackend.ResNet34,
            modelPath,
            Environment.GetEnvironmentVariable("TRANSCRIBE_UI_VOICE_MODEL_ID") ?? VoiceprintSettings.DefaultModelId(
                backend.Equals("redimnet", StringComparison.OrdinalIgnoreCase) ? VoiceprintBackend.ReDimNet : VoiceprintBackend.ResNet34),
            null);
        var service = new VoiceprintService(
            Path.Combine(settingsDirectory, "voiceprints.json"),
            Path.Combine(settingsDirectory, "unknown-speakers.json"),
            new TestVaultSecretStore());

        VoiceprintProfile enrolled = await service.EnrollFileAsync("Alice", wavPath, settings, TestContext.Current.CancellationToken);
        var result = new TranscriptionResult
        {
            SpeakerSegments =
            [
                new SpeakerSegmentResult(TimeSpan.Zero, TimeSpan.FromSeconds(30), 1, 1f),
            ],
        };
        VoiceResolutionResult resolution = await service.ResolveAsync(result, wavPath, settings, cancellationToken: TestContext.Current.CancellationToken);

        ResolvedSpeaker speaker = Assert.Single(resolution.Speakers);
        Assert.Equal(SpeakerIdentityDecision.Known, speaker.Decision);
        Assert.Equal(enrolled.PersonId, speaker.PersonId);
        Assert.Equal("Alice", speaker.DisplayName);
        await service.ClearAllAsync(TestContext.Current.CancellationToken);
        Assert.Empty(await service.LoadProfilesAsync(TestContext.Current.CancellationToken));
    }

    private static string Required(string name)
        => Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"{name} is required.");
}
