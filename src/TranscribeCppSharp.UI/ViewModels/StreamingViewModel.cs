using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.SharedSource;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;

namespace TranscribeCppSharp.UI.ViewModels;

public partial class StreamingViewModel : ObservableObject, IDisposable
{
    private readonly ITranscriptionService _transcriptionService;

    private readonly SettingsViewModel _settings;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    private readonly ModelCapabilityCache _capabilityCache;
    private ModelCapabilitySnapshot? _selectedCapabilities;

    /// <summary>The alias <see cref="_selectedCapabilities"/> belongs to, so a stale
    /// snapshot is never read as the current model's answer.</summary>
    private string? _capabilitiesAlias;

    private bool _probing;
    private string? _pendingProbeAlias;

    /// <summary>How many characters of the stream's committed text are hidden
    /// because the reader cleared the text. The native committed prefix is
    /// append-only, so everything before this offset is what the reader asked
    /// not to see again.</summary>
    private int _committedOffset;

    /// <summary>The stream's committed text as last reported. Kept so
    /// <see cref="ClearText"/> can measure how much to hide without reading the
    /// native stream, whose prefix only ever grows.</summary>
    private string _rawCommittedText = string.Empty;

    /// <summary>
    /// Offsets into the raw committed text where a block starts. The first is
    /// always 0; a pause reported by the service adds the committed length at
    /// that point. In raw coordinates so they stay valid across
    /// <see cref="ClearText"/>, which only moves <see cref="_committedOffset"/>.
    /// </summary>
    private readonly List<int> _blockStarts = [0];

    /// <summary>How many aliases are on disk, streamable or not, for the picker
    /// hint: it says how many of them the picker can offer.</summary>
    private int _onDiskCount;

