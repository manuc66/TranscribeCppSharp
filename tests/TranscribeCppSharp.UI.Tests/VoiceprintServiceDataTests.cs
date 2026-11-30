using System;
using System.IO;
using System.Threading.Tasks;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.Voiceprint;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace TranscribeCppSharp.UI.Tests;

[Collection("UiGlobalState")]
public sealed class VoiceprintServiceDataTests
{
    [Fact]
    public void ModelIdentityIncludesBackendAndFileContent()
    {
        string root = TempRoot();
        string first = Path.Combine(root, "model.onnx");
        string second = Path.Combine(root, "replacement.onnx");
        string preservedTimestamp = Path.Combine(root, "preserved-timestamp.onnx");
        File.WriteAllText(first, "first model");
        File.WriteAllText(second, "replacement model");
        File.WriteAllText(preservedTimestamp, "other model");
        File.SetLastWriteTimeUtc(preservedTimestamp, File.GetLastWriteTimeUtc(first));
        var settings = new VoiceprintSettings(VoiceprintBackend.ResNet34, first, "same-base-id", null);

        string firstId = VoiceprintService.EffectiveModelId(settings);
        string secondId = VoiceprintService.EffectiveModelId(settings with { ModelPath = second });
        string preservedTimestampId = VoiceprintService.EffectiveModelId(settings with { ModelPath = preservedTimestamp });

        Assert.NotEqual(firstId, secondId);
        Assert.NotEqual(firstId, preservedTimestampId);
        Assert.Equal(firstId, VoiceprintService.EffectiveModelId(settings));
        Assert.Contains("ResNet34", firstId);
    }

    [Fact]
    public async Task ServiceRejectsDuplicateVoiceNamesEvenBeforeTheTabLoads()
    {
        string root = TempRoot();
        string voiceprintPath = Path.Combine(root, "voices.json");
        var service = new VoiceprintService(voiceprintPath, Path.Combine(root, "unknowns.json"));
        await new JsonVoiceprintStore(voiceprintPath).AddOrUpdateAsync(new TranscribeCppSharp.Voiceprint.Voiceprint(
            "person-1", "Alice", "model", 2, [[1f, 0f]], DateTimeOffset.UnixEpoch, 1), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnsureNameAvailableAsync("alice", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RemovingAProfileAlsoRemovesItsIdentifiedUnknownCluster()
    {
        string root = TempRoot();
        string voiceprintPath = Path.Combine(root, "voices.json");
        string unknownPath = Path.Combine(root, "unknowns.json");
        var service = new VoiceprintService(voiceprintPath, unknownPath);
        await new JsonVoiceprintStore(voiceprintPath).AddOrUpdateAsync(new TranscribeCppSharp.Voiceprint.Voiceprint(
            "person-1", "Alice", "model", 2, [[1f, 0f]], DateTimeOffset.UnixEpoch, 1), TestContext.Current.CancellationToken);
        await new JsonUnknownSpeakerStore(unknownPath).AddOrUpdateAsync(new UnknownSpeaker(
            "unknown-1", "model", 2, [[1f, 0f]], [], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            UnknownSpeakerStatus.Identified, "person-1", "Alice", 1), TestContext.Current.CancellationToken);

        await service.RemoveProfileAsync("person-1", TestContext.Current.CancellationToken);

        Assert.Empty(await new JsonVoiceprintStore(voiceprintPath).LoadAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await new JsonUnknownSpeakerStore(unknownPath).LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task VoiceprintFilesAreOwnerOnlyOnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string root = TempRoot();
        string path = Path.Combine(root, "voices.json");
        await new JsonVoiceprintStore(path).AddOrUpdateAsync(new TranscribeCppSharp.Voiceprint.Voiceprint(
            "person-1", "Alice", "model", 2, [[1f, 0f]], DateTimeOffset.UnixEpoch, 1), TestContext.Current.CancellationToken);

        UnixFileMode mode = File.GetUnixFileMode(path);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
    }

    private static string TempRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "tcsharp-voice-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
