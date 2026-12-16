using System;
using System.IO;
using System.Threading.Tasks;
using TranscribeCppSharp;
using TranscribeCppSharp.Audio;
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
        var vault = new TestVaultSecretStore();
        var service = new VoiceprintService(voiceprintPath, Path.Combine(root, "unknowns.json"), vault);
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
        var vault = new TestVaultSecretStore();
        var service = new VoiceprintService(voiceprintPath, unknownPath, vault);
        await new JsonVoiceprintStore(voiceprintPath).AddOrUpdateAsync(new TranscribeCppSharp.Voiceprint.Voiceprint(
            "person-1", "Alice", "model", 2, [[1f, 0f]], DateTimeOffset.UnixEpoch, 1), TestContext.Current.CancellationToken);
        await new JsonUnknownSpeakerStore(unknownPath).AddOrUpdateAsync(new UnknownSpeaker(
            "unknown-1", "model", 2, [[1f, 0f]], [], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            UnknownSpeakerStatus.Identified, "person-1", "Alice", 1), TestContext.Current.CancellationToken);

        await service.RemoveProfileAsync("person-1", TestContext.Current.CancellationToken);

        Assert.Empty(await new EncryptedJsonVoiceprintStore(voiceprintPath, vault).LoadAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await new EncryptedJsonUnknownSpeakerStore(unknownPath, vault).LoadAsync(TestContext.Current.CancellationToken));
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
        var vault = new TestVaultSecretStore();
        await new EncryptedJsonVoiceprintStore(path, vault).AddOrUpdateAsync(new TranscribeCppSharp.Voiceprint.Voiceprint(
            "person-1", "Alice", "model", 2, [[1f, 0f]], DateTimeOffset.UnixEpoch, 1), TestContext.Current.CancellationToken);

        UnixFileMode mode = File.GetUnixFileMode(path);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        byte[] raw = File.ReadAllBytes(path);
        Assert.DoesNotContain("Alice", System.Text.Encoding.UTF8.GetString(raw), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClearAllDeletesEncryptedFilesAndVaultKey()
    {
        string root = TempRoot();
        string voiceprintPath = Path.Combine(root, "voices.json");
        string unknownPath = Path.Combine(root, "unknowns.json");
        var vault = new TestVaultSecretStore();
        await new EncryptedJsonVoiceprintStore(voiceprintPath, vault).AddOrUpdateAsync(new TranscribeCppSharp.Voiceprint.Voiceprint(
            "person-1", "Alice", "model", 2, [[1f, 0f]], DateTimeOffset.UnixEpoch, 1), TestContext.Current.CancellationToken);
        await new EncryptedJsonUnknownSpeakerStore(unknownPath, vault).AddOrUpdateAsync(new UnknownSpeaker(
            "unknown-1", "model", 2, [[1f, 0f]], [], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            UnknownSpeakerStatus.Pending, null, "Unknown", 1), TestContext.Current.CancellationToken);
        var service = new VoiceprintService(voiceprintPath, unknownPath, vault);
        Assert.True(await service.HasStoredDataAsync(TestContext.Current.CancellationToken));

        await service.ClearAllAsync(TestContext.Current.CancellationToken);

        Assert.False(File.Exists(voiceprintPath));
        Assert.False(File.Exists(unknownPath));
        Assert.Null(await vault.TryGetAsync("voiceprints.active", TestContext.Current.CancellationToken));
        Assert.False(await service.HasStoredDataAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ClearAllStillWorksWhenTheVaultKeyIsMissing()
    {
        string root = TempRoot();
        string voiceprintPath = Path.Combine(root, "voices.json");
        string unknownPath = Path.Combine(root, "unknowns.json");
        await new EncryptedJsonVoiceprintStore(voiceprintPath, new TestVaultSecretStore()).AddOrUpdateAsync(new TranscribeCppSharp.Voiceprint.Voiceprint(
            "person-1", "Alice", "model", 2, [[1f, 0f]], DateTimeOffset.UnixEpoch, 1), TestContext.Current.CancellationToken);
        var service = new VoiceprintService(voiceprintPath, unknownPath, new TestVaultSecretStore());

        Assert.True(await service.HasStoredDataAsync(TestContext.Current.CancellationToken));
        await service.ClearAllAsync(TestContext.Current.CancellationToken);

        Assert.False(File.Exists(voiceprintPath));
        Assert.False(File.Exists(unknownPath));
    }

    [Fact]
    public void SegmentLevelSpeakerIdsBecomeTurnsWhenTheModelEmitsNone()
    {
        var result = new TranscriptionResult
        {
            Segments =
            [
                new MergedSegment(TimeSpan.Zero, TimeSpan.FromSeconds(2), "a", 1),
                new MergedSegment(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), "b", 1),
                new MergedSegment(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(7), "c", 2),
            ],
        };

        IReadOnlyList<SpeakerSegmentResult> turns = VoiceprintService.SpeakerTurns(result);

        Assert.Equal(2, turns.Count);
        Assert.Equal(1, turns[0].SpeakerId);
        Assert.Equal(TimeSpan.Zero, turns[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(5), turns[0].End);
        Assert.True(float.IsNaN(turns[0].Probability));
        Assert.Equal(2, turns[1].SpeakerId);
    }

    [Fact]
    public void NativeTurnsWinOverSegmentLevelLabels()
    {
        var result = new TranscriptionResult
        {
            Segments = [new MergedSegment(TimeSpan.Zero, TimeSpan.FromSeconds(5), "text", 1)],
            SpeakerSegments =
            [
                new SpeakerSegmentResult(TimeSpan.Zero, TimeSpan.FromSeconds(5), 3, 0.5f),
            ],
        };

        SpeakerSegmentResult turn = Assert.Single(VoiceprintService.SpeakerTurns(result));

        Assert.Equal(3, turn.SpeakerId);
        Assert.Equal(0.5f, turn.Probability);
    }

    private static string TempRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "tcsharp-voice-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
