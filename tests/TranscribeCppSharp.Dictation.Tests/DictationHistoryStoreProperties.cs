using FsCheck.Xunit;
using Xunit;

namespace TranscribeCppSharp.Dictation.Tests;

/// <summary>Properties of saving, listing and reading history entries.</summary>
public class DictationHistoryStoreProperties
{
    private static string NewDirectory()
        => Path.Combine(Path.GetTempPath(), "tcs-history-prop-" + Guid.NewGuid().ToString("N"));

    [Property(MaxTest = 40)]
    public bool AnyEntryRoundTripsThroughTheStore(
        string raw, string delivered, string? model, string? appId, string? delivery, string? error, int savedSeed, int durationSeed)
    {
        raw ??= string.Empty;
        delivered ??= string.Empty;
        DateTimeOffset savedAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(savedSeed & 0x7FFFFFFF);
        long? duration = (durationSeed & 1) == 0 ? null : (durationSeed & 0x7FFFFFFF);
        string dir = NewDirectory();
        try
        {
            var store = new DictationHistoryStore(dir);
            var input = new DictationHistoryEntry
            {
                SavedAt = savedAt,
                RawText = raw,
                DeliveredText = delivered,
                Model = model,
                AppId = appId,
                DurationMs = duration,
                Delivery = delivery,
                Error = error,
            };

            DictationHistoryEntry saved = store.Save(input);
            DictationHistoryEntry? read = store.Get(saved.Id!);
            DictationHistoryEntry listed = Assert.Single(store.List());

            Assert.NotNull(read);
            foreach (DictationHistoryEntry entry in new[] { read, listed })
            {
                Assert.Equal(savedAt, entry.SavedAt);
                Assert.Equal(raw, entry.RawText);
                Assert.Equal(delivered, entry.DeliveredText);
                Assert.Equal(model, entry.Model);
                Assert.Equal(appId, entry.AppId);
                Assert.Equal(duration, entry.DurationMs);
                Assert.Equal(delivery, entry.Delivery);
                Assert.Equal(error, entry.Error);
            }

            return true;
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Property(MaxTest = 25)]
    public bool DeleteRemovesExactlyTheChosenEntry(int seed)
    {
        string dir = NewDirectory();
        try
        {
            var store = new DictationHistoryStore(dir);
            DateTimeOffset start = new(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
            int count = 1 + ((seed & 0x7FFFFFFF) % 4);
            var ids = new List<string>();
            for (int i = 0; i < count; i++)
            {
                DictationHistoryEntry saved = store.Save(new DictationHistoryEntry
                {
                    SavedAt = start.AddMilliseconds(i),
                    RawText = "entry" + i,
                    DeliveredText = "entry" + i,
                });
                ids.Add(saved.Id!);
            }

            int chosen = ((seed >> 4) & 0x7FFFFFFF) % count;
            string target = ids[chosen];
            Assert.True(store.Delete(target));
            Assert.False(store.Delete(target));

            var remaining = store.List();
            Assert.Equal(count - 1, remaining.Count);
            Assert.DoesNotContain(remaining, e => e.Id == target);
            foreach (string id in ids.Where(id => id != target))
            {
                Assert.Contains(remaining, e => e.Id == id);
            }

            return true;
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Property(MaxTest = 30)]
    public bool ListIsAlwaysOrderedNewestFirstWithUniqueIds(int seed)
    {
        string dir = NewDirectory();
        try
        {
            var store = new DictationHistoryStore(dir);
            DateTimeOffset start = new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);
            int count = 1 + ((seed & 0x7FFFFFFF) % 5);
            for (int i = 0; i < count; i++)
            {
                DateTimeOffset stamp = start.AddSeconds((seed >> (i + 1)) & 0x7);
                store.Save(new DictationHistoryEntry { SavedAt = stamp, RawText = "t" + i, DeliveredText = "t" + i });
            }

            var entries = store.List();
            Assert.Equal(count, entries.Count);
            Assert.Equal(count, entries.Select(e => e.Id).Distinct().Count());
            for (int i = 1; i < entries.Count; i++)
            {
                DateTimeOffset previous = entries[i - 1].SavedAt;
                DateTimeOffset current = entries[i].SavedAt;
                Assert.True(previous > current || (previous == current && string.CompareOrdinal(entries[i - 1].FilePath, entries[i].FilePath) >= 0));
            }

            return true;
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
