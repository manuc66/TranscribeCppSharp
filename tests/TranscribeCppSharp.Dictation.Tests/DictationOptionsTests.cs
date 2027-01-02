using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for parsing the tray dictation flags.</summary>
public class DictationOptionsTests
{
    [Fact]
    public void DefaultsMatchPreviousBehaviour()
    {
        DictationOptions options = DictationOptions.Parse([]);

        Assert.Equal("test-models/moonshine-streaming-tiny-Q8_0.gguf", options.ModelPath);
        Assert.False(options.CpuOnly);
        Assert.Equal(15, options.UtteranceSeconds);
        Assert.Equal(ShortcutMode.Toggle, options.Mode);
        Assert.True(options.AutoPaste);
        Assert.True(options.History);
    }

    [Fact]
    public void DefaultsHaveNoExplicitConfigPath()
    {
        Assert.Null(DictationOptions.Parse([]).ConfigPath);
    }

    [Fact]
    public void ParsesAllFlags()
    {
        DictationOptions options = DictationOptions.Parse(
            ["--model", "custom.gguf", "--cpu", "--utterance", "30", "--mode", "hold", "--no-paste", "--no-history", "--config", "/tmp/dictation.json"]);

        Assert.Equal("custom.gguf", options.ModelPath);
        Assert.True(options.CpuOnly);
        Assert.Equal(30, options.UtteranceSeconds);
        Assert.Equal(ShortcutMode.Hold, options.Mode);
        Assert.False(options.AutoPaste);
        Assert.False(options.History);
        Assert.Equal("/tmp/dictation.json", options.ConfigPath);
    }

    [Fact]
    public void EnvironmentOverridesModelPath()
    {
        DictationOptions options = DictationOptions.Parse(["--model", "cli.gguf"], "env.gguf");

        Assert.Equal("env.gguf", options.ModelPath);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("60", 60)]
    [InlineData("61", 15)]
    [InlineData("-1", 15)]
    [InlineData("abc", 15)]
    public void UtteranceIsClampedToValidRangeOrResetToDefault(string value, int expected)
    {
        DictationOptions options = DictationOptions.Parse(["--utterance", value]);
        Assert.Equal(expected, options.UtteranceSeconds);
    }

    [Theory]
    [InlineData("invalid")]
    public void InvalidModeKeepsDefault(string value)
    {
        DictationOptions options = DictationOptions.Parse(["--mode", value]);
        Assert.Equal(ShortcutMode.Toggle, options.Mode);
    }

    [Fact]
    public void VadFlagsEnableTheOptionalEndpointingModel()
    {
        Assert.False(DictationOptions.Parse([]).VadEnabled);

        DictationOptions vad = DictationOptions.Parse(["--vad"]);
        Assert.True(vad.VadEnabled);
        Assert.Null(vad.VadModel);

        DictationOptions vadModel = DictationOptions.Parse(["--vad-model", "custom-vad.gguf"]);
        Assert.True(vadModel.VadEnabled);
        Assert.Equal("custom-vad.gguf", vadModel.VadModel);
    }

    [Fact]
    public void MissingFlagValuesAreIgnored()
    {
        DictationOptions options = DictationOptions.Parse(["--model", "--mode", "--utterance"]);

        Assert.Equal("test-models/moonshine-streaming-tiny-Q8_0.gguf", options.ModelPath);
        Assert.Equal(ShortcutMode.Toggle, options.Mode);
        Assert.Equal(15, options.UtteranceSeconds);
    }
}
