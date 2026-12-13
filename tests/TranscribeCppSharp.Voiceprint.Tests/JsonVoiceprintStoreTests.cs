namespace TranscribeCppSharp.Voiceprint.Tests;

using System;
using System.IO;
using System.Threading.Tasks;
using TranscribeCppSharp.Voiceprint;
using Xunit;

public sealed class JsonVoiceprintStoreTests
{
    [Fact]
    public async Task SavesAndLoadsLocalVoiceprintsWithoutAudio()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tcs-voiceprint-tests-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "voiceprints.json");
        var store = new JsonVoiceprintStore(path);
        var voiceprint = new Voiceprint(
            "p1",
            "Alice",
            "model-v1",
            Dimension: 2,
            Embeddings: [[1f, 0f]],
            CreatedAt: DateTimeOffset.UnixEpoch,
            SourceSampleCount: 1);

        await store.AddOrUpdateAsync(voiceprint);
        var loaded = await store.LoadAsync();

        Voiceprint saved = Assert.Single(loaded);
        Assert.Equal("Alice", saved.DisplayName);
        Assert.Equal(2, saved.Dimension);
        Assert.True(await store.RemoveAsync("p1"));
        Assert.Empty(await store.LoadAsync());

        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentWritersDoNotLoseUpdates()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tcs-voiceprint-tests-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "voiceprints.json");

        try
        {
            var first = new JsonVoiceprintStore(path);
            var second = new JsonVoiceprintStore(path);
            await Task.WhenAll(Enumerable.Range(0, 20)
                .Select(index => (index % 2 == 0 ? first : second)
                    .AddOrUpdateAsync(Print($"p{index}")).AsTask()));

            IReadOnlyList<Voiceprint> loaded = await first.LoadAsync();
            Assert.Equal(20, loaded.Count);
            Assert.Equal(
                Enumerable.Range(0, 20).Select(index => $"p{index}").OrderBy(id => id, StringComparer.Ordinal),
                loaded.Select(item => item.PersonId).OrderBy(id => id, StringComparer.Ordinal));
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
    [Trait("Category", "Stress")]
    public async Task RepeatedWriteLoadRemoveLeavesTheStoreValidAndClean()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tcs-voiceprint-stress-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "voiceprints.json");

        try
        {
            var store = new JsonVoiceprintStore(path);
            for (int i = 0; i < 200; i++)
            {
                await store.AddOrUpdateAsync(Print("p1"));
                Assert.Single(await store.LoadAsync());
                Assert.True(await store.RemoveAsync("p1"));
            }

            Assert.Empty(await store.LoadAsync());
            Assert.DoesNotContain(
                Directory.EnumerateFiles(dir),
                file => file.EndsWith(".tmp", StringComparison.Ordinal));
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
    public async Task InvalidVoiceprintsAreRejectedBeforeWriting()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tcs-voiceprint-tests-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "voiceprints.json");

        try
        {
            var store = new JsonVoiceprintStore(path);
            Voiceprint valid = Print("p1");

            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.AddOrUpdateAsync(valid with { PersonId = " " }).AsTask());
            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.AddOrUpdateAsync(valid with { DisplayName = string.Empty }).AsTask());
            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.AddOrUpdateAsync(valid with { EmbeddingModelId = string.Empty }).AsTask());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                store.AddOrUpdateAsync(valid with { Dimension = 0 }).AsTask());
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                store.AddOrUpdateAsync(valid with { Embeddings = null! }).AsTask());

            Assert.False(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static Voiceprint Print(string id) => new(
        id,
        id,
        "model-v1",
        Dimension: 2,
        Embeddings: [[1f, 0f]],
        CreatedAt: DateTimeOffset.UnixEpoch,
        SourceSampleCount: 1);
}
