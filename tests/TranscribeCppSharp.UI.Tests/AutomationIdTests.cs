using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using TranscribeCppSharp.UI.ViewModels;
using TranscribeCppSharp.UI.Views;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// Reads AutomationProperties back from the controls. A screenshot cannot show
/// an automation id (it changes no pixel), so these tests are the only place
/// the ids are actually observed.
/// </summary>
public class AutomationIdTests
{
    private static readonly string[] TranscriptionIds =
    [
        "transcription-audio-path",
        "transcription-audio-problem",
        "transcription-audio-hint",
        "transcription-browse-audio",
        "transcription-goal",
        "transcription-goal-description",
        "transcription-goal-model-hint",
        "transcription-pipeline",
        "transcription-model",
        "transcription-model-hint",
        "transcription-get-models",
        "transcription-run-summary",
        "transcription-speakers",
        "transcription-get-diarizer",
        "transcription-capability-status",
        "transcription-roles",
        "transcription-allowed-languages",
        "transcription-vocabulary",
        "transcription-transcript-style",
        "transcription-langid-grid",
        "transcription-vad-grid",
        "transcription-speakers-grid",
        "transcription-language",
        "transcription-threads",
        "transcription-kv-type",
        "transcription-context-size",
        "transcription-whisper-prompt",
        "transcription-whisper-temperature",
        "transcription-task",
        "transcription-target-language",
        "transcription-window-seconds",
        "transcription-window-hint",
        "transcription-auto-adjust-window",
        "transcription-advanced",
        "transcription-vad",
        "transcription-vad-model",
        "transcription-get-vad",
        "transcription-diarizer",
        "transcription-diarizer-plan",
        "transcription-result-speakers-note",
        "transcription-diarizer-language-warning",
        "transcription-diarizer-unavailable",
        "transcription-spec-k-drafts",
        "transcription-keep-special-tags",
        "transcription-run",
        "transcription-run-blocked",
        "transcription-cancel",
        "transcription-progress-card",
        "transcription-progress-note",
        "transcription-elapsed",
        "transcription-remaining",
        "transcription-export",
        "transcription-copy",
        "transcription-export-options",
        "transcription-timestamp-interval",
        "transcription-mark-pauses",
        "transcription-pause-threshold",
        "transcription-speaker-names",
        "transcription-voice-actions",
        "transcription-choose-voice-model",
        "transcription-identify-voices",
        "transcription-open-voices",
        "transcription-apply-voice-names",
        "transcription-progress",
        "transcription-progress-stage",
        "transcription-progress-percent",
        "transcription-status",
        "transcription-copy-error",
        "transcription-live-text",
        "transcription-memory-warning",
        "transcription-probe-memory",
        "transcription-probe-result",
        "transcription-text",
        "transcription-search",
        "transcription-find-next",
        "transcription-copy-timestamps",
        "transcription-results",
        "transcription-review-hint",
        "transcription-segments-grid",
        "transcription-waveform-card",
        "transcription-waveform",
        "transcription-waveform-status",
        "transcription-stop-playback",
    ];

    private static readonly string[] StreamingIds =
    [
        "streaming-model",
        "streaming-model-hint",
        "streaming-get-models",
        "streaming-capability-status",
        "streaming-options",
        "streaming-commit-policy",
        "streaming-stable-prefix-agreement",
        "streaming-utterance-seconds",
        "streaming-block-pause",
        "streaming-family-extensions",
        "streaming-moonshine-interval",
        "streaming-parakeet-att-right",
        "streaming-parakeet-left",
        "streaming-parakeet-chunk",
        "streaming-parakeet-right",
        "streaming-voxtral-delay-tokens",
        "streaming-voxtral-interval",
        "streaming-extensions-reset",
        "streaming-start",
        "streaming-stop",
        "streaming-clear",
        "streaming-copy",
        "streaming-copy-block",
        "streaming-support-hint",
        "streaming-status",
        "streaming-level",
        "streaming-transcript",
        "streaming-transcript-hint",
    ];

    private static readonly string[] BatchIds =
    [
        "batch-model",
        "batch-model-hint",
        "batch-get-models",
        "batch-language",
        "batch-add-files",
        "batch-clear",
        "batch-run",
        "batch-cancel",
        "batch-export",
        "batch-current-file-step",
        "batch-current-file",
        "batch-current-file-status",
        "batch-progress",
        "batch-status",
        "batch-results",
    ];

    private static readonly string[] HistoryIds =
    [
        "history-intro",
        "history-refresh",
        "history-open",
        "history-delete",
        "history-delete-all",
        "history-open-folder",
        "history-confirm-panel",
        "history-confirm",
        "history-cancel",
        "history-path",
        "history-grid",
        "history-status",
    ];

