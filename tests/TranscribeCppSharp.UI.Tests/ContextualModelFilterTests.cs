using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using TranscribeCppSharp.UI.Views;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// The Get more… buttons open the Models tab already narrowed to the task they
/// belong to, and say so.
/// </summary>
/// <remarks>
/// A task is more than a role: the language the model must serve, whether
/// speaker labels need timestamps or native diarization, and an upstream
/// capability for Streaming all narrow what can actually be run. The preset is
/// a banner the reader can clear, not a hidden filter, and a multi-model task
/// names its other slots so the second model is one click away.
/// </remarks>
[Collection("UiGlobalState")]
public class ContextualModelFilterTests : IDisposable
{
    private readonly CacheRootScope _cache = new();
    private readonly UiSettingsScope _settings = new();

    public void Dispose()
    {
        _settings.Dispose();
        _cache.Dispose();
        GC.SuppressFinalize(this);
    }

    private static MainWindowViewModel Root()
    {
        var cache = new ModelCapabilityCache();
        return new MainWindowViewModel(
            new TranscriptionViewModel(
                new StubTranscriptionService(), new SettingsViewModel(), cache),
            new StreamingViewModel(
                new StubTranscriptionService(), new SettingsViewModel(), cache),
            new BatchViewModel(
                new StubTranscriptionService(), new SettingsViewModel()),
            new ModelManagerViewModel(),
            new SettingsViewModel(),
            new HistoryViewModel());
    }

    [Fact]
    public void TranscriptionGetMoreAppliesGoalLanguageAndSpeakerSuitability()
    {
        MainWindowViewModel root = Root();
        root.Transcription.Goal = TranscriptionGoal.TranscribeWithSpeakers;
        root.Transcription.Language = "fr";

        root.Transcription.OpenModelsForGoalCommand.Execute(null);

        Assert.Equal(MainWindowViewModel.ModelTabIndex, root.SelectedTabIndex);
        ModelManagerViewModel models = root.ModelManager;
        Assert.True(models.HasTaskContext);
        Assert.Equal("asr", models.RoleFilter?.Key);
        Assert.Contains("Speech to text + speakers", models.TaskContextSummary, StringComparison.Ordinal);
        Assert.Contains("language fr", models.TaskContextSummary, StringComparison.Ordinal);
        Assert.Contains("speaker attribution or timestamps", models.TaskContextSummary, StringComparison.Ordinal);
        Assert.Contains("task speech to text + speakers", models.ActiveFilterSummary, StringComparison.Ordinal);

        Assert.NotEmpty(models.VisibleModels);
        Assert.All(models.VisibleModels, m => Assert.Equal("asr", m.RoleKey));
        Assert.All(models.VisibleModels, m => Assert.True(
            ModelSuitability.ServesLanguage(m.Alias, "fr"), $"{m.Alias} does not serve fr"));
        Assert.All(models.VisibleModels, m => Assert.True(
            ModelSuitability.ServesSpeakers(m.Alias), $"{m.Alias} cannot produce speaker labels"));

        Assert.Contains(models.VisibleModels, m => m.Alias == "whisper-tiny");
        Assert.DoesNotContain(models.VisibleModels, m => m.Alias == "canary-1b");
        Assert.DoesNotContain(models.VisibleModels, m => m.Alias == "moonshine-tiny");
    }

    [Fact]
    public void MultiModelTaskOffersTheDiarizerCompanionAndSwitchesToIt()
    {
        MainWindowViewModel root = Root();
        root.Transcription.Goal = TranscriptionGoal.TranscribeWithSpeakers;

        root.Transcription.OpenModelsForGoalCommand.Execute(null);

        ModelManagerViewModel models = root.ModelManager;
        ModelTaskCompanion? diarizer = models.TaskContextCompanions
            .FirstOrDefault(c => c.RoleKey == "diarize");
        Assert.NotNull(diarizer);
        Assert.Equal("Show diarization models", diarizer!.ActionText);
        Assert.Contains("dedicated diarizer", diarizer.Hint, StringComparison.OrdinalIgnoreCase);

        models.ShowTaskCompanionCommand.Execute(diarizer);

        Assert.Equal("diarize", models.RoleFilter?.Key);
        Assert.Contains("Diarization for speaker labels", models.TaskContextSummary, StringComparison.Ordinal);
        Assert.NotEmpty(models.VisibleModels);
        Assert.All(models.VisibleModels, m => Assert.Equal("diarize", m.RoleKey));
        Assert.Contains(models.VisibleModels, m => m.Alias == "diar_streaming_sortformer_4spk-v2.1");
        Assert.DoesNotContain(models.VisibleModels, m => m.Alias == "whisper-tiny");
    }

    [Fact]
    public void TheDiarizerCompanionDependsOnWhetherTheFirstModelDiarizesItself()
    {
        MainWindowViewModel root = Root();
        root.Transcription.Goal = TranscriptionGoal.TranscribeWithSpeakers;

        // The first model reports that it attributes speakers itself: no second
        // diarizer is needed, so the companion offer goes away.
        root.Transcription.ApplyCapabilities(new ModelCapabilitySnapshot(
            Architecture: "moss",
            Variant: "test",
            Roles: TranscribeRole.Asr,
            SupportsTranslate: false,
            SupportsLanguageDetect: false,
            SupportsStreaming: false,
            SupportsSpecDecode: false,
            Features: new HashSet<Feature> { Feature.FeatureDiarization },
            Languages: ["en"],
            TranslateTargetLanguages: []));

        root.Transcription.OpenModelsForGoalCommand.Execute(null);

        Assert.True(root.Transcription.CanModelDiarize);
        Assert.DoesNotContain(root.ModelManager.TaskContextCompanions, c => c.RoleKey == "diarize");
    }

