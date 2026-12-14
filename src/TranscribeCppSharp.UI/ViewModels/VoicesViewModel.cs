namespace TranscribeCppSharp.UI.ViewModels;

using System.Collections.ObjectModel;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.Voiceprint;

/// <summary>Guided local voice enrollment and speaker suggestions.</summary>
public partial class VoicesViewModel : ObservableObject
{
    private readonly IVoiceprintService _service;
    private readonly ISegmentPlayer _segmentPlayer;
    private readonly bool _rememberSelection;
    private TranscriptionResult? _currentResult;
    private string _currentAudioPath = string.Empty;
    private VoiceprintBackend _lastBackend;
    private bool _initialized;
    private int _resolutionEpoch;
    private CancellationTokenSource? _resolutionCancellation;

    public VoicesViewModel(
        IVoiceprintService service,
        bool rememberSelection = true,
        ISegmentPlayer? segmentPlayer = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _segmentPlayer = segmentPlayer ?? new FfplaySegmentPlayer();
        _rememberSelection = rememberSelection;
        VoiceprintSettings settings = UiSettings.LoadVoiceprintSettings();
        _backend = settings.Backend;
        _lastBackend = settings.Backend;
        _modelPath = settings.ModelPath;
        _modelId = settings.ModelId;
        _modelSha256 = settings.ModelSha256 ?? string.Empty;
        BackendOptions =
        [
            new VoiceprintBackendOption(
                VoiceprintBackend.ResNet34,
                "ResNet34 · TidyVoiceX",
                "Default. 256-dimensional embeddings, widely tested local CPU model."),
            new VoiceprintBackendOption(
                VoiceprintBackend.ReDimNet,
                "ReDimNet2-B6",
                "Experimental opt-in. 192-dimensional multilingual embeddings, dynamic 1–30 s frontend."),
        ];
    }

    public event Action<IReadOnlyDictionary<int, string>>? NamesApplied;

    public IReadOnlyList<VoiceprintBackendOption> BackendOptions { get; }
    public ObservableCollection<VoiceprintProfileViewModel> Profiles { get; } = new();
    public ObservableCollection<ResolvedSpeakerViewModel> CurrentSpeakers { get; } = new();