    private static readonly string[] VoicesIds =
    [
        "voices-privacy",
        "voices-model",
        "voices-model-backend",
        "voices-model-path",
        "voices-browse-model",
        "voices-model-id",
        "voices-model-sha",
        "voices-enrollment",
        "voices-enrollment-name",
        "voices-enrollment-audio",
        "voices-browse-enrollment",
        "voices-enroll",
        "voices-current",
        "voices-current-file",
        "voices-identify",
        "voices-settings-problem",
        "voices-status",
        "voices-resolution-summary",
        "voices-resolution",
        "voices-apply-names",
        "voices-profiles",
        "voices-refresh",
        "voices-delete-all",
    ];

    private static readonly string[] SettingsIds =
    [        "settings-backend",
        "settings-device",
        "settings-apply-note",
        "settings-cache-directory",
        "settings-backend-version",
        "settings-backend-error",
        "settings-backend-hint",
        "settings-backend-target",
        "settings-refresh-devices",
        "settings-devices",
        "settings-devices-note",
        "settings-about",
        "settings-app-version",
    ];

    private static readonly string[] ModelManagerStaticIds =
    [
        "models-filter",
        "models-downloaded-only",
        "models-commercial-only",
        "models-size-filter",
        "models-license-filter",
        "models-language-filter",
        "models-feature-filter",
        "models-role-filter",
        "models-task-context",
        "models-task-context-summary",
        "models-task-context-clear",
        "models-clear-filters",
        "models-sort-name",
        "models-sort-size",
        "models-sort-speed",
        "models-benchmark-audio",
        "models-benchmark-seconds",
        "models-benchmark-backend",
        "models-benchmark-all",
        "models-grid",
        "models-detail",
        "models-detail-hint",
        "models-role-detail",
        "models-headline-accuracy",
        "models-refresh",
        "models-cancel-download",
        "models-delete-all",
        "models-check-diarization",
    ];

    [AvaloniaFact]
    public void TranscriptionViewExposesItsIds()
        => AssertIds(new TranscriptionView(), TranscriptionIds);

    [AvaloniaFact]
    public void StreamingViewExposesItsIds()
        => AssertIds(new StreamingView(), StreamingIds);

    [AvaloniaFact]
    public void BatchViewExposesItsIds()
        => AssertIds(new BatchView(), BatchIds);

    [AvaloniaFact]
    public void HistoryViewExposesItsIds()
        => AssertIds(new HistoryView(), HistoryIds);

    [AvaloniaFact]
    public void VoicesViewExposesItsIds()
        => AssertIds(new VoicesView(), VoicesIds);

    [AvaloniaFact]
    public void SettingsViewExposesItsIds()
        => AssertIds(new SettingsView(), SettingsIds);

    [AvaloniaFact]
    public void ModelManagerViewExposesItsStaticIds()
        => AssertIds(new ModelManagerView(), ModelManagerStaticIds);

    /// <summary>
    /// The per-row buttons get their id from the row's alias through
    /// RowIdConverter, not from XAML. Realizing the rows needs a DataContext and
    /// a shown window, so this is the one test that exercises the binding and
    /// not just the converter.
    /// </summary>
    [AvaloniaFact]
    public void ModelManagerRowsExposeOneIdPerAliasAndAction()
    {
        var view = new ModelManagerView { DataContext = new ModelManagerViewModel() };
        var window = new Window { Content = view, Width = 1100, Height = 720 };
        window.Show();

        var ids = window.GetVisualDescendants()
            .OfType<Control>()
            .Select(AutomationProperties.GetAutomationId)
            .Where(id => !string.IsNullOrEmpty(id))
            .Cast<string>()
            .ToList();

        var downloadIds = ids.Where(id => id.StartsWith("models-download-", StringComparison.Ordinal)).ToList();
        var measureIds = ids.Where(id => id.StartsWith("models-measure-", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(downloadIds);
        Assert.NotEmpty(measureIds);
        Assert.Equal(downloadIds.Count, downloadIds.Distinct().Count());
        Assert.Equal(measureIds.Count, measureIds.Distinct().Count());
    }

    private static void AssertIds(Control view, IReadOnlyCollection<string> expected)
    {
        var actual = view.GetLogicalDescendants()
            .OfType<Control>()
            .Select(AutomationProperties.GetAutomationId)
            .Where(id => !string.IsNullOrEmpty(id))
            .Cast<string>()
            .ToHashSet();

        string[] missing = expected.Where(id => !actual.Contains(id)).ToArray();
        string[] extra = actual.Where(id => !expected.Contains(id)).ToArray();

        Assert.True(missing.Length == 0 && extra.Length == 0,
            $"missing=[{string.Join(", ", missing)}] extra=[{string.Join(", ", extra)}]");
    }
}
