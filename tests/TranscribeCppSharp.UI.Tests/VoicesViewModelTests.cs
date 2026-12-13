using System;
using System.Collections.Generic;
using System.Linq;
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
public sealed class VoicesViewModelTests
{
    [Fact]
    public async Task IdentifyingCurrentResultShowsHonestSpeakerStates()
    {
        using var scope = new UiSettingsScope();
        var service = new FakeVoiceprintService();
        var viewModel = new VoicesViewModel(service);
        viewModel.ModelPath = "/models/speaker.onnx";
        viewModel.SetCurrentResult(Result(), "/audio/meeting.wav");

        await viewModel.IdentifyCurrentCommand.ExecuteAsync(null);

        Assert.Equal(3, viewModel.CurrentSpeakers.Count);
        Assert.Equal("Recognized", viewModel.CurrentSpeakers[0].StatusLabel);
        Assert.Equal("Possible match", viewModel.CurrentSpeakers[1].StatusLabel);
        Assert.Equal("Not recognized", viewModel.CurrentSpeakers[2].StatusLabel);
        Assert.True(viewModel.HasResolution);
        Assert.Contains("1 recognized", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ApplyingNamesExportsRecognizedSpeakersOnly()
    {
        using var scope = new UiSettingsScope();
        var service = new FakeVoiceprintService();
        var viewModel = new VoicesViewModel(service);
        viewModel.ModelPath = "/models/speaker.onnx";
        viewModel.SetCurrentResult(Result(), "/audio/meeting.wav");
        IReadOnlyDictionary<int, string>? applied = null;
        viewModel.NamesApplied += names => applied = names;
        await viewModel.IdentifyCurrentCommand.ExecuteAsync(null);

        viewModel.ApplyKnownNamesCommand.Execute(null);

        Assert.NotNull(applied);
        Assert.Equal("Alice", applied[1]);
        Assert.DoesNotContain(2, applied.Keys);
        Assert.DoesNotContain(3, applied.Keys);
    }

    [Fact]
    public async Task NamingUnknownSavesItAndRefreshesRecognition()
    {
        using var scope = new UiSettingsScope();
        var service = new FakeVoiceprintService();
        var viewModel = new VoicesViewModel(service);
        viewModel.ModelPath = "/models/speaker.onnx";
        viewModel.SetCurrentResult(Result(), "/audio/meeting.wav");
        await viewModel.IdentifyCurrentCommand.ExecuteAsync(null);
        ResolvedSpeakerViewModel unknown = viewModel.CurrentSpeakers.Single(row => row.SpeakerId == 3);
        unknown.NewName = "Charlie";

        await viewModel.SaveSpeakerCommand.ExecuteAsync(unknown);

        Assert.Equal("unknown-3", service.LastUnknownId);
        Assert.Equal("Charlie", service.LastDisplayName);
        Assert.Equal(2, service.ResolveCalls);
        Assert.Contains("Voice saved", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ChangingTheTranscriptCancelsAnInFlightSave()
    {
        using var scope = new UiSettingsScope();
        var service = new FakeVoiceprintService();
        var viewModel = new VoicesViewModel(service);
        viewModel.ModelPath = "/models/speaker.onnx";
        viewModel.SetCurrentResult(Result(), "/audio/old.wav");
        await viewModel.IdentifyCurrentCommand.ExecuteAsync(null);
        ResolvedSpeakerViewModel unknown = viewModel.CurrentSpeakers.Single(row => row.SpeakerId == 3);
        unknown.NewName = "Charlie";
        service.EnrollmentStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.PendingEnrollment = new TaskCompletionSource<VoiceprintProfile>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task save = viewModel.SaveSpeakerCommand.ExecuteAsync(unknown);
        await service.EnrollmentStarted.Task;
        viewModel.SetCurrentResult(Result(), "/audio/new.wav");
        await save;

        Assert.True(service.EnrollmentCanceled);
        Assert.True(service.EnrollmentToken.CanBeCanceled);
        Assert.DoesNotContain(viewModel.Profiles, profile => profile.DisplayName == "Charlie");
        Assert.Contains("saving stopped", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task LateRecognitionCannotPopulateANewerTranscript()
    {
        using var scope = new UiSettingsScope();
        var service = new FakeVoiceprintService
        {
            PendingResolution = new TaskCompletionSource<VoiceResolutionResult>(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var viewModel = new VoicesViewModel(service);
        viewModel.ModelPath = "/models/speaker.onnx";
        viewModel.SetCurrentResult(Result(), "/audio/old.wav");

        Task identify = viewModel.IdentifyCurrentCommand.ExecuteAsync(null);
        viewModel.SetCurrentResult(Result(), "/audio/new.wav");
        Assert.True(viewModel.IsBusy);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
        service.PendingResolution.SetResult(new VoiceResolutionResult(
            [new ResolvedSpeaker(1, SpeakerIdentityDecision.Known, "person-1", "Alice", null, 0.9, 0.2, TimeSpan.FromSeconds(5))]));
        await identify;

        Assert.Empty(viewModel.CurrentSpeakers);
        Assert.False(viewModel.HasResolution);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task RecheckFailureDoesNotReportAnAlreadySavedVoiceAsUnsaved()
    {
        using var scope = new UiSettingsScope();
        var service = new FakeVoiceprintService();
        var viewModel = new VoicesViewModel(service);
        viewModel.ModelPath = "/models/speaker.onnx";
        viewModel.SetCurrentResult(Result(), "/audio/meeting.wav");
        await viewModel.IdentifyCurrentCommand.ExecuteAsync(null);
        ResolvedSpeakerViewModel unknown = viewModel.CurrentSpeakers.Single(row => row.SpeakerId == 3);
        unknown.NewName = "Charlie";
        service.ResolutionFailure = new InvalidOperationException("recheck failed");

        await viewModel.SaveSpeakerCommand.ExecuteAsync(unknown);

        Assert.Contains(viewModel.Profiles, profile => profile.DisplayName == "Charlie");
        Assert.Contains("Voice saved as Charlie", viewModel.StatusMessage);
        Assert.Contains("could not be refreshed", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ChangingTranscriptCancelsSaveRecheckAndReportsItHonestly()
    {
        using var scope = new UiSettingsScope();
        var service = new FakeVoiceprintService();
        var viewModel = new VoicesViewModel(service);
        viewModel.ModelPath = "/models/speaker.onnx";
        viewModel.SetCurrentResult(Result(), "/audio/old.wav");
        await viewModel.IdentifyCurrentCommand.ExecuteAsync(null);
        ResolvedSpeakerViewModel unknown = viewModel.CurrentSpeakers.Single(row => row.SpeakerId == 3);
        unknown.NewName = "Charlie";
        service.PendingResolution = new TaskCompletionSource<VoiceResolutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.ResolutionStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task save = viewModel.SaveSpeakerCommand.ExecuteAsync(unknown);
        await service.ResolutionStarted.Task;
        viewModel.SetCurrentResult(Result(), "/audio/new.wav");
        service.PendingResolution.SetResult(new VoiceResolutionResult([]));
        await save;

        Assert.Contains(viewModel.Profiles, profile => profile.DisplayName == "Charlie");
        Assert.Contains("open transcript changed", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Recognition was refreshed", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task RemovingProfileRequiresConfirmation()
    {
        using var scope = new UiSettingsScope();
        var service = new FakeVoiceprintService();
        var viewModel = new VoicesViewModel(service);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        VoiceprintProfileViewModel profile = viewModel.Profiles.Single();

        await viewModel.RemoveProfileCommand.ExecuteAsync(profile);
        Assert.Empty(service.RemovedPersonIds);
        Assert.True(profile.ConfirmRemove);

        await viewModel.RemoveProfileCommand.ExecuteAsync(profile);
        Assert.Equal(["person-1"], service.RemovedPersonIds);
        Assert.Empty(viewModel.Profiles);
    }

    [Fact]
    public async Task DuplicateVoiceNamesAreRejectedBeforeEnrollment()
    {
        using var scope = new UiSettingsScope();
        var viewModel = new VoicesViewModel(new FakeVoiceprintService());
        await viewModel.RefreshCommand.ExecuteAsync(null);
        viewModel.ModelPath = "/models/speaker.onnx";
        viewModel.EnrollmentName = "alice";
        viewModel.EnrollmentAudioPath = "/audio/alice.wav";

        await viewModel.EnrollCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Profiles);
        Assert.Contains("already saved", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IdentificationIsBlockedWithoutModelOrCurrentResult()
    {
        using var scope = new UiSettingsScope();
        var viewModel = new VoicesViewModel(new FakeVoiceprintService());

        Assert.False(viewModel.CanIdentify);
        Assert.Contains("model", viewModel.SettingsProblem, StringComparison.OrdinalIgnoreCase);

        viewModel.ModelPath = "/models/speaker.onnx";
        Assert.False(viewModel.CanIdentify);
        Assert.Contains("transcript", viewModel.SettingsProblem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChoosingABackendThroughThePickerUpdatesTheSelectedOption()
    {
        using var scope = new UiSettingsScope();
        var viewModel = new VoicesViewModel(new FakeVoiceprintService());
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        VoiceprintBackendOption reDim = viewModel.BackendOptions
            .Single(option => option.Value == VoiceprintBackend.ReDimNet);

        viewModel.SelectedBackendOption = reDim;

        Assert.Equal(VoiceprintBackend.ReDimNet, viewModel.Backend);
        Assert.Same(reDim, viewModel.SelectedBackendOption);
        Assert.Contains(nameof(VoicesViewModel.SelectedBackendOption), changed);
    }

    [Fact]
    public void PlayingASpeakerUsesItsLongestTurn()
    {
        using var scope = new UiSettingsScope();
        var player = new RecordingSpeakerPlayer();
        var viewModel = new VoicesViewModel(new FakeVoiceprintService(), segmentPlayer: player);
        viewModel.SetCurrentResult(Result(), "/audio/meeting.wav");
        var speaker = new ResolvedSpeakerViewModel(new ResolvedSpeaker(
            1,
            SpeakerIdentityDecision.Unknown,
            null,
            null,
            "unknown-1",
            double.NaN,
            double.NaN,
            TimeSpan.FromSeconds(5)));

        viewModel.PlaySpeakerCommand.Execute(speaker);

        Assert.Equal("/audio/meeting.wav", player.AudioPath);
        Assert.Equal(TimeSpan.Zero, player.Start);
        Assert.Equal(TimeSpan.FromSeconds(5), player.End);
        Assert.Contains("Speaker 1", viewModel.StatusMessage);
    }

    [Fact]
    public void SegmentLevelSpeakersCountAsACurrentResult()
    {
        using var scope = new UiSettingsScope();
        var viewModel = new VoicesViewModel(new FakeVoiceprintService());
        viewModel.ModelPath = "/models/speaker.onnx";
        viewModel.SetCurrentResult(
            new TranscriptionResult
            {
                Segments = [new MergedSegment(TimeSpan.Zero, TimeSpan.FromSeconds(5), "text", 1)],
            },
            "/audio/meeting.wav");

        Assert.True(viewModel.HasCurrentResult);
        Assert.True(viewModel.CanIdentify);
    }

    [Fact]
    public void ChoosingAModelHidesTheSpeakersCardShortcut()
    {
        using var scope = new UiSettingsScope();
        var viewModel = new VoicesViewModel(new FakeVoiceprintService());

        Assert.True(viewModel.NeedsVoiceModel);
        viewModel.ModelPath = "/models/speaker.onnx";
        Assert.False(viewModel.NeedsVoiceModel);
        Assert.True(viewModel.HasVoiceModel);
    }

    [Fact]
    public void ASpeakerWithLessThanOneSecondCannotBeSaved()
    {
        var row = new ResolvedSpeakerViewModel(new ResolvedSpeaker(
            1,
            SpeakerIdentityDecision.Unknown,
            null,
            null,
            "unknown-1",
            double.NaN,
            double.NaN,
            TimeSpan.FromMilliseconds(500)))
        {
            NewName = "Test",
        };

        Assert.False(row.HasUsableSample);
        Assert.True(row.ShowSampleProblem);
        Assert.False(row.CanSaveName);
        Assert.Contains("less than one second", row.SampleProblem, StringComparison.OrdinalIgnoreCase);
    }

    private static TranscriptionResult Result() => new()
    {
        FullText = "hello",
        SpeakerSegments =
        [
            new SpeakerSegmentResult(TimeSpan.Zero, TimeSpan.FromSeconds(5), 1, 1f),
            new SpeakerSegmentResult(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), 2, 1f),
            new SpeakerSegmentResult(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15), 3, 1f),
        ],
    };

    private sealed class RecordingSpeakerPlayer : ISegmentPlayer
    {
        public string? AudioPath { get; private set; }
        public TimeSpan Start { get; private set; }
        public TimeSpan End { get; private set; }

        public bool TryPlay(string audioPath, TimeSpan start, TimeSpan endTime, out string? failure)
        {
            AudioPath = audioPath;
            Start = start;
            End = endTime;
            failure = null;
            return true;
        }
    }

    [Fact]
    [Trait("Category", "Stress")]
    public async Task RepeatedTranscriptSwitchesDoNotAccumulateSpeakers()
    {
        using var scope = new UiSettingsScope();
        var service = new FakeVoiceprintService();
        var viewModel = new VoicesViewModel(service);
        viewModel.ModelPath = "/models/speaker.onnx";

        for (int i = 0; i < 100; i++)
        {
            viewModel.SetCurrentResult(Result(), $"/audio/{i}.wav");
            await viewModel.IdentifyCurrentCommand.ExecuteAsync(null);
            Assert.Equal(3, viewModel.CurrentSpeakers.Count);
        }

        viewModel.SetCurrentResult(null, string.Empty);
        Assert.Empty(viewModel.CurrentSpeakers);
        Assert.False(viewModel.HasResolution);
    }

    private sealed class FakeVoiceprintService : IVoiceprintService
    {
        public List<string> RemovedPersonIds { get; } = [];
        public string? LastUnknownId { get; private set; }
        public string? LastDisplayName { get; private set; }
        public int ResolveCalls { get; private set; }
        public TaskCompletionSource<VoiceResolutionResult>? PendingResolution { get; set; }
        public TaskCompletionSource<bool>? ResolutionStarted { get; set; }
        public Exception? ResolutionFailure { get; set; }
        public TaskCompletionSource<bool>? EnrollmentStarted { get; set; }
        public TaskCompletionSource<VoiceprintProfile>? PendingEnrollment { get; set; }
        public CancellationToken EnrollmentToken { get; private set; }
        public bool EnrollmentCanceled { get; private set; }

        public Task<IReadOnlyList<VoiceprintProfile>> LoadProfilesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<VoiceprintProfile>>(
                [new VoiceprintProfile("person-1", "Alice", 1, DateTimeOffset.UnixEpoch)]);

        public Task<bool> HasStoredDataAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<VoiceprintProfile> EnrollFileAsync(
            string displayName, string audioPath, VoiceprintSettings settings, CancellationToken cancellationToken = default)
            => Task.FromResult(new VoiceprintProfile("person-new", displayName, 1, DateTimeOffset.UtcNow));

        public async Task<VoiceprintProfile> EnrollSpeakerAsync(
            TranscriptionResult result, string audioPath, int speakerId, string displayName,
            VoiceprintSettings settings, CancellationToken cancellationToken = default)
            => await AwaitEnrollmentAsync(
                new VoiceprintProfile("person-new", displayName, 1, DateTimeOffset.UtcNow),
                cancellationToken);

        public async Task<VoiceprintProfile> IdentifyUnknownAsync(
            string unknownId, string displayName, CancellationToken cancellationToken = default)
        {
            LastUnknownId = unknownId;
            LastDisplayName = displayName;
            return await AwaitEnrollmentAsync(
                new VoiceprintProfile("person-new", displayName, 1, DateTimeOffset.UtcNow),
                cancellationToken);
        }

        private async Task<VoiceprintProfile> AwaitEnrollmentAsync(
            VoiceprintProfile immediate,
            CancellationToken cancellationToken)
        {
            EnrollmentToken = cancellationToken;
            EnrollmentStarted?.TrySetResult(true);
            TaskCompletionSource<VoiceprintProfile>? pending = PendingEnrollment;
            if (pending is null)
            {
                return immediate;
            }

            using var registration = cancellationToken.Register(() =>
            {
                EnrollmentCanceled = true;
                pending.TrySetCanceled(cancellationToken);
            });

            return await pending.Task.ConfigureAwait(false);
        }

        public Task<VoiceResolutionResult> ResolveAsync(
            TranscriptionResult result, string audioPath, VoiceprintSettings settings,
            IProgress<string>? progress = null, CancellationToken cancellationToken = default)
        {
            ResolveCalls++;
            if (ResolutionFailure is not null)
            {
                throw ResolutionFailure;
            }

            if (PendingResolution is not null)
            {
                ResolutionStarted?.TrySetResult(true);
                return PendingResolution.Task;
            }

            return Task.FromResult(new VoiceResolutionResult(
            [
                new ResolvedSpeaker(1, SpeakerIdentityDecision.Known, "person-1", "Alice", null, 0.9, 0.2, TimeSpan.FromSeconds(5)),
                new ResolvedSpeaker(2, SpeakerIdentityDecision.Ambiguous, "person-1", "Alice", "unknown-2", 0.6, 0.02, TimeSpan.FromSeconds(5)),
                new ResolvedSpeaker(3, SpeakerIdentityDecision.Unknown, null, null, "unknown-3", double.NaN, double.NaN, TimeSpan.FromSeconds(5)),
            ]));
        }

        public Task RemoveProfileAsync(string personId, CancellationToken cancellationToken = default)
        {
            RemovedPersonIds.Add(personId);
            return Task.CompletedTask;
        }

        public Task ClearAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
