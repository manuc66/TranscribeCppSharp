using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for the deterministic text post-processing pipeline.</summary>
public class TextPipelineTests
{
    private static TextPipelineConfig Config(
        CleanupOptions? cleanup = null,
        ReplacementRule[]? replacements = null,
        AppRuleSet[]? apps = null)
        => new(1, cleanup ?? new CleanupOptions(), replacements ?? [], apps ?? []);

    [Fact]
    public void DefaultConfigIsIdentity()
    {
        var pipeline = new TextPipeline(Config());

        TextPipelineResult result = pipeline.Run("  hello   world  ", new TextPipelineContext(null));

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal("  hello   world  ", result.Text);
    }

    [Fact]
    public void CleanupTrimCollapseCapitalizeAndPunctuation()
    {
        var options = new CleanupOptions(
            Trim: true,
            CollapseWhitespace: true,
            CapitalizeFirstLetter: true,
            EnsureFinalPunctuation: true);
        var pipeline = new TextPipeline(Config(cleanup: options));

        TextPipelineResult result = pipeline.Run("  hello \t\n world  ", new TextPipelineContext(null));

        Assert.True(result.Success);
        Assert.Equal("Hello world.", result.Text);
    }

    [Fact]
    public void CleanupDoesNotDoubleFinalPunctuation()
    {
        var options = new CleanupOptions(EnsureFinalPunctuation: true);
        var pipeline = new TextPipeline(Config(cleanup: options));

        Assert.Equal("Hello!", pipeline.Run("Hello!", new TextPipelineContext(null)).Text);
        Assert.Equal("Hello?", pipeline.Run("Hello?", new TextPipelineContext(null)).Text);
        Assert.Equal("Hello…", pipeline.Run("Hello…", new TextPipelineContext(null)).Text);
        Assert.Equal("Hello.", pipeline.Run("Hello", new TextPipelineContext(null)).Text);
    }

    [Fact]
    public void ExactReplacementRespectsCaseByDefault()
    {
        var rules = new[] { new ReplacementRule("open ai", "OpenAI", Regex: false, MatchCase: true) };
        var pipeline = new TextPipeline(Config(replacements: rules));

        Assert.Equal("OpenAI", pipeline.Run("open ai", new TextPipelineContext(null)).Text);
        Assert.Equal("Open ai", pipeline.Run("Open ai", new TextPipelineContext(null)).Text);
    }

    [Fact]
    public void ExactReplacementCanIgnoreCase()
    {
        var rules = new[] { new ReplacementRule("open ai", "OpenAI", Regex: false, MatchCase: false) };
        var pipeline = new TextPipeline(Config(replacements: rules));

        Assert.Equal("OpenAI", pipeline.Run("OPEN AI", new TextPipelineContext(null)).Text);
    }

    [Fact]
    public void RegexReplacementSupportsCaptureGroups()
    {
        var rules = new[] { new ReplacementRule(@"\b(\w+)-\1\b", "$1", Regex: true, MatchCase: true) };
        var pipeline = new TextPipeline(Config(replacements: rules));

        Assert.Equal("hello", pipeline.Run("hello-hello", new TextPipelineContext(null)).Text);
    }

    [Fact]
    public void AppRulesApplyOnlyWhenTheAppMatches()
    {
        var app = new AppRuleSet(
            "code",
            new[] { new ReplacementRule("TODO", "TODO:", Regex: false, MatchCase: true) });
        var pipeline = new TextPipeline(Config(apps: [app]));

        Assert.Equal("TODO:", pipeline.Run("TODO", new TextPipelineContext("code")).Text);
        Assert.Equal("TODO", pipeline.Run("TODO", new TextPipelineContext("firefox")).Text);
        Assert.Equal("TODO", pipeline.Run("TODO", new TextPipelineContext(null)).Text);
    }

    [Fact]
    public void StageOrderIsCleanupThenGlobalThenApp()
    {
        var rule = new ReplacementRule("X", "y");
        var app = new AppRuleSet("app", new[] { new ReplacementRule("y", "z") });
        var pipeline = new TextPipeline(Config(
            cleanup: new CleanupOptions(Trim: true, CollapseWhitespace: true, CapitalizeFirstLetter: true),
            replacements: [rule],
            apps: [app]));

        Assert.Equal("z", pipeline.Run("  x ", new TextPipelineContext("app")).Text);
    }

    [Fact]
    public void AppIdMatchingIsCaseInsensitive()
    {
        var app = new AppRuleSet("Code", new[] { new ReplacementRule("foo", "bar") });
        var pipeline = new TextPipeline(Config(apps: [app]));

        Assert.Equal("bar", pipeline.Run("foo", new TextPipelineContext("code")).Text);
    }

    [Fact]
    public void PipelineErrorReturnsTheOriginalTextAndReason()
    {
        // A tiny timeout makes the pathological regex fail fast and deterministically.
        var rules = new[] { new ReplacementRule(@"(a+)+$", "x", Regex: true, MatchCase: true) };
        var pipeline = new TextPipeline(Config(replacements: rules), TimeSpan.FromMilliseconds(1));
        string input = new string('a', 40) + "!";

        TextPipelineResult result = pipeline.Run(input, new TextPipelineContext(null));

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Equal(input, result.Text);
    }
}
