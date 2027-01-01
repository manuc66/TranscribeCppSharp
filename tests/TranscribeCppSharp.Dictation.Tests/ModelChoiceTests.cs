using TranscribeCppSharp.Models;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>The tray model picker only offers streamable ASR models.</summary>
public sealed class ModelChoiceTests : IDisposable
{
    private static readonly string[] EnglishOnly = ["en"];
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "tray-models-" + Guid.NewGuid().ToString("N"));
    private readonly string? _previousCacheRoot = ModelStore.CacheRootOverride;

    public ModelChoiceTests()
    {
        Directory.CreateDirectory(_tempRoot);
        ModelStore.CacheRootOverride = Path.Combine(_tempRoot, "cache");
    }

    public void Dispose()
    {
        ModelStore.CacheRootOverride = _previousCacheRoot;
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private static string CacheModel(string alias)
    {
        ModelDescriptor descriptor = ModelStore.Find(alias) ?? throw new InvalidOperationException("missing alias " + alias);
        string path = ModelStore.CachedPath(descriptor);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0]);
        return path;
    }

    [Fact]
    public void ChoicesIncludeCachedStreamingAsrModelsWithDeclaredLanguages()
    {
        CacheModel("nemotron-labs-unified-asr-0.6b");
        CacheModel("whisper-large-v3-turbo");

        IReadOnlyList<ModelChoice> choices = DictationModelCatalog.Choices(string.Empty);

        ModelChoice? streaming = choices.FirstOrDefault(c => c.Alias == "nemotron-labs-unified-asr-0.6b");
        Assert.NotNull(streaming);
        Assert.Contains("fr", streaming.Languages);
        Assert.True(streaming.StreamingVerified);
        Assert.DoesNotContain(choices, c => c.Alias == "whisper-large-v3-turbo");
    }

    [Fact]
    public void ChoicesKeepTheCurrentLocalModelPathEvenOutsideTheCache()
    {
        string local = Path.Combine(_tempRoot, "moonshine-streaming-tiny-Q8_0.gguf");
        File.WriteAllBytes(local, [0]);

        IReadOnlyList<ModelChoice> choices = DictationModelCatalog.Choices(local);

        ModelChoice choice = Assert.Single(choices, c => Path.GetFullPath(c.Path) == Path.GetFullPath(local));
        Assert.Equal("moonshine-streaming-tiny", choice.Alias);
        Assert.Equal(EnglishOnly, choice.Languages);
        Assert.True(choice.IsInstalled);
        // The catalog streaming models are still listed as downloadable options.
        Assert.Contains(choices, c => c.Alias == "nemotron-labs-unified-asr-0.6b" && !c.IsInstalled);
    }

    [Fact]
    public void CorruptSelectionFileReturnsAWarningInsteadOfSilentlyIgnoringIt()
    {
        string? previousXdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        try
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(_tempRoot, "xdg"));
            string path = DictationSelectionStore.ResolvePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{ not json");

            DictationSelection? loaded = DictationSelectionStore.Load(out string? warning);

            Assert.Null(loaded);
            Assert.NotNull(warning);
            Assert.Contains("Could not read dictation selection", warning);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", previousXdg);
        }
    }

    private static readonly string[] ExpectedFrOrder = ["fr-installed", "fr-download", "en-installed"];

    [Fact]
    public void OrderForLanguagePrefersInstalledModelsMatchingTheLanguage()
    {
        ModelChoice frInstalled = new("/m/fr", "fr-installed", "parakeet", "Q5_K_M", 500_000_000, ["fr", "en"], true, true, null);
        ModelChoice frDownload = new("/m/fr2", "fr-download", "parakeet", "Q5_K_M", 400_000_000, ["fr"], true, false, null);
        ModelChoice enInstalled = new("/m/en", "en-installed", "moonshine", "Q8_0", 50_000_000, ["en"], false, true, null);

        ModelChoice[] choices = [enInstalled, frDownload, frInstalled];
        IReadOnlyList<ModelChoice> ordered = DictationModelCatalog.OrderForLanguage(choices, "fr-FR");

        Assert.Equal(ExpectedFrOrder, ordered.Select(c => c.Alias).ToArray());
    }

    [Fact]
    public void OrderForLanguageFallsBackToInstalledWhenNoLanguageMatches()
    {
        ModelChoice enInstalled = new("/m/en", "en-installed", "moonshine", "Q8_0", 50_000_000, ["en"], false, true, null);
        ModelChoice frDownload = new("/m/fr2", "fr-download", "parakeet", "Q5_K_M", 400_000_000, ["fr"], true, false, null);

        IReadOnlyList<ModelChoice> ordered = DictationModelCatalog.OrderForLanguage([frDownload, enInstalled], "ja");

        Assert.Equal("en-installed", ordered[0].Alias);
    }

    [Fact]
    public void FloatingIndicatorPositionRoundTripsThroughItsSettingsFile()
    {
        string? previousXdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        try
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(_tempRoot, "xdg"));
            var position = new FloatingIndicatorPosition(123, 456);

            Assert.True(FloatingIndicatorPositionStore.Save(position));

            Assert.Equal(position, FloatingIndicatorPositionStore.Load());
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", previousXdg);
        }
    }

    [Fact]
    public void SelectionRoundTripsThroughTheSettingsFile()
    {
        string? previousXdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        try
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(_tempRoot, "xdg"));
            var selection = new DictationSelection("/tmp/model.gguf", "fr");

            Assert.True(DictationSelectionStore.Save(selection));

            Assert.Equal(selection, DictationSelectionStore.Load());
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", previousXdg);
        }
    }
}
