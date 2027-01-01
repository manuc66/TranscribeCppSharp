using FsCheck.Xunit;
using LexiSharp.Linguistics;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for local history search.</summary>
public class DictationHistorySearchTests
{
    private static readonly DateTimeOffset BaseTime = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static DictationHistoryEntry Make(
        int minute, string raw, string delivered, string? app = null, string? file = null)
        => new()
        {
            SavedAt = BaseTime.AddMinutes(minute),
            RawText = raw,
            DeliveredText = delivered,
            AppId = app,
            FilePath = file ?? $"/history/20270101-00{minute:00}-000.json",
        };

    [Fact]
    public void EmptyQueryReturnsAllEntriesNewestFirst()
    {
        var entries = new[]
        {
            Make(1, "alpha", "alpha"),
            Make(3, "beta", "beta"),
            Make(2, "gamma", "gamma"),
        };

        var result = DictationHistorySearch.Search(entries, "   ");

        Assert.Equal(["beta", "gamma", "alpha"], result.Select(e => e.RawText));
    }

    [Fact]
    public void SearchIsCaseInsensitiveSubstringOverRawAndDeliveredText()
    {
        var entries = new[]
        {
            Make(1, "OpenAI API", "OpenAI API"),
            Make(2, "the delivered text changed", "zzz OPENAI zzz"),
            Make(3, "nothing here", "nothing here"),
        };

        var result = DictationHistorySearch.Search(entries, "openai");

        Assert.Equal(2, result.Count);
        Assert.Contains(result, e => e.RawText == "OpenAI API");
        Assert.Contains(result, e => e.RawText == "the delivered text changed");
    }

    [Fact]
    public void ShortFocusedTextRanksAboveALongerMixedDocument()
    {
        var entries = new[]
        {
            Make(1, "the delivered text changed and mentions openai once", "zzz"),
            Make(2, "openai", "openai"),
        };

        var result = DictationHistorySearch.Search(entries, "openai");

        Assert.Equal("openai", result[0].RawText);
    }

    [Fact]
    public void AccentsAndCaseAreFoldedByTheLexiSharpTokenizer()
    {
        var entries = new[] { Make(1, "Café crème", "Café crème") };

        Assert.Single(DictationHistorySearch.Search(entries, "cafe"));
        Assert.Single(DictationHistorySearch.Search(entries, "CREME"));
    }

    [Fact]
    public void PunctuationOnlyQueryMatchesNothing()
    {
        var entries = new[] { Make(1, "hello", "hello") };

        Assert.Empty(DictationHistorySearch.Search(entries, "..."));
    }

    [Fact]
    public void AllTermsMustMatchAcrossTheEntry()
    {
        var entries = new[]
        {
            Make(1, "openai release notes", "openai"),
            Make(2, "openai only", "openai"),
            Make(3, "release only", "release"),
        };

        var result = DictationHistorySearch.Search(entries, "openai release");

        Assert.Equal("openai release notes", Assert.Single(result).RawText);
    }

    [Fact]
    public void LimitBoundsTheResultAndInvalidLimitThrows()
    {
        var entries = new[] { Make(1, "one", "one"), Make(2, "two", "two"), Make(3, "three", "three") };

        var result = DictationHistorySearch.Search(entries, null, limit: 2);

        Assert.Equal(["three", "two"], result.Select(e => e.RawText));
        Assert.Throws<ArgumentOutOfRangeException>(() => DictationHistorySearch.Search(entries, null, limit: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DictationHistorySearch.Search(entries, null, limit: -1));
    }

    [Fact]
    public void DuplicateTermsDoNotChangeTheResult()
    {
        var entries = new[] { Make(1, "openai", "openai"), Make(2, "other", "other") };

        Assert.Equal(
            DictationHistorySearch.Search(entries, "openai").Select(e => e.RawText),
            DictationHistorySearch.Search(entries, "openai OPENAI").Select(e => e.RawText));
    }
}

/// <summary>Properties of local history search.</summary>
public class DictationHistorySearchProperties
{
    private static readonly DateTimeOffset BaseTime = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static DictationHistoryEntry[] MakeEntries(int seed)
    {
        int count = 1 + ((seed & 0x7FFFFFFF) % 4);
        var entries = new DictationHistoryEntry[count];
        for (int i = 0; i < count; i++)
        {
            string text = ((seed >> (i * 2)) & 1) == 0 ? "alpha beta" : "gamma delta";
            entries[i] = new DictationHistoryEntry
            {
                SavedAt = BaseTime.AddMinutes(i),
                RawText = text,
                DeliveredText = text,
                FilePath = $"/history/{i:000}.json",
            };
        }

        return entries;
    }

    private static bool Matches(DictationHistoryEntry entry, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        IReadOnlyList<string> tokens = Tokenizer.Default.Tokenize(query);
        if (tokens.Count == 0)
        {
            return false;
        }

        var documentTokens = new HashSet<string>(Tokenizer.Default.Tokenize(entry.RawText), StringComparer.Ordinal);
        documentTokens.UnionWith(Tokenizer.Default.Tokenize(entry.DeliveredText));
        return tokens.All(documentTokens.Contains);
    }

    [Property(MaxTest = 300)]
    public bool ReturnedEntriesAreExactlyTheMatchingOnesInOrder(int entriesSeed, string? query, int limitSeed)
    {
        DictationHistoryEntry[] entries = MakeEntries(entriesSeed);
        int limit = 1 + ((limitSeed & 0x7FFFFFFF) % 6);

        var result = DictationHistorySearch.Search(entries, query, limit);

        var expected = DictationHistorySearch.Search(entries, query)
            .Take(limit)
            .Select(e => e.FilePath)
            .ToArray();

        Assert.Equal(expected, result.Select(e => e.FilePath));
        Assert.True(result.Count <= limit);
        foreach (DictationHistoryEntry entry in result)
        {
            Assert.True(Matches(entry, query), $"entry {entry.RawText} does not match every query token");
        }

        return true;
    }

    [Property(MaxTest = 200)]
    public bool NoMatchingEntryIsOmitted(int entriesSeed, string? query)
    {
        DictationHistoryEntry[] entries = MakeEntries(entriesSeed);
        var result = DictationHistorySearch.Search(entries, query);
        var returned = result.Select(e => e.FilePath).ToHashSet();

        foreach (DictationHistoryEntry entry in entries)
        {
            bool matches = Matches(entry, query);
            Assert.Equal(matches, returned.Contains(entry.FilePath));
        }

        return true;
    }

    [Property(MaxTest = 150)]
    public bool ResultIsDeterministicAndBlankQueryOrdersNewestFirst(int entriesSeed, string? query)
    {
        DictationHistoryEntry[] entries = MakeEntries(entriesSeed);
        var first = DictationHistorySearch.Search(entries, query);
        var second = DictationHistorySearch.Search(entries.AsEnumerable().Reverse().ToArray(), query);

        Assert.Equal(first.Select(e => e.FilePath), second.Select(e => e.FilePath));
        if (string.IsNullOrWhiteSpace(query))
        {
            for (int i = 1; i < first.Count; i++)
            {
                Assert.True(first[i - 1].SavedAt >= first[i].SavedAt);
            }
        }

        return true;
    }
}
