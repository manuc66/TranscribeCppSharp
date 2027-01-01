using System.Text.Json;
using FsCheck.Xunit;
using TranscribeCppSharp.Cli;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for `transcribe history`.</summary>
public class HistoryCommandTests
{
    private static string NewDirectory()
        => Path.Combine(Path.GetTempPath(), "tcs-history-cli-" + Guid.NewGuid().ToString("N"));

    private static (DictationHistoryStore Store, DictationHistoryEntry Newer, DictationHistoryEntry Older) Seed()
    {
        var store = new DictationHistoryStore(NewDirectory());
        DictationHistoryEntry older = store.Save(new DictationHistoryEntry
        {
            SavedAt = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero),
            RawText = "open ai older",
            DeliveredText = "OpenAI older",
            AppId = "firefox",
            Delivery = "clipboard",
        });
        DictationHistoryEntry newer = store.Save(new DictationHistoryEntry
        {
            SavedAt = new DateTimeOffset(2027, 1, 1, 11, 0, 0, TimeSpan.Zero),
            RawText = "open ai newer",
            DeliveredText = "OpenAI newer",
            AppId = "code",
            Model = "model.gguf",
            DurationMs = 2000,
            Delivery = "pasted",
        });
        return (store, newer, older);
    }

    private static (int Exit, string Out, string Err) Run(DictationHistoryStore store, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = HistoryCommand.Run(args, output, error, store);
        return (exit, output.ToString(), error.ToString());
    }

    [Fact]
    public void ListPrintsNewestFirstAndHonoursLimit()
    {
        var (store, newer, older) = Seed();
        try
        {
            var all = Run(store, "list");
            Assert.Equal(0, all.Exit);
            string[] lines = all.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length);
            Assert.Contains(newer.Id!, lines[0], StringComparison.Ordinal);
            Assert.Contains("OpenAI newer", lines[0], StringComparison.Ordinal);
            Assert.Contains(older.Id!, lines[1], StringComparison.Ordinal);

            var limited = Run(store, "list", "--limit", "1");
            Assert.Equal(0, limited.Exit);
            Assert.Single(limited.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains(newer.Id!, limited.Out, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(store.DirectoryPath, recursive: true);
        }
    }

    [Fact]
    public void SearchFiltersAndJsonPrintsAnArray()
    {
        var (store, _, _) = Seed();
        try
        {
            var human = Run(store, "search", "older");
            Assert.Equal(0, human.Exit);
            Assert.Contains("OpenAI older", human.Out, StringComparison.Ordinal);
            Assert.DoesNotContain("newer", human.Out, StringComparison.Ordinal);

            var json = Run(store, "search", "openai", "--json");
            Assert.Equal(0, json.Exit);
            using JsonDocument doc = JsonDocument.Parse(json.Out);
            Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
            Assert.Equal(2, doc.RootElement.GetArrayLength());

            var limited = Run(store, "search", "openai", "--limit", "1", "--json");
            using JsonDocument limitedDoc = JsonDocument.Parse(limited.Out);
            Assert.Equal(1, limitedDoc.RootElement.GetArrayLength());
        }
        finally
        {
            Directory.Delete(store.DirectoryPath, recursive: true);
        }
    }

    [Fact]
    public void ShowPrintsAnEntryInHumanAndJsonForms()
    {
        var (store, newer, _) = Seed();
        try
        {
            var human = Run(store, "show", newer.Id!);
            Assert.Equal(0, human.Exit);
            Assert.Contains("raw", human.Out, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("open ai newer", human.Out, StringComparison.Ordinal);
            Assert.Contains("OpenAI newer", human.Out, StringComparison.Ordinal);
            Assert.Contains("pasted", human.Out, StringComparison.Ordinal);

            var json = Run(store, "show", newer.Id!, "--json");
            Assert.Equal(0, json.Exit);
            using JsonDocument doc = JsonDocument.Parse(json.Out);
            Assert.Equal("open ai newer", doc.RootElement.GetProperty("rawText").GetString());
            Assert.Equal(newer.Id, doc.RootElement.GetProperty("id").GetString());
        }
        finally
        {
            Directory.Delete(store.DirectoryPath, recursive: true);
        }
    }

    [Fact]
    public void DeleteRequiresConfirmationAndRemovesOnlyThatEntry()
    {
        var (store, newer, older) = Seed();
        try
        {
            var refused = Run(store, "delete", newer.Id!);
            Assert.Equal(1, refused.Exit);
            Assert.Contains("--yes", refused.Err, StringComparison.Ordinal);
            Assert.NotNull(store.Get(newer.Id!));

            var deleted = Run(store, "delete", newer.Id!, "--yes");
            Assert.Equal(0, deleted.Exit);
            Assert.Contains(newer.Id!, deleted.Out, StringComparison.Ordinal);
            Assert.Null(store.Get(newer.Id!));
            Assert.NotNull(store.Get(older.Id!));

            var again = Run(store, "delete", newer.Id!, "--yes");
            Assert.Equal(1, again.Exit);
            Assert.Contains(newer.Id!, again.Err, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(store.DirectoryPath))
            {
                Directory.Delete(store.DirectoryPath, recursive: true);
            }
        }
    }

    [Fact]
    public void ShowUnknownIdFailsWithAnError()
    {
        var (store, _, _) = Seed();
        try
        {
            var result = Run(store, "show", "missing");
            Assert.Equal(1, result.Exit);
            Assert.Empty(result.Out);
            Assert.Contains("missing", result.Err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(store.DirectoryPath, recursive: true);
        }
    }

    [Fact]
    public void EmptyHistoryPrintsNothingHumanAndEmptyJsonArray()
    {
        var store = new DictationHistoryStore(NewDirectory());
        try
        {
            var human = Run(store, "list");
            Assert.Equal(0, human.Exit);
            Assert.Equal(string.Empty, human.Out);

            var json = Run(store, "list", "--json");
            Assert.Equal(0, json.Exit);
            using JsonDocument doc = JsonDocument.Parse(json.Out);
            Assert.Equal(0, doc.RootElement.GetArrayLength());
        }
        finally
        {
            if (Directory.Exists(store.DirectoryPath))
            {
                Directory.Delete(store.DirectoryPath, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("search")]
    [InlineData("search", "--limit", "0", "foo")]
    [InlineData("search", "--limit", "abc", "foo")]
    [InlineData("list", "--limit")]
    [InlineData("list", "--unknown")]
    [InlineData("show")]
    [InlineData("delete")]
    [InlineData("delete", "some-id")]
    [InlineData("unknown-command")]
    public void InvalidInvocationsFailWithAnError(string first, params string[] rest)
    {
        var store = new DictationHistoryStore(NewDirectory());
        var args = new[] { first }.Concat(rest).ToArray();
        var result = Run(store, args);

        Assert.Equal(1, result.Exit);
        Assert.False(string.IsNullOrWhiteSpace(result.Err));
    }

    [Fact]
    public void HelpPrintsUsageWithoutTouchingTheStore()
    {
        var result = Run(new DictationHistoryStore(NewDirectory()), "--help");

        Assert.Equal(0, result.Exit);
        Assert.Contains("history", result.Out, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("search", result.Out, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TranscribeCommandRoutesHistoryBeforeNativeInitialisation()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = TranscribeCommand.Run(["history", "--help"], output, error);

        Assert.Equal(0, exit);
        Assert.Contains("search", output.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Properties of the one-line preview helper.</summary>
public class HistoryCommandPreviewProperties
{
    [Property(MaxTest = 200)]
    public bool PreviewIsSingleLineBoundedAndTrimmed(string? text, int maxSeed)
    {
        int max = 1 + ((maxSeed & 0x7FFFFFFF) % 60);
        string preview = HistoryCommand.Preview(text, max);

        Assert.DoesNotContain('\n', preview);
        Assert.DoesNotContain('\r', preview);
        Assert.DoesNotContain('\t', preview);
        Assert.Equal(preview.Trim(), preview);
        Assert.True(preview.Length <= max + 1, $"preview length {preview.Length} exceeds {max + 1}");
        return true;
    }
}
