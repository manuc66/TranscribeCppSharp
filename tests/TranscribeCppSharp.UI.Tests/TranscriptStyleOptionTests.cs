using TranscribeCppSharp.Interop;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// The transcript-style picker: verbatim/clean for ASR models that declare
/// TRANSCRIPT_STYLE (Cohere Transcribe 2), hidden once a loaded model says it
/// does not support it.
/// </summary>
[Collection("UiGlobalState")]
public class TranscriptStyleOptionTests
{
    private static void WithViewModel(Action<TranscriptionViewModel> test)
    {
        string? previous = ModelStore.CacheRootOverride;
        ModelStore.CacheRootOverride = Path.Combine(
            Path.GetTempPath(), "tcsharp-style-" + Guid.NewGuid().ToString("N"));
        using var settings = new UiSettingsScope();
        try
        {
            var viewModel = new TranscriptionViewModel(
                new StubTranscriptionService(), new SettingsViewModel(), new ModelCapabilityCache());
            test(viewModel);
        }
        finally
        {
            ModelStore.CacheRootOverride = previous;
        }
    }

    private static ModelCapabilitySnapshot Snapshot(params Feature[] features)
        => new(
            Architecture: "test",
            Variant: "test",
            Roles: TranscribeRole.Asr,
            SupportsTranslate: false,
            SupportsLanguageDetect: false,
            SupportsStreaming: false,
            SupportsSpecDecode: false,
            Features: features.ToHashSet(),
            Languages: [],
            TranslateTargetLanguages: []);

    [Fact]
    public void ThePickerStartsOnTheModelDefault()
    {
        WithViewModel(viewModel =>
        {
            Assert.NotNull(viewModel.SelectedTranscriptStyle);
            Assert.Equal(TranscriptStyle.TranscriptStyleDefault, viewModel.SelectedTranscriptStyle!.Value);
            Assert.True(viewModel.ShowTranscriptStyle);
            Assert.Equal(TranscriptStyle.TranscriptStyleDefault,
                viewModel.BuildTranscriptionOptions().TranscriptStyle);
        });
    }

    [Fact]
    public void ThePickerIsHiddenOnlyWhenTheModelSaysItHasNoTranscriptStyle()
    {
        WithViewModel(viewModel =>
        {
            viewModel.ApplyCapabilities(Snapshot());
            Assert.False(viewModel.ShowTranscriptStyle);

            viewModel.ApplyCapabilities(Snapshot(Feature.FeatureTranscriptStyle));
            Assert.True(viewModel.ShowTranscriptStyle);

            viewModel.ApplyCapabilities(null);
            Assert.True(viewModel.ShowTranscriptStyle);
        });
    }

    [Fact]
    public void SelectingCleanAndVerbatimReachesTheRunOptions()
    {
        WithViewModel(viewModel =>
        {
            TranscriptStyleOption clean = viewModel.TranscriptStyles.Single(o => o.Value == TranscriptStyle.TranscriptStyleClean);
            viewModel.SelectedTranscriptStyle = clean;
            Assert.Equal(TranscriptStyle.TranscriptStyleClean, viewModel.BuildTranscriptionOptions().TranscriptStyle);

            TranscriptStyleOption verbatim = viewModel.TranscriptStyles.Single(o => o.Value == TranscriptStyle.TranscriptStyleVerbatim);
            viewModel.SelectedTranscriptStyle = verbatim;
            Assert.Equal(TranscriptStyle.TranscriptStyleVerbatim, viewModel.BuildTranscriptionOptions().TranscriptStyle);
        });
    }
}