    public VoiceprintBackendOption SelectedBackendOption
    {
        get => BackendOptions.FirstOrDefault(option => option.Value == Backend) ?? BackendOptions[0];
        set
        {
            if (value is not null)
            {
                Backend = value.Value;
            }
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnrollCommand))]
    [NotifyCanExecuteChangedFor(nameof(IdentifyCurrentCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearAllCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStatus))]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _enrollmentName = string.Empty;

    [ObservableProperty]
    private string _enrollmentAudioPath = string.Empty;

    [ObservableProperty]
    private VoiceprintBackend _backend;

    [ObservableProperty]
    private string _modelPath = string.Empty;

    [ObservableProperty]
    private string _modelId = string.Empty;

    [ObservableProperty]
    private string _modelSha256 = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearAllCommand))]
    private bool _hasAdditionalVoiceData;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveAllLabel))]
    private bool _confirmClearAll;

    // Bound from VoicesView.axaml; a static member is not reachable through the DataContext.
    public bool ShowStatus => StatusMessage.Length > 0; // NOSONAR S2325
    public bool HasProfiles => Profiles.Count > 0;
    // Reads the generated ModelPath instance property; it cannot be static.
    public bool HasVoiceModel => !string.IsNullOrWhiteSpace(ModelPath); // NOSONAR S2325
    public bool NeedsVoiceModel => !HasVoiceModel;
    public bool HasCurrentResult => _currentResult is { } result
        && (result.SpeakerSegments.Any(turn => turn.SpeakerId != 0)
            || result.Segments.Any(segment => segment.SpeakerId != 0));
    public bool HasCurrentSpeakers => CurrentSpeakers.Count > 0;
    public bool HasResolution => CurrentSpeakers.Count > 0;
    public int RecognizedCount => CurrentSpeakers.Count(row => row.IsKnown);
    public int PossibleCount => CurrentSpeakers.Count(row => row.IsAmbiguous);
    public int UnknownCount => CurrentSpeakers.Count(row => !row.IsKnown && !row.IsAmbiguous);
    public string ResolutionSummary => HasResolution
        ? $"{RecognizedCount} recognized · {PossibleCount} possible · {UnknownCount} not recognized"
        : "No identification has run for this transcript yet.";
    public string CurrentAudioName => string.IsNullOrEmpty(_currentAudioPath)
        ? "No transcript open"
        : Path.GetFileName(_currentAudioPath);
    // Bound from VoicesView.axaml; a static member is not reachable through the DataContext.
    public string RemoveAllLabel => ConfirmClearAll ? "Confirm delete all" : "Delete all voices"; // NOSONAR S2325
    // Reads the generated Backend/ModelPath/ModelId instance properties; it cannot be static.
    public VoiceprintSettings CurrentSettings => new(Backend, ModelPath.Trim(), ModelId.Trim(), NullIfBlank(ModelSha256)); // NOSONAR S2325

    public string SettingsProblem
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ModelPath))
            {
                return "Choose a local speaker model to enable voice enrollment and recognition.";
            }

            if (string.IsNullOrWhiteSpace(ModelId))
            {
                return "The speaker model needs a stable model id.";
            }

            if (!HasCurrentResult)
            {
                return "Open or finish a transcript with speaker labels or turns to identify its speakers.";
            }

            return string.Empty;
        }
    }

    // Bound from VoicesView.axaml; a static member is not reachable through the DataContext.
    public bool CanEnroll => !IsBusy // NOSONAR S2325
        && !string.IsNullOrWhiteSpace(EnrollmentName)
        && !string.IsNullOrWhiteSpace(EnrollmentAudioPath)
        && !string.IsNullOrWhiteSpace(ModelPath)
        && !string.IsNullOrWhiteSpace(ModelId);

    public bool CanIdentify => !IsBusy && SettingsProblem.Length == 0;
    public bool CanClearAll => !IsBusy && (HasProfiles || HasAdditionalVoiceData);

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEnroll));
        OnPropertyChanged(nameof(CanIdentify));
        OnPropertyChanged(nameof(CanClearAll));
    }

    partial void OnEnrollmentNameChanged(string value) => OnPropertyChanged(nameof(CanEnroll));
    partial void OnEnrollmentAudioPathChanged(string value) => OnPropertyChanged(nameof(CanEnroll));

    partial void OnBackendChanged(VoiceprintBackend value)
    {
        if (string.IsNullOrWhiteSpace(ModelId) || ModelId == VoiceprintSettings.DefaultModelId(_lastBackend))
        {
            ModelId = VoiceprintSettings.DefaultModelId(value);
        }

        _lastBackend = value;
        PersistSettings();
        OnPropertyChanged(nameof(SelectedBackendOption));
        OnPropertyChanged(nameof(SettingsProblem));
        OnPropertyChanged(nameof(CanEnroll));
        OnPropertyChanged(nameof(CanIdentify));
    }

    partial void OnModelPathChanged(string value)
    {
        PersistSettings();
        OnPropertyChanged(nameof(HasVoiceModel));
        OnPropertyChanged(nameof(NeedsVoiceModel));
        OnPropertyChanged(nameof(SettingsProblem));
        OnPropertyChanged(nameof(CanEnroll));
        OnPropertyChanged(nameof(CanIdentify));
    }

    partial void OnModelIdChanged(string value)
    {
        PersistSettings();
        OnPropertyChanged(nameof(SettingsProblem));
        OnPropertyChanged(nameof(CanEnroll));
        OnPropertyChanged(nameof(CanIdentify));
    }

    partial void OnModelSha256Changed(string value) => PersistSettings();

    /// <summary>Loads the saved voices once when the tab is first shown.</summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await RefreshCommand.ExecuteAsync(null);
    }

    /// <summary>Replaces the transcript whose speakers may be identified.</summary>
    public void SetCurrentResult(TranscriptionResult? result, string audioPath)
    {
        Interlocked.Increment(ref _resolutionEpoch);
        _resolutionCancellation?.Cancel();
        _currentResult = result;
        _currentAudioPath = audioPath ?? string.Empty;
        CurrentSpeakers.Clear();
        OnPropertyChanged(nameof(HasCurrentResult));
        OnPropertyChanged(nameof(HasCurrentSpeakers));
        OnPropertyChanged(nameof(HasResolution));
        OnPropertyChanged(nameof(CurrentAudioName));
        OnPropertyChanged(nameof(ResolutionSummary));
        OnPropertyChanged(nameof(SettingsProblem));
        OnPropertyChanged(nameof(CanIdentify));
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            IReadOnlyList<VoiceprintProfile> profiles = await _service.LoadProfilesAsync(CancellationToken.None).ConfigureAwait(true);
            HasAdditionalVoiceData = await _service.HasStoredDataAsync(CancellationToken.None).ConfigureAwait(true);
            Profiles.Clear();
            foreach (VoiceprintProfile profile in profiles)
            {
                Profiles.Add(new VoiceprintProfileViewModel(profile));
            }

            OnPropertyChanged(nameof(HasProfiles));
            OnPropertyChanged(nameof(CanClearAll));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Saved voices could not be read: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task EnrollAsync()
    {
        if (!CanEnroll)
        {
            StatusMessage = "Enter a name and choose a voice sample and model first.";
            return;
        }

        if (NameExists(EnrollmentName))
        {
            StatusMessage = "A voice with that name is already saved. Use a distinct name or remove the existing voice first.";
            return;
        }

        IsBusy = true;
        StatusMessage = "Creating a local voice embedding…";
        try
        {
            VoiceprintProfile profile = await _service.EnrollFileAsync(
                EnrollmentName,
                EnrollmentAudioPath,
                CurrentSettings).ConfigureAwait(true);
            UpsertProfile(profile);
            EnrollmentName = string.Empty;
            EnrollmentAudioPath = string.Empty;
            StatusMessage = $"{profile.DisplayName} was added. Raw audio was not copied.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"The voice could not be saved: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task IdentifyCurrentAsync()
    {
        if (!CanIdentify || _currentResult is null)
        {
            StatusMessage = SettingsProblem;
            return;
        }

        int epoch = Interlocked.Increment(ref _resolutionEpoch);
        using var cancellation = new CancellationTokenSource();
        _resolutionCancellation = cancellation;
        IsBusy = true;
        try
        {
            await ResolveCurrentCoreAsync(epoch, cancellation.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (epoch != Volatile.Read(ref _resolutionEpoch))
        {
            // A different transcript is now open. Its empty state is already on screen.
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Speaker identification was cancelled.";
        }
        catch (Exception ex)
        {
            if (epoch == Volatile.Read(ref _resolutionEpoch))
            {
                CurrentSpeakers.Clear();
                OnResolutionChanged();
                StatusMessage = $"Speakers could not be identified: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_resolutionCancellation, cancellation))
            {
                _resolutionCancellation = null;
                IsBusy = false;
            }
        }
    }

    [RelayCommand]
    private void ApplyKnownNames()
    {
        Dictionary<int, string> names = CurrentSpeakers
            .Where(row => row.IsKnown && !string.IsNullOrWhiteSpace(row.DisplayName))
            .ToDictionary(row => row.SpeakerId, row => row.DisplayName!.Trim());
        if (names.Count == 0)
        {
            StatusMessage = "There are no recognized names to apply. Possible and unknown speakers stay unnamed.";
            return;
        }

        NamesApplied?.Invoke(names);
        StatusMessage = $"{names.Count} recognized name(s) will be used by exports. The raw transcript is unchanged.";
    }

    /// <summary>
    /// Plays the longest speaker turn for one row, so the reader can hear the
    /// voice before naming it. It reads the transcript's own speaker rows and
    /// the original audio; nothing is stored.
    /// </summary>
    [RelayCommand]
    private void PlaySpeaker(ResolvedSpeakerViewModel? speaker)
    {
        if (speaker is null)
        {
            return;
        }

        if (_currentResult is null || string.IsNullOrEmpty(_currentAudioPath))
        {
            StatusMessage = "Cannot play a speaker sample: no transcript is open.";
            return;
        }

        var turn = _currentResult.SpeakerSegments
            .Where(item => item.SpeakerId == speaker.SpeakerId)
            .OrderByDescending(item => item.End - item.Start)
            .FirstOrDefault();
        if (turn is null)
        {
            StatusMessage = $"Cannot play {speaker.SpeakerLabel}: the transcript has no speaker turn for it.";
            return;
        }

        StatusMessage = _segmentPlayer.TryPlay(_currentAudioPath, turn.Start, turn.End, out string? error)
            ? $"Playing a sample of {speaker.SpeakerLabel}."
            : $"Cannot play {speaker.SpeakerLabel}: {error}";
    }

    [RelayCommand]
    private async Task SaveSpeakerAsync(ResolvedSpeakerViewModel? speaker)
    {
        if (speaker is null)
        {
            return;
        }

        if (IsBusy || !speaker.CanSaveName || _currentResult is null)
        {
            return;
        }

        string displayName = speaker.NewName.Trim();
        if (NameExists(displayName))
        {
            StatusMessage = "A voice with that name is already saved. Use a distinct name or remove the existing voice first.";
            return;
        }

        int epoch = Volatile.Read(ref _resolutionEpoch);
        using var recheckCancellation = new CancellationTokenSource();
        _resolutionCancellation = recheckCancellation;
        IsBusy = true;
        try
        {
            VoiceprintProfile profile;
            try
            {
                profile = !string.IsNullOrWhiteSpace(speaker.UnknownId)
                    ? await _service.IdentifyUnknownAsync(speaker.UnknownId, displayName, recheckCancellation.Token).ConfigureAwait(true)
                    : await _service.EnrollSpeakerAsync(
                        _currentResult,
                        _currentAudioPath,
                        speaker.SpeakerId,
                        displayName,
                        CurrentSettings,
                        recheckCancellation.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (epoch != Volatile.Read(ref _resolutionEpoch))
            {
                StatusMessage = "The open transcript changed, so saving stopped.";
                return;
            }
            catch (Exception ex)
            {
                StatusMessage = $"This voice could not be saved: {ex.Message}";
                return;
            }

            UpsertProfile(profile);
            speaker.NewName = string.Empty;
            if (epoch != Volatile.Read(ref _resolutionEpoch))
            {
                StatusMessage = $"Voice saved as {profile.DisplayName}. The open transcript changed, so it was not rechecked.";
                return;
            }

            try
            {
                await ResolveCurrentCoreAsync(epoch, recheckCancellation.Token).ConfigureAwait(true);
                StatusMessage = epoch == Volatile.Read(ref _resolutionEpoch)
                    ? $"Voice saved as {profile.DisplayName}. Recognition was refreshed."
                    : $"Voice saved as {profile.DisplayName}. The open transcript changed during recheck.";
            }
            catch (OperationCanceledException) when (epoch != Volatile.Read(ref _resolutionEpoch))
            {
                StatusMessage = $"Voice saved as {profile.DisplayName}. The open transcript changed, so rechecking stopped.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Voice saved as {profile.DisplayName}, but recognition could not be refreshed: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_resolutionCancellation, recheckCancellation))
            {
                _resolutionCancellation = null;
            }

            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveProfileAsync(VoiceprintProfileViewModel? profile)
    {
        if (profile is null || IsBusy)
        {
            return;
        }

        if (!profile.ConfirmRemove)
        {
            profile.ConfirmRemove = true;
            return;
        }

        IsBusy = true;
        try
        {
            await _service.RemoveProfileAsync(profile.PersonId, CancellationToken.None).ConfigureAwait(true);
            Profiles.Remove(profile);
            CurrentSpeakers.Clear();
            OnResolutionChanged();
            OnPropertyChanged(nameof(HasProfiles));
            OnPropertyChanged(nameof(CanClearAll));
            StatusMessage = $"{profile.DisplayName} was removed from this device.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"The voice could not be removed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearAllAsync()
    {
        if ((!HasProfiles && !HasAdditionalVoiceData) || IsBusy)
        {
            return;
        }

        if (!ConfirmClearAll)
        {
            ConfirmClearAll = true;
            return;
        }

        IsBusy = true;
        try
        {
            await _service.ClearAllAsync(CancellationToken.None).ConfigureAwait(true);
            Profiles.Clear();
            CurrentSpeakers.Clear();
            HasAdditionalVoiceData = false;
            ConfirmClearAll = false;
            OnResolutionChanged();
            StatusMessage = "All saved voices and anonymous voice clusters were deleted from this device.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Voice data could not be deleted completely: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ResolveCurrentCoreAsync(int epoch, CancellationToken cancellationToken)
    {
        if (_currentResult is null || epoch != Volatile.Read(ref _resolutionEpoch))
        {
            return;
        }

        TranscriptionResult result = _currentResult;
        string audioPath = _currentAudioPath;
        VoiceprintSettings settings = CurrentSettings;
        StatusMessage = "Loading the local voice model…";
        var progress = new Progress<string>(message =>
        {
            if (epoch == Volatile.Read(ref _resolutionEpoch))
            {
                StatusMessage = message;
            }
        });
        VoiceResolutionResult resolution = await _service.ResolveAsync(
            result,
            audioPath,
            settings,
            progress,
            cancellationToken).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        if (epoch != Volatile.Read(ref _resolutionEpoch))
        {
            return;
        }

        HasAdditionalVoiceData = true;
        CurrentSpeakers.Clear();
        foreach (ResolvedSpeaker speaker in resolution.Speakers)
        {
            CurrentSpeakers.Add(new ResolvedSpeakerViewModel(speaker));
        }

        OnResolutionChanged();
        StatusMessage = $"{RecognizedCount} recognized, {PossibleCount} possible, {UnknownCount} not recognized. "
            + "Names are suggestions until you apply them.";
    }

    private void UpsertProfile(VoiceprintProfile profile)
    {
        VoiceprintProfileViewModel? existing = Profiles.FirstOrDefault(row => row.PersonId == profile.PersonId);
        if (existing is not null)
        {
            Profiles.Remove(existing);
        }

        Profiles.Add(new VoiceprintProfileViewModel(profile));
        var sorted = Profiles.OrderBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        Profiles.Clear();
        foreach (VoiceprintProfileViewModel row in sorted)
        {
            Profiles.Add(row);
        }

        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(CanClearAll));
    }

    private void OnResolutionChanged()
    {
        OnPropertyChanged(nameof(HasCurrentSpeakers));
        OnPropertyChanged(nameof(HasResolution));
        OnPropertyChanged(nameof(RecognizedCount));
        OnPropertyChanged(nameof(PossibleCount));
        OnPropertyChanged(nameof(UnknownCount));
        OnPropertyChanged(nameof(ResolutionSummary));
    }

    private bool NameExists(string displayName)
        => Profiles.Any(profile => string.Equals(profile.DisplayName, displayName.Trim(), StringComparison.OrdinalIgnoreCase));

    private void PersistSettings()
    {
        if (_rememberSelection)
        {
            UiSettings.SaveVoiceprintSettings(CurrentSettings);
        }
    }

    private static string? NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
