using FsCheck.Xunit;
using TranscribeCppSharp.Dictation.Desktop;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Example tests for the dictation history window view model.</summary>
public class HistoryViewModelTests
{
    private static string NewDirectory()
        => Path.Combine(Path.GetTempPath(), "tcs-history-vm-" + Guid.NewGuid().ToString("N"));

    private static (DictationHistoryStore Store, DictationHistoryEntry Older, DictationHistoryEntry Newer) Seed()
    {
        var store = new DictationHistoryStore(NewDirectory());
        DictationHistoryEntry older = store.Save(new DictationHistoryEntry
        {
            SavedAt = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero),
            RawText = "open ai older",
            DeliveredText = "OpenAI older",
            AppId = "firefox",
            Delivery = "clipboard",
            Model = "model-a.gguf",
            DurationMs = 1100,
        });
        DictationHistoryEntry newer = store.Save(new DictationHistoryEntry
        {
            SavedAt = new DateTimeOffset(2027, 1, 1, 11, 0, 0, TimeSpan.Zero),
            RawText = "open ai newer",
            DeliveredText = "OpenAI newer",
            AppId = "code",
            Delivery = "pasted",
            Model = "model-b.gguf",
            DurationMs = 2200,
        });
        return (store, older, newer);
    }

    private static string? Cleanup(DictationHistoryStore store)
    {
        if (Directory.Exists(store.DirectoryPath))
        {
            Directory.Delete(store.DirectoryPath, recursive: true);
        }

        return null;
    }

    [Fact]
    public void RefreshListsNewestFirstAndSelectsTheFirstEntryWithItsDetail()
    {
        var (store, _, newer) = Seed();
        try
        {
            var vm = new HistoryViewModel(store, _ => { });
            vm.Refresh();

            Assert.Equal(2, vm.Entries.Count);
            Assert.Equal(newer.Id, vm.Entries[0].Id);
            Assert.Equal(newer.Id, vm.SelectedEntry?.Id);
            Assert.Equal("open ai newer", vm.SelectedEntry?.RawText);
            Assert.Equal("OpenAI newer", vm.SelectedEntry?.DeliveredText);
            Assert.Equal("code", vm.SelectedEntry?.App);
            Assert.Equal("pasted", vm.SelectedEntry?.Delivery);
            Assert.Equal("model-b.gguf", vm.SelectedEntry?.Model);
            Assert.Equal("2200 ms", vm.SelectedEntry?.Duration);
            Assert.Null(vm.Status);
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Fact]
    public void SetQueryFiltersWithLexiSharpAndKeepsSelectionWhenStillListed()
    {
        var (store, older, _) = Seed();
        try
        {
            var vm = new HistoryViewModel(store, _ => { });
            vm.Refresh();
            vm.Select(vm.Entries.Single(r => r.Id == older.Id));

            vm.SetQuery("older");
            Assert.Equal(older.Id, Assert.Single(vm.Entries).Id);
            Assert.Equal(older.Id, vm.SelectedEntry?.Id);

            vm.SetQuery("");
            Assert.Equal(2, vm.Entries.Count);
            Assert.Equal(older.Id, vm.SelectedEntry?.Id);

            vm.SetQuery("no-such-word");
            Assert.Empty(vm.Entries);
            Assert.Null(vm.SelectedEntry);
            Assert.False(vm.CopySelected());
            Assert.False(vm.DeleteSelected());
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Fact]
    public void AccentsAndCaseAreFoldedInTheWindowSearch()
    {
        var (store, _, _) = Seed();
        try
        {
            var vm = new HistoryViewModel(store, _ => { });
            vm.SetQuery("OPENAI");

            Assert.Equal(2, vm.Entries.Count);
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Fact]
    public void SelectChangesSelectionAndNullClearsIt()
    {
        var (store, older, _) = Seed();
        try
        {
            var vm = new HistoryViewModel(store, _ => { });
            vm.Refresh();
            HistoryRow olderRow = vm.Entries.Single(r => r.Id == older.Id);

            vm.Select(olderRow);
            Assert.Equal(older.Id, vm.SelectedEntry?.Id);

            vm.Select(null);
            Assert.Null(vm.SelectedEntry);
            Assert.False(vm.CopySelected());
            Assert.False(vm.DeleteSelected());
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Fact]
    public void CopySelectedCopiesDeliveredTextAndReportsClipboardFailure()
    {
        var (store, older, _) = Seed();
        try
        {
            var copied = new List<string>();
            var vm = new HistoryViewModel(store, copied.Add);
            vm.Refresh();
            vm.Select(vm.Entries.Single(r => r.Id == older.Id));

            Assert.True(vm.CopySelected());
            Assert.Equal("OpenAI older", Assert.Single(copied));
            Assert.Contains("Copied", vm.Status, StringComparison.Ordinal);

            var failing = new HistoryViewModel(
                store,
                _ => throw new InvalidOperationException("no clipboard tool"));
            failing.Refresh();
            failing.Select(failing.Entries.Single(r => r.Id == older.Id));
            Assert.False(failing.CopySelected());
            Assert.Contains("no clipboard tool", failing.Status, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Fact]
    public void DeleteSelectedRemovesTheEntryAndSelectsTheRemainingOne()
    {
        var (store, older, newer) = Seed();
        try
        {
            var vm = new HistoryViewModel(store, _ => { });
            vm.Refresh();
            Assert.Equal(newer.Id, vm.SelectedEntry?.Id);

            Assert.True(vm.DeleteSelected());

            Assert.Null(store.Get(newer.Id!));
            Assert.NotNull(store.Get(older.Id!));
            Assert.Equal(older.Id, Assert.Single(vm.Entries).Id);
            Assert.Equal(older.Id, vm.SelectedEntry?.Id);
            Assert.Contains("Deleted", vm.Status, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Fact]
    public void DeleteWhenTheFileDisappearedReportsItAndRefreshes()
    {
        var (store, older, _) = Seed();
        try
        {
            var vm = new HistoryViewModel(store, _ => { });
            vm.Refresh();
            vm.Select(vm.Entries.Single(r => r.Id == older.Id));
            store.Delete(older.Id!);

            Assert.False(vm.DeleteSelected());
            Assert.Contains("gone", vm.Status, StringComparison.OrdinalIgnoreCase);
            Assert.Single(vm.Entries);
            Assert.NotEqual(older.Id, vm.SelectedEntry?.Id);
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Fact]
    public void EmptyStoreClearsEverythingAndActionsFail()
    {
        var store = new DictationHistoryStore(NewDirectory());
        try
        {
            var vm = new HistoryViewModel(store, _ => { });
            vm.Refresh();

            Assert.Empty(vm.Entries);
            Assert.Null(vm.SelectedEntry);
            Assert.False(vm.CopySelected());
            Assert.False(vm.DeleteSelected());
            Assert.False(string.IsNullOrWhiteSpace(vm.Status));
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Fact]
    public void UnreadableHistoryFilesAreCountedAndReported()
    {
        var (store, _, _) = Seed();
        try
        {
            File.WriteAllText(Path.Combine(store.DirectoryPath, "corrupt.json"), "{ not json");
            var vm = new HistoryViewModel(store, _ => { });

            vm.Refresh();

            Assert.Equal(1, vm.UnreadableCount);
            Assert.Equal(2, vm.Entries.Count);
            Assert.Contains("unreadable", vm.Status, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Cleanup(store);
        }
    }
}

/// <summary>Properties of the history view model.</summary>
public class HistoryViewModelProperties
{
    private static readonly DateTimeOffset BaseTime = new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    private static DictationHistoryStore NewStore(int seed)
    {
        var store = new DictationHistoryStore(
            Path.Combine(Path.GetTempPath(), "tcs-history-vm-prop-" + Guid.NewGuid().ToString("N")));
        int count = 1 + ((seed & 0x7FFFFFFF) % 4);
        for (int i = 0; i < count; i++)
        {
            store.Save(new DictationHistoryEntry
            {
                SavedAt = BaseTime.AddMinutes(i),
                RawText = "open ai old text " + i,
                DeliveredText = "OpenAI text " + i,
            });
        }

        return store;
    }

    private static void Cleanup(DictationHistoryStore store)
    {
        if (Directory.Exists(store.DirectoryPath))
        {
            Directory.Delete(store.DirectoryPath, recursive: true);
        }
    }

    [Property(MaxTest = 25)]
    public bool EntriesAlwaysMatchTheLibrarySearch(int seed, string? query)
    {
        DictationHistoryStore store = NewStore(seed);
        try
        {
            var vm = new HistoryViewModel(store, _ => { });
            vm.SetQuery(query ?? string.Empty);

            var expected = DictationHistorySearch.Search(store.List(), query).Select(e => e.Id).ToArray();
            Assert.Equal(expected, vm.Entries.Select(r => r.Id).ToArray());
            return true;
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Property(MaxTest = 25)]
    public bool DeleteAlwaysRemovesExactlyTheSelectedEntry(int seed)
    {
        DictationHistoryStore store = NewStore(seed);
        try
        {
            var vm = new HistoryViewModel(store, _ => { });
            vm.Refresh();
            int index = (seed >> 4 & 0x7FFFFFFF) % vm.Entries.Count;
            HistoryRow chosen = vm.Entries[index];
            var before = vm.Entries.Select(r => r.Id).ToHashSet();
            vm.Select(chosen);

            Assert.True(vm.DeleteSelected());

            var after = store.List().Select(e => e.Id!).ToHashSet();
            Assert.DoesNotContain(chosen.Id, after);
            before.Remove(chosen.Id);
            Assert.True(before.SetEquals(after));
            Assert.Equal(after, vm.Entries.Select(r => r.Id).ToHashSet());
            return true;
        }
        finally
        {
            Cleanup(store);
        }
    }

    [Property(MaxTest = 25)]
    public bool CopyAlwaysCopiesTheSelectedDeliveredText(int seed, int pickSeed)
    {
        DictationHistoryStore store = NewStore(seed);
        try
        {
            string? copied = null;
            var vm = new HistoryViewModel(store, text => copied = text);
            vm.Refresh();
            HistoryRow chosen = vm.Entries[(pickSeed & 0x7FFFFFFF) % vm.Entries.Count];
            vm.Select(chosen);

            Assert.True(vm.CopySelected());
            Assert.Equal(chosen.DeliveredText, copied);
            Assert.Equal(chosen.Id, vm.SelectedEntry?.Id);
            return true;
        }
        finally
        {
            Cleanup(store);
        }
    }
}
