using CommunityToolkit.Mvvm.ComponentModel;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;

namespace TranscribeCppSharp.UI.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    /// <summary>
    /// Index of the Transcription tab, mirroring the order MainWindow.axaml declares.
    /// </summary>
    public const int TranscriptionTabIndex = 0;

    /// <summary>
    /// Index of the Models tab, mirroring the order MainWindow.axaml declares.
    /// </summary>
    /// <remarks>
    /// Stated here rather than looked up, because the tabs are a fixed list. A test
    /// reads the header back at this index, so reordering the XAML without updating
    /// this constant fails the build's tests instead of quietly sending the reader
    /// to the Settings tab.
    /// </remarks>
    public const int ModelTabIndex = 4;

    /// <summary>Index of the Voices tab, before Settings.</summary>
    public const int VoicesTabIndex = 5;

    [ObservableProperty]
    private string _title = "TranscribeCppSharp";

    [ObservableProperty]
    private int _selectedTabIndex;

    public TranscriptionViewModel Transcription { get; }
    public StreamingViewModel Streaming { get; }
    public BatchViewModel Batch { get; }
    public ModelManagerViewModel ModelManager { get; }
    public SettingsViewModel Settings { get; }
    public HistoryViewModel History { get; }
    public VoicesViewModel Voices { get; }

    public MainWindowViewModel(
        TranscriptionViewModel transcription,
        StreamingViewModel streaming,
        BatchViewModel batch,
        ModelManagerViewModel modelManager,
        SettingsViewModel settings,
        HistoryViewModel history,
        VoicesViewModel? voices = null)
    {
        Transcription = transcription;
        Streaming = streaming;
        Batch = batch;
        ModelManager = modelManager;
        Settings = settings;
        History = history;
        Voices = voices ?? transcription.Voices;

        // The three pickers each offer a way out to the catalogue, and none of them
        // can reach the window — they are constructed before it and hold no reference
        // to it. The event is what carries "take me to the models, for this task"
        // upward, so the decision about which tab and which preset stays in one place.
        Transcription.OpenModelsForTaskRequested += ShowModelsForTask;
        Transcription.OpenVoicesRequested += ShowVoices;
        Streaming.OpenModelsForTaskRequested += ShowModelsForTask;
        Batch.OpenModelsForTaskRequested += ShowModelsForTask;

        // Opening a saved run is the window's job: the History tab does not hold the
        // Transcription tab, and the tab switch is the same decision as the one above.
        History.OpenRequested += OpenHistoryEntry;
    }

    /// <summary>
    /// Re-reads what is on disk every time the reader moves between tabs.
    /// </summary>
    /// <remarks>
    /// Downloads and deletes happen in the Models tab, while the three pickers are
    /// built once when the window opens. Without this, the guidance under each picker
    /// would point at a download that never appears — the loop it opens would not
    /// close. It runs on every switch rather than only entering Models, so coming
    /// back from it is covered too, and it costs one <c>File.Exists</c> per catalogue
    /// entry. The History tab is re-read the same way, because a run saves an entry
    /// while that tab is not visible.
    /// </remarks>
    partial void OnSelectedTabIndexChanged(int value)
    {
        Transcription.RefreshModels();
        Streaming.RefreshModels();
        Batch.RefreshModels();
        History.Refresh();
    }

    // Subscribed as an instance event handler above; a static method cannot write SelectedTabIndex.
    private void ShowVoices() => SelectedTabIndex = VoicesTabIndex; // NOSONAR S2325

    /// <summary>
    /// Opens the catalogue already narrowed to the task a Get more… button came
    /// from. The preset is visible in the Models tab as a banner and can be
    /// cleared in one click; the other filters are cleared so a previous search
    /// or "on disk only" cannot hide the answer.
    /// </summary>
    private void ShowModelsForTask(ModelTaskContext context)
    {
        ModelManager.ApplyTaskContext(context);
        SelectedTabIndex = ModelTabIndex;
    }

    /// <summary>
    /// Loads a saved run and shows it in the Transcription tab. A file that has been
    /// deleted or damaged is reported and dropped from the list instead of opening an
    /// empty tab.
    /// </summary>
    private void OpenHistoryEntry(HistoryEntry entry)
    {
        TranscriptionResult? result = TranscriptionHistory.Load(entry);
        if (result is null)
        {
            // Refresh overwrites the status line, so rebuild the list first and
            // put the failure message back afterwards.
            History.Refresh();
            History.StatusMessage = "That entry could not be read; it may have been deleted or damaged.";
            return;
        }

        Transcription.Restore(result, entry);
        SelectedTabIndex = TranscriptionTabIndex;
    }
}
