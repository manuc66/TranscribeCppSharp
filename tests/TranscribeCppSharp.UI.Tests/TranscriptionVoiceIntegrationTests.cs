using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using TranscribeCppSharp.Voiceprint;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace TranscribeCppSharp.UI.Tests;

[Collection("UiGlobalState")]
public sealed class TranscriptionVoiceIntegrationTests
{
    [Fact]
    public async Task RecognizedNamesFlowToExportsWithoutChangingSpeakerIds()
    {
        using var scope = new UiSettingsScope();
        var voices = new VoicesViewModel(new IntegrationVoiceprintService());
        var transcription = new TranscriptionViewModel(
            new StubTranscriptionService(),
            new SettingsViewModel(),
            new ModelCapabilityCache(),
            voices: voices);
        var result = new TranscriptionResult
        {
            FullText = "hello",
            SpeakerSegments =
            [
                new SpeakerSegmentResult(TimeSpan.Zero, TimeSpan.FromSeconds(5), 1, 1f),
                new SpeakerSegmentResult(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), 2, 1f),
            ],
        };

        transcription.Result = result;
        voices.ModelPath = "/models/speaker.onnx";
        await voices.IdentifyCurrentCommand.ExecuteAsync(null);
        voices.ApplyKnownNamesCommand.Execute(null);

        Assert.True(voices.HasCurrentResult);
        Assert.Equal("Alice", transcription.SpeakerNames.Single(row => row.SpeakerId == 1).Name);
        Assert.Equal(string.Empty, transcription.SpeakerNames.Single(row => row.SpeakerId == 2).Name);
        Assert.Equal(1, result.SpeakerSegments[0].SpeakerId);
        Assert.Equal(2, result.SpeakerSegments[1].SpeakerId);
    }

    [Fact]
    public void OpeningAnotherResultDoesNotCarrySpeakerNamesByNumericId()
    {
        using var scope = new UiSettingsScope();
        var transcription = new TranscriptionViewModel(
            new StubTranscriptionService(),
            new SettingsViewModel(),
            new ModelCapabilityCache());
        transcription.Result = new TranscriptionResult
        {
            SpeakerSegments = [new SpeakerSegmentResult(TimeSpan.Zero, TimeSpan.FromSeconds(5), 1, 1f)],
        };
        transcription.SpeakerNames.Single().Name = "Alice";

        transcription.Restore(
            new TranscriptionResult
            {
                SpeakerSegments = [new SpeakerSegmentResult(TimeSpan.Zero, TimeSpan.FromSeconds(5), 1, 1f)],
            },
            new HistoryEntry { FilePath = "history.json", AudioPath = "/audio/other.wav" });

        Assert.Equal(string.Empty, transcription.SpeakerNames.Single().Name);
    }

    [Fact]
    public void SpeakersTabCanOpenVoicesManagement()
    {
        using var scope = new UiSettingsScope();
        var transcription = new TranscriptionViewModel(
            new StubTranscriptionService(),
            new SettingsViewModel(),
            new ModelCapabilityCache());
        bool opened = false;
        transcription.OpenVoicesRequested += () => opened = true;

        transcription.OpenVoicesCommand.Execute(null);

        Assert.True(opened);
    }

    private sealed class IntegrationVoiceprintService : IVoiceprintService
    {
        public Task<IReadOnlyList<VoiceprintProfile>> LoadProfilesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<VoiceprintProfile>>([]);

        public Task<bool> HasStoredDataAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<VoiceprintProfile> EnrollFileAsync(
            string displayName, string audioPath, VoiceprintSettings settings, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<VoiceprintProfile> EnrollSpeakerAsync(
            TranscriptionResult result, string audioPath, int speakerId, string displayName,
            VoiceprintSettings settings, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<VoiceprintProfile> IdentifyUnknownAsync(
            string unknownId, string displayName, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<VoiceResolutionResult> ResolveAsync(
            TranscriptionResult result, string audioPath, VoiceprintSettings settings,
            IProgress<string>? progress = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new VoiceResolutionResult(
            [
                new ResolvedSpeaker(1, SpeakerIdentityDecision.Known, "person-1", "Alice", null, 0.9, 0.2, TimeSpan.FromSeconds(5)),
                new ResolvedSpeaker(2, SpeakerIdentityDecision.Unknown, null, null, "unknown-2", double.NaN, double.NaN, TimeSpan.FromSeconds(5)),
            ]));

        public Task RemoveProfileAsync(string personId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
