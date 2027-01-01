using System.Text.Json;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for the local dictation history store.</summary>
public class DictationHistoryStoreTests
{
    private static string NewDirectory()
        => Path.Combine(Path.GetTempPath(), "tcs-history-" + Guid.NewGuid().ToString("N"));

    private static DictationHistoryEntry Entry(DateTimeOffset? savedAt = null, string text = "hello world")
        => new()
        {
            SavedAt = savedAt ?? DateTimeOffset.Now,
            RawText = text,
            DeliveredText = text,
            Model = "test-model.gguf",
            AppId = "code",
            DurationMs = 1234,
            Delivery = "pasted",
        };

    [Fact]
    public void SaveWritesAVersionedOwnerOnlyFile()
    {
        string dir = NewDirectory();
        try
        {
            var store = new DictationHistoryStore(dir);
            DictationHistoryEntry saved = store.Save(Entry());

            Assert.NotNull(saved.FilePath);
            Assert.True(File.Exists(saved.FilePath));
            Assert.NotNull(saved.Id);
            Assert.EndsWith(".json", saved.FilePath, StringComparison.Ordinal);

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(saved.FilePath));
            Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
            Assert.Equal("hello world", doc.RootElement.GetProperty("rawText").GetString());
            Assert.Equal("hello world", doc.RootElement.GetProperty("deliveredText").GetString());
            Assert.Equal("code", doc.RootElement.GetProperty("appId").GetString());

            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode dirMode = File.GetUnixFileMode(dir);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, dirMode);
                UnixFileMode fileMode = File.GetUnixFileMode(saved.FilePath);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, fileMode);
            }

            Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp*"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ListOrdersNewestFirstAndGetFindsById()
    {
        string dir = NewDirectory();
        try
        {
            var store = new DictationHistoryStore(dir);
            DateTimeOffset older = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
            DictationHistoryEntry first = store.Save(Entry(older, "older"));
            DictationHistoryEntry second = store.Save(Entry(older.AddMinutes(1), "newer"));

            var listed = store.List();
            Assert.Equal(2, listed.Count);
            Assert.Equal(second.Id, listed[0].Id);
            Assert.Equal(first.Id, listed[1].Id);

            DictationHistoryEntry? found = store.Get(second.Id!);
            Assert.NotNull(found);
            Assert.Equal("newer", found.RawText);
            Assert.Equal("code", found.AppId);
            Assert.Equal(1234, found.DurationMs);
            Assert.Null(store.Get("does-not-exist"));
            Assert.Null(store.Get("../escape"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SameTimestampSavesGetDistinctIds()
    {
        string dir = NewDirectory();
        try
        {
            var store = new DictationHistoryStore(dir);
            DateTimeOffset stamp = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
            DictationHistoryEntry first = store.Save(Entry(stamp, "one"));
            DictationHistoryEntry second = store.Save(Entry(stamp, "two"));

            Assert.NotEqual(first.Id, second.Id);
            Assert.Equal(2, store.List().Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void UnreadableFilesAreSkippedAndCounted()
    {
        string dir = NewDirectory();
        try
        {
            var store = new DictationHistoryStore(dir);
            store.Save(Entry());
            File.WriteAllText(Path.Combine(dir, "corrupt.json"), "{ not json");
            File.WriteAllText(Path.Combine(dir, "version2.json"), """{"version": 2, "savedAt": "2027-01-01T00:00:00Z", "rawText": "x", "deliveredText": "x"}""");
            File.WriteAllText(Path.Combine(dir, "missing-fields.json"), """{"version": 1}""");

            DictationHistoryListing listing = store.ListDetailed();

            Assert.Single(listing.Entries);
            Assert.Equal(3, listing.UnreadableCount);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DeleteRemovesOnlyTheMatchingEntryAndRejectsTraversal()
    {
        string dir = NewDirectory();
        try
        {
            var store = new DictationHistoryStore(dir);
            DictationHistoryEntry first = store.Save(Entry(text: "one"));
            DictationHistoryEntry second = store.Save(Entry(text: "two"));

            Assert.False(store.Delete("../escape"));
            Assert.False(store.Delete("does-not-exist"));
            Assert.True(store.Delete(first.Id!));
            Assert.Null(store.Get(first.Id!));
            Assert.NotNull(store.Get(second.Id!));
            Assert.False(store.Delete(first.Id!));
            Assert.Single(store.List());
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void MissingDirectoryIsAnEmptyHistory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tcs-missing-history-" + Guid.NewGuid().ToString("N"));
        var store = new DictationHistoryStore(dir);

        DictationHistoryListing listing = store.ListDetailed();

        Assert.Empty(listing.Entries);
        Assert.Equal(0, listing.UnreadableCount);
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void OversizedEntryIsRejectedOnSave()
    {
        string dir = NewDirectory();
        try
        {
            var store = new DictationHistoryStore(dir);
            string huge = new('a', (int)DictationHistoryStore.MaxDocumentBytes + 1);

            Assert.Throws<InvalidDataException>(() => store.Save(Entry(text: huge)));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