    [ObservableProperty]
    private string _modelAlias = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartStreaming))]
    [NotifyPropertyChangedFor(nameof(EmptyTranscriptHint))]
    private bool _isStreaming;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyText))]
    [NotifyPropertyChangedFor(nameof(IsTranscriptEmpty))]
    [NotifyPropertyChangedFor(nameof(EmptyTranscriptHint))]
    private string _committedText = string.Empty;

    /// <summary>
    /// The visible committed text split at pauses in speech. Always holds at
    /// least one block when committed text is visible, and an empty list when
    /// there is none. For a single block this is just the committed text.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyBlock))]
    private IReadOnlyList<string> _committedBlocks = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyText))]
    [NotifyPropertyChangedFor(nameof(IsTranscriptEmpty))]
    [NotifyPropertyChangedFor(nameof(EmptyTranscriptHint))]
    private string _tentativeText = string.Empty;

    /// <summary>
    /// Input level of the captured microphone audio, 0..1, as reported by the
    /// service. Display only: it shows that capture is alive and hearing sound.
    /// </summary>
    [ObservableProperty]
    private double _audioLevel;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <summary>True while the selected model is being loaded to read its capabilities.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartStreaming))]
    private bool _isCheckingCapabilities;

    /// <summary>What the capability check is doing, or why options are unfiltered.</summary>
    [ObservableProperty]
    private string _capabilityStatus = string.Empty;

    [ObservableProperty]
    private ObservableCollection<string> _availableModels = new();

    [ObservableProperty]
    private StreamCommitPolicy _selectedCommitPolicy = StreamCommitPolicy.StreamCommitAuto;

    [ObservableProperty]
    private int? _stablePrefixAgreement;

    /// <summary>
    /// Seconds of audio per utterance before the stream is closed and a new one
    /// started on the same stream. This bounds the native working set, which
    /// otherwise grows with how long the stream has run; the cost is the model's
    /// audio context across the boundary. 0 keeps one utterance for the whole
    /// session, which is what the tab did before this existed.
    /// </summary>
    [ObservableProperty]
    private int _utteranceSeconds = 30;

    /// <summary>
    /// Seconds of silence after speech that start a new block when speech
    /// resumes. 0 disables block splitting, leaving one block for the run.
    /// </summary>
    [ObservableProperty]
    private double _blockPauseSeconds = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyStreamingExtension))]
    private int? _moonshineMinDecodeIntervalMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyStreamingExtension))]
    private int? _parakeetAttContextRight;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyStreamingExtension))]
    private int? _parakeetLeftMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyStreamingExtension))]
    private int? _parakeetChunkMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyStreamingExtension))]
    private int? _parakeetRightMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyStreamingExtension))]
    private int? _voxtralNumDelayTokens;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyStreamingExtension))]
    private int? _voxtralMinDecodeIntervalMs;

    public ObservableCollection<StreamCommitPolicy> AvailableCommitPolicies { get; } = new()
    {
        StreamCommitPolicy.StreamCommitAuto,
        StreamCommitPolicy.StreamCommitOnFinalize,
        StreamCommitPolicy.StreamCommitStablePrefix,
    };

    /// <summary>Whether the family-extension group applies to the selected model.</summary>
    public bool ShowFamilyExtensions => ModelOptionVisibility.ShowStreamingExtensions(_selectedCapabilities);

    /// <summary>Whether the Moonshine extension applies.</summary>
    public bool ShowMoonshineExtensions => ModelOptionVisibility.ShowMoonshineExtensions(_selectedCapabilities);

    /// <summary>Whether the Parakeet extensions apply.</summary>
    public bool ShowParakeetExtensions => ModelOptionVisibility.ShowParakeetExtensions(_selectedCapabilities);

    /// <summary>Whether the Voxtral realtime extensions apply.</summary>
    public bool ShowVoxtralExtensions => ModelOptionVisibility.ShowVoxtralExtensions(_selectedCapabilities);

    /// <summary>
    /// Whether any family-extension field is set, which is what Reset clears.
    /// </summary>
    /// <remarks>
    /// An empty field is not "off": the extension is left off the run entirely, so
    /// the model's own default applies. That is what the fields start at, and what
    /// Reset returns them to — which is why Reset has something to do.
    /// </remarks>
    // Bound from StreamingView.axaml; a static member is not reachable through the DataContext.
    public bool HasAnyStreamingExtension // NOSONAR S2325
        => MoonshineMinDecodeIntervalMs.HasValue
        || ParakeetAttContextRight.HasValue
        || ParakeetLeftMs.HasValue
        || ParakeetChunkMs.HasValue
        || ParakeetRightMs.HasValue
        || VoxtralNumDelayTokens.HasValue
        || VoxtralMinDecodeIntervalMs.HasValue;

    /// <summary>
    /// The one-line summary in the Options expander's header, so the settings
    /// that are in effect stay readable while the expander is collapsed.
    /// </summary>
    // Reads the generated option properties; it cannot be static.
    public string OptionsSummary // NOSONAR S2325
    {
        get
        {
            string policy = SelectedCommitPolicy switch
            {
                StreamCommitPolicy.StreamCommitOnFinalize => "On Finalize",
                StreamCommitPolicy.StreamCommitStablePrefix => "Stable Prefix",
                _ => "Auto",
            };
            string pause = BlockPauseSeconds <= 0
                ? "off"
                : BlockPauseSeconds.ToString("0.###", CultureInfo.InvariantCulture) + " s";
            string extensions = HasAnyStreamingExtension ? " · family extensions set" : string.Empty;
            return $"Options — commit: {policy} · utterance: {UtteranceSeconds} s · block pause: {pause}{extensions}";
        }
    }

    /// <summary>
    /// Clears every family-extension field, so the run carries no extension and each
    /// model uses its own default.
    /// </summary>
    [RelayCommand]
    private void ResetExtensions()
    {
        MoonshineMinDecodeIntervalMs = null;
        ParakeetAttContextRight = null;
        ParakeetLeftMs = null;
        ParakeetChunkMs = null;
        ParakeetRightMs = null;
        VoxtralNumDelayTokens = null;
        VoxtralMinDecodeIntervalMs = null;
    }

    /// <summary>False while streaming, while a capability check runs, with no
    /// streamable model on disk, or when the selected model cannot stream.</summary>
    public bool CanStartStreaming
        => HasStreamableModels && !IsStreaming && !IsCheckingCapabilities && SelectedModelStreams;

    /// <summary>
    /// Whether the selected model can stream.
    /// </summary>
    /// <remarks>
    /// The loaded model answers when it has been checked on this machine; until
    /// then upstream's pinned catalog entry for the alias does, which is the same
    /// source the Models tab's capability filter reads. Both are real records, and
    /// neither is a guess. When neither has an answer — an alias with no catalog
    /// entry, or a probe that failed — the answer is yes: refusing on unknown
    /// would block a model that works.
    /// <para>
    /// The picker already leaves out the models upstream records as unable to
    /// stream, and — once this machine has read one — any it reports has no ASR
    /// stream (a diarizer such as Sortformer), so in practice this answers only
    /// during the window before a check comes back.
    /// </para>
    /// </remarks>
    public bool SelectedModelStreams
        => _selectedCapabilities is { } checkedHere
            && string.Equals(_capabilitiesAlias, ModelAlias, StringComparison.Ordinal)
            ? checkedHere.SupportsStreaming
            : DeclaredStreaming(ModelAlias);

    /// <summary>
    /// What sits under the picker when the selected model cannot stream, empty
    /// otherwise, so a disabled Start says why.
    /// </summary>
    public string StreamingSupportHint
        => SelectedModelStreams
            ? string.Empty
            : $"{ModelAlias} does not support streaming. Download a model that does — the Models tab can filter on the 'streaming' capability.";

    /// <summary>Upstream's declaration for an alias; true when it declares nothing.</summary>
    private static bool DeclaredStreaming(string alias)
    {
        Dictionary<string, UpstreamCatalog.Capability>? capabilities =
            UpstreamCatalog.Read(alias)?.Capabilities;

        if (capabilities is null
            || !capabilities.TryGetValue("streaming", out UpstreamCatalog.Capability? streaming))
        {
            return true;
        }

        return streaming.Supported;
    }

    /// <summary>
    /// Whether the picker should offer <paramref name="alias"/>.
    /// </summary>
    /// <remarks>
    /// This machine's answer wins once it has been read; until then upstream's
    /// declaration does. The two disagree for a model upstream marks as streaming
    /// that has no ASR stream to drive — Sortformer, whose streaming API is
    /// diarization, which this tab does not run. Reading the shared cache is what
    /// lets the picker drop such a model after it has been checked, and lets it
    /// use a check the Transcription tab already made.
    /// </remarks>
    private bool MayStream(string alias)
        => _capabilityCache.TryGet(alias, out ModelCapabilitySnapshot? known)
            ? known.SupportsStreaming
            : DeclaredStreaming(alias);

    /// <summary>Whether any downloaded model can stream, which is what the picker
    /// offers.</summary>
    // Reads the generated AvailableModels instance property; it cannot be static.
    public bool HasStreamableModels => AvailableModels.Count > 0; // NOSONAR S2325

    /// <summary>
    /// What sits under the model picker. Present even when the list is full: the
    /// route to the other models should not appear only once you have run out.
    /// </summary>
    public string ModelPickerHint
        => DownloadedModelCatalog.StreamingHint(AvailableModels.Count, _onDiskCount);

    /// <summary>Raised when the reader asks for models that can serve this tab.</summary>
    public event Action<ModelTaskContext>? OpenModelsForTaskRequested;

    /// <summary>The button under the picker. The window decides which tab that means.</summary>
    [RelayCommand]
    private void OpenModelManager()
        => OpenModelsForTaskRequested?.Invoke(new ModelTaskContext(
            "Streaming",
            ModelRole.Asr,
            RequiredFeature: ModelSuitability.StreamingCapability));

    public StreamingViewModel(
        ITranscriptionService transcriptionService,
        SettingsViewModel settings,
        ModelCapabilityCache capabilityCache)
    {
        _transcriptionService = transcriptionService;
        _settings = settings;
        _capabilityCache = capabilityCache;
        // The extension fields notify HasAnyStreamingExtension (generated); the
        // summary's "family extensions set" note is derived from it, so it has
        // to follow that notification too.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HasAnyStreamingExtension))
            {
                OnPropertyChanged(nameof(OptionsSummary));
            }
        };
        LoadModels();
        // The alias the picker settled on — the streaming model last run, else the
        // first offered — bounds the startup probe to a single model. A model not
        // on disk is not loaded.
        RequestCapabilityProbe(ModelAlias);
    }

    /// <summary>
    /// Rebuilds the picker from what is on disk and repairs the selection.
    /// </summary>
    /// <remarks>
    /// Only downloaded models that may stream are offered. The test is this
    /// machine's own answer when it has been read, otherwise upstream's pinned
    /// declaration — the same source the Models tab's capability filter reads —
    /// because asking each model would load every downloaded one. A model
    /// upstream records as unable to stream is left out; one it says nothing about
    /// is kept, because unknown is not a no. The two can disagree: upstream marks
    /// Sortformer as streaming, but that is its streaming <em>diarization</em> API,
    /// and this tab runs the ASR stream, which the loaded model reports it does not
    /// have — so once checked it drops out too (see <see cref="MayStream"/>).
    /// <para>
    /// The selection has to be repaired rather than left alone: the picker only
    /// offers downloaded models, so an alias that was deleted — or filtered out —
    /// would show as no selection while still starting a stream against it. The
    /// repaired selection is the streaming model this tab last ran when it is still
    /// offered, so reopening the app lands on the model you were using; see
    /// <see cref="DownloadedModelCatalog.Selection"/>.
    /// </para>
    /// </remarks>
    private void LoadModels()
    {
        IReadOnlyList<string> onDisk = DownloadedModelCatalog.Aliases();
        _onDiskCount = onDisk.Count;

        // See TranscriptionViewModel.LoadModels: capture before clearing so the
        // TwoWay ComboBox binding cannot null the alias mid-rebuild.
        string currentModelAlias = ModelAlias;

        AvailableModels.Clear();
        foreach (string alias in onDisk.Where(MayStream))
        {
            AvailableModels.Add(alias);
        }

        ModelAlias = DownloadedModelCatalog.Selection(
            currentModelAlias, AvailableModels, UiSettings.LastModel(UiSettings.StreamingTab));

        OnPropertyChanged(nameof(ModelPickerHint));
        OnPropertyChanged(nameof(HasStreamableModels));
        OnPropertyChanged(nameof(CanStartStreaming));
    }

    /// <summary>
    /// Re-reads the cache. Called when the reader comes back from the Models tab,
    /// which is where a download or a delete happens.
    /// </summary>
    public void RefreshModels() => LoadModels();

    partial void OnSelectedCommitPolicyChanged(StreamCommitPolicy value)
        => OnPropertyChanged(nameof(OptionsSummary));

    partial void OnUtteranceSecondsChanged(int value)
        => OnPropertyChanged(nameof(OptionsSummary));

    partial void OnBlockPauseSecondsChanged(double value)
        => OnPropertyChanged(nameof(OptionsSummary));

    // Any change to the visible committed text re-splits it into blocks, so a
    // pause boundary and the text it splits are never applied out of step.
    partial void OnCommittedTextChanged(string value) => RefreshBlocks();

    partial void OnModelAliasChanged(string value)
    {
        // The new alias answers for itself until a probe replaces it: the hint and
        // the button must not keep the previous model's verdict.
        OnPropertyChanged(nameof(SelectedModelStreams));
        OnPropertyChanged(nameof(StreamingSupportHint));
        OnPropertyChanged(nameof(CanStartStreaming));
        RequestCapabilityProbe(value);
    }

    /// <summary>
    /// Reads the capabilities of the selected model, once per alias. The answer
    /// is held by the shared <see cref="ModelCapabilityCache"/>, so the
    /// transcription tab and this one load the same model once between them.
    /// </summary>
    /// <remarks>
    /// Nothing is hidden for a model that was not checked: an unloaded model
    /// shows every extension, because a wrong guess would hide one that works.
    /// The architecture gates the family; <c>SupportsStreaming</c> gates the
    /// group, so an offline Parakeet (same architecture as a streaming one) does
    /// not show the buffered-streaming controls.
    /// </remarks>
    private void RequestCapabilityProbe(string alias)
    {
        if (_capabilityCache.TryGet(alias, out ModelCapabilitySnapshot? cached))
        {
            ApplyCapabilities(alias, cached);
            CapabilityStatus = string.Empty;
            return;
        }

        ModelDescriptor? descriptor = ModelStore.Catalog.FirstOrDefault(m => m.Alias == alias);
        if (descriptor is null || !ModelStore.IsCached(descriptor))
        {
            ApplyCapabilities(alias, null);
            CapabilityStatus = descriptor is null
                ? string.Empty
                : $"{alias} is not downloaded, so its capabilities are unknown. Every option is shown until it is checked.";
            return;
        }

        if (_probing)
        {
            _pendingProbeAlias = alias;
            return;
        }

        _ = ProbeAsync(alias, descriptor);
    }

    private async System.Threading.Tasks.Task ProbeAsync(string alias, ModelDescriptor descriptor)
    {
        _probing = true;
        IsCheckingCapabilities = true;
        CapabilityStatus = $"Checking what {alias} supports...";
        string path = ModelStore.CachedPath(descriptor);
        try
        {
            // The shared cache: another tab asking for the same alias joins this
            // load rather than starting a second one. The probe is not
            // cancellable — Model.Load takes no token, and this is not part of
            // the streaming scope that _cts governs.
            ModelCapabilitySnapshot snapshot = await _capabilityCache
                .GetAsync(alias, path).ConfigureAwait(true);

            if (string.Equals(ModelAlias, alias, StringComparison.Ordinal))
            {
                ApplyCapabilities(alias, snapshot);
                CapabilityStatus = string.Empty;

                // The machine disagrees with upstream's record: it has no ASR
                // stream to drive (Sortformer streams diarization, which this tab
                // does not run). Rebuild the picker, which now reads this answer
                // from the cache and leaves the model out, so the tab does not
                // offer a model it would then refuse.
                if (!snapshot.SupportsStreaming && AvailableModels.Contains(alias))
                {
                    LoadModels();
                }
            }
        }
        catch (Exception) when (!File.Exists(path))
        {
            // The model was removed after the picker listed it, so the load failed
            // on a file that is no longer there. That is not a capability failure
            // to log: re-read the cache so it drops out of the picker, rather than
            // writing a stack trace for a model the reader has already deleted.
            LoadModels();
        }
        catch (Exception ex)
        {
            UiLog.Failure($"capability probe for {alias}", ex);
            if (string.Equals(ModelAlias, alias, StringComparison.Ordinal))
            {
                ApplyCapabilities(alias, null);
                CapabilityStatus = $"Could not check {alias}: {ex.Message}. Every option is shown.";
            }
        }
        finally
        {
            _probing = false;
            IsCheckingCapabilities = false;

            string? pending = _pendingProbeAlias;
            _pendingProbeAlias = null;
            if (pending is not null && !string.Equals(pending, alias, StringComparison.Ordinal))
            {
                RequestCapabilityProbe(pending);
            }
        }
    }

    private void ApplyCapabilities(string alias, ModelCapabilitySnapshot? capabilities)
    {
        _selectedCapabilities = capabilities;
        _capabilitiesAlias = capabilities is null ? null : alias;
        OnPropertyChanged(nameof(ShowFamilyExtensions));
        OnPropertyChanged(nameof(ShowMoonshineExtensions));
        OnPropertyChanged(nameof(ShowParakeetExtensions));
        OnPropertyChanged(nameof(ShowVoxtralExtensions));
        OnPropertyChanged(nameof(SelectedModelStreams));
        OnPropertyChanged(nameof(StreamingSupportHint));
        OnPropertyChanged(nameof(CanStartStreaming));
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task StartStreamingAsync()
    {
        if (IsStreaming)
        {
            return;
        }

        // The button is disabled for this, but the command is the gate: a binding
        // that has not caught up must not reach the native library with a model it
        // will refuse.
        if (!SelectedModelStreams)
        {
            StatusMessage = $"{ModelAlias} does not support streaming. Pick a model that does.";
            return;
        }

        IsStreaming = true;
        // Loading the model (and starting the microphone) happens before the
        // first update arrives and can take a while on the first run, so the
        // status says what is happening instead of "Streaming..." with no sign
        // of life. It becomes "Listening" once the service yields text.
        StatusMessage = "Starting the model and microphone...";
        AudioLevel = 0;
        UiSettings.SetLastModel(UiSettings.StreamingTab, ModelAlias);
        CommittedText = string.Empty;
        TentativeText = string.Empty;
        _committedOffset = 0;
        _rawCommittedText = string.Empty;
        _blockStarts.Clear();
        _blockStarts.Add(0);
        RefreshBlocks();
        _cts = new CancellationTokenSource();
        bool listening = false;

        try
        {
            var options = new StreamOptions
            {
                // The backend and device chosen in Settings. These were
                // displayed but read by nothing, so the pickers did nothing.
                BackendRequest = _settings.SelectedBackend,
                Device = _settings.SelectedDevice,
                CommitPolicy = SelectedCommitPolicy,
                StablePrefixAgreement = (uint?)StablePrefixAgreement,
                UtteranceSeconds = UtteranceSeconds,
                BlockPauseSeconds = BlockPauseSeconds,
                MoonshineMinDecodeIntervalMs = MoonshineMinDecodeIntervalMs,
                ParakeetAttContextRight = ParakeetAttContextRight,
                ParakeetLeftMs = ParakeetLeftMs,
                ParakeetChunkMs = ParakeetChunkMs,
                ParakeetRightMs = ParakeetRightMs,
                VoxtralNumDelayTokens = VoxtralNumDelayTokens,
                VoxtralMinDecodeIntervalMs = VoxtralMinDecodeIntervalMs,
            };

            await foreach (var update in _transcriptionService.StreamTranscribeAsync(
                ModelAlias, options, _cts.Token).WithCancellation(_cts.Token))
            {
                _rawCommittedText = update.CommittedText;
                CommittedText = _rawCommittedText[Math.Min(_committedOffset, _rawCommittedText.Length)..];
                TentativeText = update.TentativeText;
                AudioLevel = update.AudioLevel;
                if (update.PauseBoundary && _rawCommittedText.Length > _blockStarts[^1])
                {
                    _blockStarts.Add(_rawCommittedText.Length);
                    RefreshBlocks();
                }

                if (!listening && !update.IsFinal)
                {
                    listening = true;
                    StatusMessage = "Listening — speak now.";
                }
            }

            StatusMessage = "Streaming complete.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Streaming cancelled.";
        }
        catch (Exception ex)
        {
            UiLog.Failure($"streaming start for {ModelAlias}", ex);
            StatusMessage = $"Error: {ex.Message} (logged to {UiLog.FilePath})";
        }
        finally
        {
            IsStreaming = false;
            AudioLevel = 0;
        }
    }

    [RelayCommand]
    private void StopStreaming()
    {
        _cts?.Cancel();
        StatusMessage = "Stopping...";
    }

    /// <summary>
    /// Whether there is anything in the transcript to copy.
    /// </summary>
    // Bound from StreamingView.axaml; a static member is not reachable through the DataContext.
    public bool CanCopyText // NOSONAR S2325
        => CommittedText.Length > 0 || TentativeText.Length > 0;

    /// <summary>Whether the transcript has no text yet, so the placeholder shows.</summary>
    // Bound from StreamingView.axaml; a static member is not reachable through the DataContext.
    public bool IsTranscriptEmpty // NOSONAR S2325
        => CommittedText.Length == 0 && TentativeText.Length == 0;

    /// <summary>
    /// What the empty transcript shows instead of blank space: what will appear
    /// there, and what to do about it, depending on whether a run is active.
    /// </summary>
    public string EmptyTranscriptHint
        => IsStreaming
            ? "Listening… the text appears here as you speak."
            : "Press Start and speak. The transcript appears here: final text is upright, and the tentative part the model may still revise is in italics.";

    /// <summary>Whether the per-block copy control has anything to offer.</summary>
    // Bound from StreamingView.axaml; a static member is not reachable through the DataContext.
    public bool CanCopyBlock // NOSONAR S2325
        => CommittedBlocks.Count > 0;

    /// <summary>
    /// The text a Copy command puts on the clipboard: the committed blocks
    /// separated by a blank line, then the tentative part joined to the last one.
    /// </summary>
    /// <remarks>
    /// This is the visible text, not the whole run: after Clear the hidden
    /// committed prefix stays hidden, so a copy is not a way to get it back. The
    /// tentative part is concatenated rather than separated by a newline because
    /// that is how the native stream composes its full text — it usually starts
    /// mid-word. A copy taken during a run therefore contains words the model may
    /// still revise; see the button's tooltip.
    /// </remarks>
    public string BuildCopyText()
        => CommittedBlocks.Count == 0
            ? CommittedText + TentativeText
            : string.Join("\n\n", CommittedBlocks) + TentativeText;

    /// <summary>
    /// Splits the visible committed text at the recorded block starts, mapped
    /// from raw offsets to offsets in <see cref="CommittedText"/>.
    /// </summary>
    private List<string> BuildCommittedBlocks()
    {
        string text = CommittedText;
        if (text.Length == 0)
        {
            return [];
        }

        var blocks = new List<string>();
        int start = 0;
        foreach (int rawStart in _blockStarts)
        {
            int offset = rawStart - _committedOffset;
            if (offset <= start || offset >= text.Length)
            {
                continue;
            }

            blocks.Add(text[start..offset]);
            start = offset;
        }

        blocks.Add(text[start..]);
        return blocks;
    }

    private void RefreshBlocks()
    {
        List<string> blocks = BuildCommittedBlocks();
        if (CommittedBlocks.Count == blocks.Count && CommittedBlocks.SequenceEqual(blocks))
        {
            return;
        }

        CommittedBlocks = blocks;
    }

    /// <summary>
    /// Empties the transcript. While streaming, only text produced after the
    /// click appears again: the native committed prefix is append-only, so what
    /// it holds when the reader clears is hidden up to that point. The native
    /// stream is not reset — the model keeps the audio context it has — so this
    /// is a display reset, not a new stream.
    /// </summary>
    [RelayCommand]
    private void ClearText()
    {
        _committedOffset = _rawCommittedText.Length;
        CommittedText = string.Empty;
        TentativeText = string.Empty;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing)
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }

        _disposed = true;
    }
}