    [Fact]
    public void SkipSilenceAddsTheVadCompanion()
    {
        MainWindowViewModel root = Root();
        root.Transcription.UseVad = true;

        root.Transcription.OpenModelsForGoalCommand.Execute(null);

        ModelTaskCompanion? vad = root.ModelManager.TaskContextCompanions
            .FirstOrDefault(c => c.RoleKey == "vad");
        Assert.NotNull(vad);
        Assert.Contains("Skip silence", vad!.Hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StreamingGetMorePresetsTheStreamingCapabilityAndAsrRole()
    {
        MainWindowViewModel root = Root();

        root.Streaming.OpenModelManagerCommand.Execute(null);

        ModelManagerViewModel models = root.ModelManager;
        Assert.Equal(MainWindowViewModel.ModelTabIndex, root.SelectedTabIndex);
        Assert.Equal("asr", models.RoleFilter?.Key);
        Assert.Equal(ModelSuitability.StreamingCapability, models.FeatureFilter);
        Assert.Contains("task streaming", models.ActiveFilterSummary, StringComparison.Ordinal);
        Assert.Contains("capability streaming", models.TaskContextSummary, StringComparison.Ordinal);

        Assert.NotEmpty(models.VisibleModels);
        Assert.All(models.VisibleModels, m =>
        {
            Assert.Equal("asr", m.RoleKey);
            Assert.True(m.Supports(ModelSuitability.StreamingCapability));
        });
        Assert.Contains(models.VisibleModels, m => m.Alias == "moonshine-streaming-tiny");
        Assert.DoesNotContain(models.VisibleModels, m => m.Alias == "whisper-tiny");
        Assert.DoesNotContain(models.VisibleModels, m => m.Alias == "diar_streaming_sortformer_4spk-v2.1");
    }

    [Fact]
    public void BatchGetMorePresetsAsrAndTheLanguage()
    {
        MainWindowViewModel root = Root();
        root.Batch.Language = "fr";

        root.Batch.OpenModelManagerCommand.Execute(null);

        ModelManagerViewModel models = root.ModelManager;
        Assert.Equal("asr", models.RoleFilter?.Key);
        Assert.Null(models.FeatureFilter);
        Assert.Contains("language fr", models.TaskContextSummary, StringComparison.Ordinal);

        Assert.NotEmpty(models.VisibleModels);
        Assert.All(models.VisibleModels, m => Assert.Equal("asr", m.RoleKey));
        Assert.All(models.VisibleModels, m => Assert.True(
            ModelSuitability.ServesLanguage(m.Alias, "fr"), $"{m.Alias} does not serve fr"));
        Assert.Contains(models.VisibleModels, m => m.Alias == "whisper-tiny");
        Assert.DoesNotContain(models.VisibleModels, m => m.Alias == "moonshine-tiny");
        Assert.DoesNotContain(models.VisibleModels, m => m.Alias == "silero-vad-v6.2");
    }

    [Fact]
    public void ShowAllModelsDropsTheTaskPresetAndEveryFilter()
    {
        MainWindowViewModel root = Root();
        root.Streaming.OpenModelManagerCommand.Execute(null);
        ModelManagerViewModel models = root.ModelManager;
        Assert.True(models.HasTaskContext);

        models.ClearFiltersCommand.Execute(null);

        Assert.False(models.HasTaskContext);
        Assert.False(models.HasAnyQuickFilter);
        Assert.Null(models.RoleFilter);
        Assert.Null(models.FeatureFilter);
        Assert.Equal(TranscribeCppSharp.Models.ModelStore.Catalog.Count, models.VisibleModels.Count);
    }

    [Fact]
    public void OverridingTheRoleDropsTheTaskPreset()
    {
        MainWindowViewModel root = Root();
        root.Streaming.OpenModelManagerCommand.Execute(null);
        ModelManagerViewModel models = root.ModelManager;
        Assert.True(models.HasTaskContext);

        models.RoleFilter = models.Roles.Single(r => r.Key == "vad");

        Assert.False(models.HasTaskContext);
        Assert.Equal("vad", models.RoleFilter?.Key);
    }

    [AvaloniaFact]
    public void TheTaskBannerAndItsCompanionButtonAreReachableInTheWindow()
    {
        MainWindowViewModel root = Root();
        root.Transcription.Goal = TranscriptionGoal.TranscribeWithSpeakers;
        root.Transcription.OpenModelsForGoalCommand.Execute(null);
        var window = new MainWindow { DataContext = root };
        window.Show();
        Pump(window);

        Border banner = window.GetVisualDescendants()
            .OfType<Border>()
            .Single(b => AutomationProperties.GetAutomationId(b) == "models-task-context");
        Assert.True(banner.IsVisible);

        Button showDiarizer = window.GetVisualDescendants()
            .OfType<Button>()
            .Single(b => b.IsVisible && b.Content as string == "Show diarization models");
        showDiarizer.Command!.Execute(showDiarizer.CommandParameter);
        Pump(window);

        Assert.Equal("diarize", root.ModelManager.RoleFilter?.Key);
        Assert.Contains("Diarization for speaker labels", root.ModelManager.TaskContextSummary,
            StringComparison.Ordinal);

        Button showAll = window.GetVisualDescendants()
            .OfType<Button>()
            .Single(b => AutomationProperties.GetAutomationId(b) == "models-task-context-clear");
        showAll.Command!.Execute(showAll.CommandParameter);
        Pump(window);

        Assert.False(root.ModelManager.HasTaskContext);
        Assert.Null(root.ModelManager.RoleFilter);
    }

    private static void Pump(Window window)
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }
}
