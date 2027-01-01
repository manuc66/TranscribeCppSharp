using System.Text.Json;
using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Properties of config parsing: never throws, and valid JSON round-trips.</summary>
public class DictationConfigProperties
{
    [Property(MaxTest = 300)]
    public bool TrialParseNeverThrowsAndSuccessCarriesVersionOne(string? json)
    {
        bool parsed = DictationConfigLoader.TryParse(json, out TextPipelineConfig config, out string? error);

        if (!parsed)
        {
            Assert.False(string.IsNullOrWhiteSpace(error));
            return true;
        }

        Assert.Null(error);
        Assert.Equal(1, config.Version);
        Assert.NotNull(config.Cleanup);
        Assert.NotNull(config.Replacements);
        Assert.NotNull(config.Apps);
        return true;
    }

    [Property(MaxTest = 200)]
    public bool ValidConfigRoundTripsThroughJson(
        string? text1, string? text2, string? target2, bool matchCase, string? appId, int cleanupSeed)
    {
        if (string.IsNullOrEmpty(text1) || string.IsNullOrEmpty(appId) || string.IsNullOrWhiteSpace(appId))
        {
            return true;
        }

        // Only use literal (non-regex) rules so arbitrary text is a valid pattern.
        text2 ??= string.Empty;
        if (text2.Length == 0)
        {
            return true;
        }

        target2 ??= string.Empty;
        string json = JsonSerializer.Serialize(new
        {
            version = 1,
            cleanup = new
            {
                trim = (cleanupSeed & 1) != 0,
                collapseWhitespace = (cleanupSeed & 2) != 0,
                capitalizeFirstLetter = (cleanupSeed & 4) != 0,
                ensureFinalPunctuation = (cleanupSeed & 8) != 0,
            },
            replacements = new[]
            {
                new { from = text1, to = target2, regex = false, matchCase },
                new { from = text2, to = target2, regex = false, matchCase },
            },
            apps = new[]
            {
                new { appId, replacements = new[] { new { from = text1, to = target2, regex = false, matchCase } } },
            },
        });

        Assert.True(DictationConfigLoader.TryParse(json, out TextPipelineConfig config, out string? error), error);

        Assert.Equal(new CleanupOptions(
            (cleanupSeed & 1) != 0,
            (cleanupSeed & 2) != 0,
            (cleanupSeed & 4) != 0,
            (cleanupSeed & 8) != 0), config.Cleanup);
        Assert.Equal(2, config.Replacements.Count);
        Assert.Equal(text1, config.Replacements[0].From);
        Assert.Equal(target2, config.Replacements[0].To);
        Assert.Equal(matchCase, config.Replacements[0].MatchCase);
        Assert.Equal(text2, config.Replacements[1].From);
        AppRuleSet app = Assert.Single(config.Apps);
        Assert.Equal(appId, app.AppId);
        Assert.Equal(text1, Assert.Single(app.Replacements).From);
        return true;
    }
}
