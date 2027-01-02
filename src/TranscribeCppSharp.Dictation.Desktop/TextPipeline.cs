using System.Text;
using System.Text.RegularExpressions;
using TranscribeCppSharp.Dictation.Vad;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>One word replacement; literal by default, regex when <see cref="Regex"/> is set.</summary>
internal sealed record ReplacementRule(string From, string To, bool Regex = false, bool MatchCase = true);

/// <summary>Optional deterministic cleanups applied before replacements.</summary>
internal sealed record CleanupOptions(
    bool Trim = false,
    bool CollapseWhitespace = false,
    bool CapitalizeFirstLetter = false,
    bool EnsureFinalPunctuation = false);

/// <summary>Replacements that only apply when the focused application matches <see cref="AppId"/>.</summary>
internal sealed record AppRuleSet(string AppId, IReadOnlyList<ReplacementRule> Replacements);

/// <summary>Optional Silero VAD endpointing configuration (off by default).</summary>
internal sealed record VadConfig(
    bool Enabled = false,
    string? Model = null,
    float Threshold = 0.5f,
    int MinSpeechMs = 250,
    int MinSilenceMs = 700,
    int HangoverMs = 120,
    bool AutoStop = false)
{
    internal VadEndpointOptions ToEndpointOptions()
        => new(Threshold, MinSpeechMs, MinSilenceMs, HangoverMs, AutoStop);
}

/// <summary>Validated dictation output config (version 1).</summary>
internal sealed record TextPipelineConfig(
    int Version,
    CleanupOptions Cleanup,
    IReadOnlyList<ReplacementRule> Replacements,
    IReadOnlyList<AppRuleSet> Apps)
{
    internal static readonly TextPipelineConfig Default = new(1, new CleanupOptions(), [], []);

    /// <summary>Custom terms for models that support <c>FeatureVocabulary</c>.</summary>
    internal IReadOnlyList<string> Vocabulary { get; init; } = [];

    /// <summary>Live VAD endpointing settings; disabled unless configured.</summary>
    internal VadConfig Vad { get; init; } = new();
}

/// <summary>Per-dictation context; <see cref="AppId"/> is null when unknown.</summary>
internal sealed record TextPipelineContext(string? AppId);

/// <summary>Pipeline outcome; on failure <see cref="Text"/> is the original input.</summary>
internal sealed record TextPipelineResult(bool Success, string Text, string? Error);

/// <summary>
/// Deterministic post-processing: cleanup, then global replacements, then
/// replacements for the focused app when <see cref="TextPipelineContext.AppId"/>
/// matches. A regex timeout or replacement error returns the original text and
/// the reason instead of losing the dictation.
/// </summary>
internal sealed class TextPipeline
{
    private static readonly TimeSpan DefaultRegexTimeout = TimeSpan.FromSeconds(1);

    private readonly TextPipelineConfig _config;
    private readonly List<CompiledRule> _globalRules;
    private readonly Dictionary<string, List<CompiledRule>> _appRules;

    internal TextPipeline(TextPipelineConfig config, TimeSpan? regexTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        TimeSpan timeout = regexTimeout ?? DefaultRegexTimeout;
        _globalRules = Compile(config.Replacements, timeout);
        _appRules = new Dictionary<string, List<CompiledRule>>(StringComparer.OrdinalIgnoreCase);
        foreach (AppRuleSet app in config.Apps)
        {
            List<CompiledRule> compiled = Compile(app.Replacements, timeout);
            if (_appRules.TryGetValue(app.AppId, out List<CompiledRule>? existing))
            {
                existing.AddRange(compiled);
            }
            else
            {
                _appRules[app.AppId] = compiled;
            }
        }
    }

    internal TextPipelineConfig Config => _config;

    internal static TextPipeline FromFile(string? explicitPath, out string? warning)
    {
        TextPipelineConfig config;
        warning = null;
        try
        {
            string path = DictationConfigPath.ResolveDefault(explicitPath);
            config = DictationConfigLoader.Load(path, out warning);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            config = TextPipelineConfig.Default;
            warning = $"Dictation config unavailable: {ex.Message}";
        }

        return new TextPipeline(config);
    }

    internal TextPipelineResult Run(string text, TextPipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            string result = ApplyCleanup(text, _config.Cleanup);
            result = ApplyRules(result, _globalRules);
            if (!string.IsNullOrWhiteSpace(context.AppId) && _appRules.TryGetValue(context.AppId, out List<CompiledRule>? appRules))
            {
                result = ApplyRules(result, appRules);
            }

            return new TextPipelineResult(true, result, null);
        }
        catch (RegexMatchTimeoutException ex)
        {
            return new TextPipelineResult(false, text, $"regex timed out: {ex.Message}");
        }
        catch (ArgumentException ex)
        {
            return new TextPipelineResult(false, text, ex.Message);
        }
    }

    private static string ApplyCleanup(string text, CleanupOptions options)
    {
        string result = options.Trim ? text.Trim() : text;
        if (options.CollapseWhitespace)
        {
            result = CollapseWhitespace(result);
        }

        if (options.CapitalizeFirstLetter && result.Length > 0 && char.IsLetter(result[0]))
        {
            result = char.ToUpperInvariant(result[0]) + result[1..];
        }

        if (options.EnsureFinalPunctuation && result.Length > 0 && !IsSentencePunctuation(result[^1]))
        {
            result += ".";
        }

        return result;
    }

    private static string CollapseWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        bool inWhitespace = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!inWhitespace)
                {
                    builder.Append(' ');
                    inWhitespace = true;
                }
            }
            else
            {
                builder.Append(c);
                inWhitespace = false;
            }
        }

        return builder.ToString();
    }

    private static bool IsSentencePunctuation(char c) => c is '.' or '!' or '?' or '…' or ';' or ':' or ',';

    private static List<CompiledRule> Compile(IReadOnlyList<ReplacementRule> rules, TimeSpan timeout)
    {
        var compiled = new List<CompiledRule>(rules.Count);
        foreach (ReplacementRule rule in rules)
        {
            Regex? regex = null;
            if (rule.Regex)
            {
                RegexOptions options = RegexOptions.CultureInvariant
                    | (rule.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
                regex = new Regex(rule.From, options, timeout);
            }

            compiled.Add(new CompiledRule(rule, regex));
        }

        return compiled;
    }

    private static string ApplyRules(string text, List<CompiledRule> rules)
    {
        string result = text;
        foreach (CompiledRule compiled in rules)
        {
            ReplacementRule rule = compiled.Rule;
            result = compiled.Pattern is not null
                ? compiled.Pattern.Replace(result, rule.To)
                : result.Replace(rule.From, rule.To, rule.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    private sealed record CompiledRule(ReplacementRule Rule, Regex? Pattern);
}
