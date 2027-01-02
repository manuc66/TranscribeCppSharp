using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for parsing the dictation config JSON.</summary>
public class DictationConfigTests
{
    [Fact]
    public void ParsesAFullConfig()
    {
        const string Json = """
        {
          "version": 1,
          "cleanup": {
            "trim": true,
            "collapseWhitespace": true,
            "capitalizeFirstLetter": true,
            "ensureFinalPunctuation": false
          },
          "replacements": [
            { "from": "open ai", "to": "OpenAI", "matchCase": false },
            { "from": "\\b(\\w+)-\\1\\b", "to": "$1", "regex": true }
          ],
          "apps": [
            { "appId": "code", "replacements": [ { "from": "TODO", "to": "TODO:" } ] }
          ],
          "vocabulary": [ "OpenAI", "Manu", "  DeepSeek  " ]
        }
        """;

        Assert.True(DictationConfigLoader.TryParse(Json, out TextPipelineConfig config, out string? error));
        Assert.Null(error);
        Assert.Equal(1, config.Version);
        Assert.Equal(new CleanupOptions(true, true, true, false), config.Cleanup);
        Assert.Equal(["OpenAI", "Manu", "DeepSeek"], config.Vocabulary);
        Assert.Equal(2, config.Replacements.Count);
        Assert.Equal(new ReplacementRule("open ai", "OpenAI", false, false), config.Replacements[0]);
        Assert.True(config.Replacements[1].Regex);
        Assert.Equal("$1", config.Replacements[1].To);
        Assert.Equal("code", Assert.Single(config.Apps).AppId);
        Assert.Equal("TODO:", Assert.Single(config.Apps[0].Replacements).To);
    }

    [Fact]
    public void ParsesTheVadSection()
    {
        const string Json = """
        {
          "vad": {
            "enabled": true,
            "model": "custom-silero.gguf",
            "threshold": 0.42,
            "minSpeechMs": 120,
            "minSilenceMs": 500,
            "hangoverMs": 60,
            "autoStop": true
          }
        }
        """;

        Assert.True(DictationConfigLoader.TryParse(Json, out TextPipelineConfig config, out string? error), error);
        Assert.True(config.Vad.Enabled);
        Assert.Equal("custom-silero.gguf", config.Vad.Model);
        Assert.Equal(0.42f, config.Vad.Threshold, 3);
        Assert.Equal(120, config.Vad.MinSpeechMs);
        Assert.Equal(500, config.Vad.MinSilenceMs);
        Assert.Equal(60, config.Vad.HangoverMs);
        Assert.True(config.Vad.AutoStop);

        var options = config.Vad.ToEndpointOptions();
        Assert.True(options.AutoStop);
        Assert.Equal(0.42f, options.Threshold, 3);
    }

    [Fact]
    public void VadSectionDefaultsAreDisabled()
    {
        Assert.True(DictationConfigLoader.TryParse("{}", out TextPipelineConfig config, out _));
        Assert.False(config.Vad.Enabled);
        Assert.Null(config.Vad.Model);
        Assert.False(config.Vad.AutoStop);
    }

    [Theory]
    [InlineData("""{"vad": {"threshold": 1.5}}""")]
    [InlineData("""{"vad": {"threshold": "high"}}""")]
    [InlineData("""{"vad": {"minSilenceMs": -1}}""")]
    [InlineData("""{"vad": {"minSpeechMs": "fast"}}""")]
    [InlineData("""{"vad": {"enabled": "yes"}}""")]
    [InlineData("""{"vad": {"unknown": 1}}""")]
    [InlineData("""{"vad": []}""")]
    [InlineData("""{"vad": {"model": "  "}}""")]
    public void InvalidVadSectionIsRejected(string json)
    {
        Assert.False(DictationConfigLoader.TryParse(json, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void DefaultsApplyWhenSectionsAreOmitted()
    {
        Assert.True(DictationConfigLoader.TryParse("{}", out TextPipelineConfig config, out _));

        Assert.Equal(1, config.Version);
        Assert.Equal(new CleanupOptions(), config.Cleanup);
        Assert.Empty(config.Replacements);
        Assert.Empty(config.Apps);
        Assert.Empty(config.Vocabulary);
    }

    [Fact]
    public void CommentsAndTrailingCommasAreAccepted()
    {
        const string Json = """
        {
          // dictation output config
          "replacements": [ { "from": "a", "to": "b", }, ],
        }
        """;

        Assert.True(DictationConfigLoader.TryParse(Json, out _, out string? error), error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"version": 2}""")]
    [InlineData("""{"version": "1"}""")]
    [InlineData("""{"unknown": true}""")]
    [InlineData("""{"cleanup": {"trim": "yes"}}""")]
    [InlineData("""{"cleanup": {"unknown": true}}""")]
    [InlineData("""{"replacements": [{"from": "", "to": "x"}]}""")]
    [InlineData("""{"replacements": [{"from": "a"}]}""")]
    [InlineData("""{"replacements": [{"from": "a", "to": 1}]}""")]
    [InlineData("""{"replacements": [{"from": "(", "to": "x", "regex": true}]}""")]
    [InlineData("""{"replacements": [{"from": "a", "to": "x", "extra": true}]}""")]
    [InlineData("""{"replacements": "nope"}""")]
    [InlineData("""{"apps": [{"appId": "", "replacements": []}]}""")]
    [InlineData("""{"apps": [{"appId": "code"}, {"appId": "CODE", "replacements": []}]}""")]
    [InlineData("""{"apps": [{"appId": "code", "unknown": 1}]}""")]
    [InlineData("""{"vocabulary": "not-an-array"}""")]
    [InlineData("""{"vocabulary": [1]}""")]
    [InlineData("""{"vocabulary": [""]}""")]
    [InlineData("""{"vocabulary": ["   "]}""")]
    public void InvalidConfigIsRejectedWithAnError(string json)
    {
        Assert.False(DictationConfigLoader.TryParse(json, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void MissingFileGivesTheDefaultConfigWithoutWarning()
    {
        string path = Path.Combine(Path.GetTempPath(), "tcs-missing-" + Guid.NewGuid().ToString("N") + ".json");

        TextPipelineConfig config = DictationConfigLoader.Load(path, out string? warning);

        Assert.Null(warning);
        Assert.Equal(1, config.Version);
        Assert.Empty(config.Replacements);
    }

    [Fact]
    public void FromFileLoadsAnExplicitConfigAndAppliesIt()
    {
        string path = Path.Combine(Path.GetTempPath(), "tcs-valid-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, """{ "replacements": [ { "from": "foo", "to": "bar" } ] }""");
        try
        {
            TextPipeline pipeline = TextPipeline.FromFile(path, out string? warning);

            Assert.Null(warning);
            Assert.Equal("bar", pipeline.Run("foo", new TextPipelineContext(null)).Text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FromFileWithInvalidJsonFallsBackToIdentityAndWarns()
    {
        string path = Path.Combine(Path.GetTempPath(), "tcs-bad-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{");
        try
        {
            TextPipeline pipeline = TextPipeline.FromFile(path, out string? warning);

            Assert.NotNull(warning);
            Assert.Equal("foo", pipeline.Run("foo", new TextPipelineContext(null)).Text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InvalidFileGivesTheDefaultConfigAndAWarning()
    {
        string path = Path.Combine(Path.GetTempPath(), "tcs-invalid-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{ not valid");
        try
        {
            TextPipelineConfig config = DictationConfigLoader.Load(path, out string? warning);

            Assert.NotNull(warning);
            Assert.Contains(path, warning, StringComparison.Ordinal);
            Assert.Empty(config.Replacements);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
