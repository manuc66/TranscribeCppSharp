using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Properties of the deterministic text pipeline.</summary>
public class TextPipelineProperties
{
    private static readonly TextPipeline Identity = new(TextPipelineConfig.Default);

    [Property(MaxTest = 300)]
    public bool IdentityPipelineReturnsTheExactInput(string? text)
    {
        string input = text ?? string.Empty;
        TextPipelineResult result = Identity.Run(input, new TextPipelineContext(null));

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal(input, result.Text);
        return true;
    }

    [Property(MaxTest = 300)]
    public bool CleanupIsIdempotent(string? text, bool trim, bool collapse, bool capitalize, bool punctuate)
    {
        var options = new CleanupOptions(trim, collapse, capitalize, punctuate);
        var pipeline = new TextPipeline(new TextPipelineConfig(1, options, [], []));
        string input = text ?? string.Empty;

        string once = pipeline.Run(input, new TextPipelineContext(null)).Text;
        string twice = pipeline.Run(once, new TextPipelineContext(null)).Text;

        Assert.Equal(once, twice);
        return true;
    }

    [Property(MaxTest = 300)]
    public bool CollapseWhitespacePreservesEveryNonWhitespaceCharacter(string? text, bool trim)
    {
        var options = new CleanupOptions(Trim: trim, CollapseWhitespace: true, CapitalizeFirstLetter: false, EnsureFinalPunctuation: false);
        var pipeline = new TextPipeline(new TextPipelineConfig(1, options, [], []));
        string input = text ?? string.Empty;

        string output = pipeline.Run(input, new TextPipelineContext(null)).Text;

        Assert.Equal(RemoveWhitespace(input), RemoveWhitespace(output));
        Assert.DoesNotContain("  ", output, StringComparison.Ordinal);
        return true;
    }

    [Property(MaxTest = 200)]
    public bool ReplacementWithIdenticalTextIsIdentity(string? text, string from)
    {
        if (string.IsNullOrEmpty(from))
        {
            return true;
        }

        var rule = new ReplacementRule(from, from);
        var pipeline = new TextPipeline(new TextPipelineConfig(1, new CleanupOptions(), [rule], []));
        string input = text ?? string.Empty;

        Assert.Equal(input, pipeline.Run(input, new TextPipelineContext(null)).Text);
        return true;
    }

    [Property(MaxTest = 200)]
    public bool ExactReplacementRemovesTheSourceWhenTheTargetDoesNotContainIt(string? text, string from, string to)
    {
        if (string.IsNullOrEmpty(from) || to.Contains(from, StringComparison.Ordinal))
        {
            return true;
        }

        var rule = new ReplacementRule(from, to);
        var pipeline = new TextPipeline(new TextPipelineConfig(1, new CleanupOptions(), [rule], []));
        string input = text ?? string.Empty;

        string output = pipeline.Run(input, new TextPipelineContext(null)).Text;
        Assert.Equal(input.Replace(from, to, StringComparison.Ordinal), output);
        return true;
    }

    [Property(MaxTest = 200)]
    public bool AppRulesNeverApplyWhenNoAppMatches(string? text, string from, string to, string? appId)
    {
        if (string.IsNullOrEmpty(from) || appId is null || string.Equals(appId, "only-this-app", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var app = new AppRuleSet("only-this-app", [new ReplacementRule(from, to)]);
        var pipeline = new TextPipeline(new TextPipelineConfig(1, new CleanupOptions(), [], [app]));
        string input = text ?? string.Empty;

        string output = pipeline.Run(input, new TextPipelineContext(appId)).Text;
        Assert.Equal(input, output);
        return true;
    }

    private static string RemoveWhitespace(string value)
        => new(value.Where(c => !char.IsWhiteSpace(c)).ToArray());
}
