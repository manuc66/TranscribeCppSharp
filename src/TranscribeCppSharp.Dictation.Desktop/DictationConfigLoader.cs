using System.Text.Json;
using System.Text.RegularExpressions;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Parses and validates the JSON dictation config. Unknown properties and
/// unsupported versions are rejected with a message naming the problem, so a
/// typo is reported instead of silently ignored.
/// </summary>
internal static class DictationConfigLoader
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    internal static bool TryParse(string? json, out TextPipelineConfig config, out string? error)
    {
        config = TextPipelineConfig.Default;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "The config is empty.";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, DocumentOptions);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The config root must be a JSON object.";
                return false;
            }

            int version = 1;
            var cleanup = new CleanupOptions();
            var replacements = new List<ReplacementRule>();
            var apps = new List<AppRuleSet>();
            var appIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var vocabulary = new List<string>();
            var vad = new VadConfig();

            foreach (JsonProperty property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "version":
                        if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out version))
                        {
                            error = "'version' must be an integer.";
                            return false;
                        }

                        if (version != 1)
                        {
                            error = $"Unsupported config version {version} (expected 1).";
                            return false;
                        }

                        break;
                    case "cleanup":
                        if (!TryParseCleanup(property.Value, out cleanup, out error))
                        {
                            return false;
                        }

                        break;
                    case "replacements":
                        if (!TryParseRules(property.Value, "replacements", out replacements, out error))
                        {
                            return false;
                        }

                        break;
                    case "apps":
                        if (!TryParseApps(property.Value, apps, appIds, out error))
                        {
                            return false;
                        }

                        break;
                    case "vocabulary":
                        if (!TryParseVocabulary(property.Value, vocabulary, out error))
                        {
                            return false;
                        }

                        break;
                    case "vad":
                        if (!TryParseVad(property.Value, out vad, out error))
                        {
                            return false;
                        }

                        break;
                    default:
                        error = $"Unknown config property '{property.Name}'.";
                        return false;
                }
            }

            config = new TextPipelineConfig(version, cleanup, replacements, apps)
            {
                Vocabulary = vocabulary,
                Vad = vad,
            };
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON: {ex.Message}";
            return false;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    internal static TextPipelineConfig Load(string path, out string? warning)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        warning = null;

        if (!File.Exists(path))
        {
            return TextPipelineConfig.Default;
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warning = $"Could not read dictation config '{path}': {ex.Message}";
            return TextPipelineConfig.Default;
        }

        if (!TryParse(json, out TextPipelineConfig config, out string? error))
        {
            warning = $"Dictation config '{path}' ignored: {error}";
            return TextPipelineConfig.Default;
        }

        return config;
    }

    private static bool TryParseCleanup(JsonElement element, out CleanupOptions cleanup, out string? error)
    {
        cleanup = new CleanupOptions();
        error = null;

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "'cleanup' must be an object.";
            return false;
        }

        bool trim = false;
        bool collapse = false;
        bool capitalize = false;
        bool punctuate = false;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            switch (property.Name)
            {
                case "trim":
                    if (!TryGetBool(property.Value, "cleanup.trim", out trim, out error))
                    {
                        return false;
                    }

                    break;
                case "collapseWhitespace":
                    if (!TryGetBool(property.Value, "cleanup.collapseWhitespace", out collapse, out error))
                    {
                        return false;
                    }

                    break;
                case "capitalizeFirstLetter":
                    if (!TryGetBool(property.Value, "cleanup.capitalizeFirstLetter", out capitalize, out error))
                    {
                        return false;
                    }

                    break;
                case "ensureFinalPunctuation":
                    if (!TryGetBool(property.Value, "cleanup.ensureFinalPunctuation", out punctuate, out error))
                    {
                        return false;
                    }

                    break;
                default:
                    error = $"cleanup: unknown property '{property.Name}'.";
                    return false;
            }
        }

        cleanup = new CleanupOptions(trim, collapse, capitalize, punctuate);
        return true;
    }

    private static bool TryParseRules(
        JsonElement element,
        string path,
        out List<ReplacementRule> rules,
        out string? error)
    {
        rules = [];
        error = null;

        if (element.ValueKind != JsonValueKind.Array)
        {
            error = $"'{path}' must be an array.";
            return false;
        }

        int index = 0;
        foreach (JsonElement item in element.EnumerateArray())
        {
            string prefix = $"{path}[{index}]";
            if (!TryParseRule(item, prefix, out ReplacementRule rule, out error))
            {
                return false;
            }

            rules.Add(rule);
            index++;
        }

        return true;
    }

    private static bool TryParseRule(JsonElement item, string prefix, out ReplacementRule rule, out string? error)
    {
        rule = default!;
        error = null;

        if (item.ValueKind != JsonValueKind.Object)
        {
            error = $"{prefix} must be an object.";
            return false;
        }

        string? from = null;
        string? to = null;
        bool regex = false;
        bool matchCase = true;
        foreach (JsonProperty property in item.EnumerateObject())
        {
            switch (property.Name)
            {
                case "from":
                    if (!TryGetString(property.Value, prefix + ".from", out from, out error))
                    {
                        return false;
                    }

                    break;
                case "to":
                    if (!TryGetString(property.Value, prefix + ".to", out to, out error))
                    {
                        return false;
                    }

                    break;
                case "regex":
                    if (!TryGetBool(property.Value, prefix + ".regex", out regex, out error))
                    {
                        return false;
                    }

                    break;
                case "matchCase":
                    if (!TryGetBool(property.Value, prefix + ".matchCase", out matchCase, out error))
                    {
                        return false;
                    }

                    break;
                default:
                    error = $"{prefix}: unknown property '{property.Name}'.";
                    return false;
            }
        }

        if (from is null)
        {
            error = $"{prefix} is missing 'from'.";
            return false;
        }

        if (from.Length == 0)
        {
            error = $"{prefix}.from must not be empty.";
            return false;
        }

        if (to is null)
        {
            error = $"{prefix} is missing 'to'.";
            return false;
        }

        if (regex)
        {
            try
            {
                RegexOptions options = RegexOptions.CultureInvariant
                    | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
                _ = new Regex(from, options, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException ex)
            {
                error = $"{prefix}.from is not a valid regex: {ex.Message}";
                return false;
            }
        }

        rule = new ReplacementRule(from, to, regex, matchCase);
        return true;
    }

    private static bool TryParseApps(
        JsonElement element,
        List<AppRuleSet> apps,
        HashSet<string> appIds,
        out string? error)
    {
        error = null;

        if (element.ValueKind != JsonValueKind.Array)
        {
            error = "'apps' must be an array.";
            return false;
        }

        int index = 0;
        foreach (JsonElement item in element.EnumerateArray())
        {
            string prefix = $"apps[{index}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                error = $"{prefix} must be an object.";
                return false;
            }

            string? appId = null;
            var replacements = new List<ReplacementRule>();
            foreach (JsonProperty property in item.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "appId":
                        if (!TryGetString(property.Value, prefix + ".appId", out appId, out error))
                        {
                            return false;
                        }

                        break;
                    case "replacements":
                        if (!TryParseRules(property.Value, prefix + ".replacements", out replacements, out error))
                        {
                            return false;
                        }

                        break;
                    default:
                        error = $"{prefix}: unknown property '{property.Name}'.";
                        return false;
                }
            }

            if (string.IsNullOrWhiteSpace(appId))
            {
                error = $"{prefix}.appId must not be empty.";
                return false;
            }

            if (!appIds.Add(appId))
            {
                error = $"{prefix}.appId '{appId}' is declared more than once (app ids are case-insensitive).";
                return false;
            }

            apps.Add(new AppRuleSet(appId, replacements));
            index++;
        }

        return true;
    }

    private static bool TryParseVocabulary(JsonElement element, List<string> vocabulary, out string? error)
    {
        error = null;

        if (element.ValueKind != JsonValueKind.Array)
        {
            error = "'vocabulary' must be an array of strings.";
            return false;
        }

        int index = 0;
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = $"vocabulary[{index}] must be a string.";
                return false;
            }

            string? term = item.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(term))
            {
                error = $"vocabulary[{index}] must not be empty.";
                return false;
            }

            vocabulary.Add(term);
            index++;
        }

        return true;
    }

    private static bool TryParseVad(JsonElement element, out VadConfig vad, out string? error)
    {
        vad = new VadConfig();
        error = null;

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "'vad' must be an object.";
            return false;
        }

        bool enabled = false;
        string? model = null;
        double threshold = 0.5;
        int minSpeechMs = 250;
        int minSilenceMs = 700;
        int hangoverMs = 120;
        bool autoStop = false;

        foreach (JsonProperty property in element.EnumerateObject())
        {
            switch (property.Name)
            {
                case "enabled":
                    if (!TryGetBool(property.Value, "vad.enabled", out enabled, out error))
                    {
                        return false;
                    }

                    break;
                case "model":
                    if (property.Value.ValueKind == JsonValueKind.Null)
                    {
                        model = null;
                        break;
                    }

                    if (!TryGetString(property.Value, "vad.model", out model, out error))
                    {
                        return false;
                    }

                    if (string.IsNullOrWhiteSpace(model))
                    {
                        error = "'vad.model' must not be empty; omit it for the curated default.";
                        return false;
                    }

                    break;
                case "threshold":
                    if (!TryGetDouble(property.Value, "vad.threshold", out threshold, out error))
                    {
                        return false;
                    }

                    break;
                case "minSpeechMs":
                    if (!TryGetNonNegativeInt(property.Value, "vad.minSpeechMs", out minSpeechMs, out error))
                    {
                        return false;
                    }

                    break;
                case "minSilenceMs":
                    if (!TryGetNonNegativeInt(property.Value, "vad.minSilenceMs", out minSilenceMs, out error))
                    {
                        return false;
                    }

                    break;
                case "hangoverMs":
                    if (!TryGetNonNegativeInt(property.Value, "vad.hangoverMs", out hangoverMs, out error))
                    {
                        return false;
                    }

                    break;
                case "autoStop":
                    if (!TryGetBool(property.Value, "vad.autoStop", out autoStop, out error))
                    {
                        return false;
                    }

                    break;
                default:
                    error = $"vad: unknown property '{property.Name}'.";
                    return false;
            }
        }

        if (threshold is < 0 or > 1 || double.IsNaN(threshold))
        {
            error = "vad.threshold must be within [0, 1].";
            return false;
        }

        vad = new VadConfig(
            enabled,
            model,
            (float)threshold,
            minSpeechMs,
            minSilenceMs,
            hangoverMs,
            autoStop);
        return true;
    }

    private static bool TryGetDouble(JsonElement element, string path, out double value, out string? error)
    {
        error = null;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out value))
        {
            value = 0;
            error = $"'{path}' must be a number.";
            return false;
        }

        return true;
    }

    private static bool TryGetNonNegativeInt(JsonElement element, string path, out int value, out string? error)
    {
        error = null;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out value) || value < 0)
        {
            value = 0;
            error = $"'{path}' must be a non-negative integer.";
            return false;
        }

        return true;
    }

    private static bool TryGetString(JsonElement element, string path, out string? value, out string? error)
    {
        error = null;
        if (element.ValueKind != JsonValueKind.String)
        {
            value = null;
            error = $"'{path}' must be a string.";
            return false;
        }

        value = element.GetString();
        return true;
    }

    private static bool TryGetBool(JsonElement element, string path, out bool value, out string? error)
    {
        error = null;
        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            value = false;
            error = $"'{path}' must be a boolean.";
            return false;
        }

        value = element.GetBoolean();
        return true;
    }
}
