using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TranscribeCppSharp.Voiceprint;
using Xunit;

namespace TranscribeCppSharp.Voiceprint.Tests;

/// <summary>
/// Tracker limits and the failure path: bounded history and rollback when the
/// known-voiceprint store rejects the write.
/// </summary>
public sealed class UnknownSpeakerTrackerLifecycleTests
{
    [Fact]
    public async Task OptionsBoundEmbeddingsAndSources()
    {
        var store = new InMemoryUnknownSpeakerStore();
        var tracker = new UnknownSpeakerTracker(
            store,
            "model-v1",
            new AmbiguityPolicy(MinScore: 0.5, MinMargin: 0.0),
            options: new UnknownSpeakerTrackerOptions(
                MaxEmbeddingsPerUnknown: 2,
                MaxSources: 3,
                MaxSourcesPerTranscript: 1));

        foreach (string transcriptId in new[] { "t1", "t1", "t2", "t3" })
        {
            await tracker.RecordUnknownAsync(
                transcriptId,
                Snippet(1, transcriptId),
                [1f, 0f]);
        }

        UnknownSpeaker saved = Assert.Single(await store.LoadAsync());
        Assert.Equal(2, saved.Embeddings.Count);
        Assert.Equal(2, saved.SourceSampleCount);
        Assert.Equal(3, saved.Sources.Count);
        Assert.Equal(["t1", "t2", "t3"], saved.Sources.Select(source => source.TranscriptId));
    }

    [Fact]
    public async Task FailedVoiceprintWriteRollsTheUnknownBackToPending()
    {
        var unknownStore = new InMemoryUnknownSpeakerStore();
        var tracker = new UnknownSpeakerTracker(
            unknownStore,
            "model-v1",
            new AmbiguityPolicy(MinScore: 0.5, MinMargin: 0.0),
            new FailingVoiceprintStore());

        UnknownSpeaker pending = await tracker.RecordUnknownAsync("t1", Snippet(1, "a"), [1f, 0f]);

        await Assert.ThrowsAsync<IOException>(async () =>
            await tracker.IdentifyLaterAsync(pending.UnknownId, "person-1", "Alice"));

        UnknownSpeaker after = Assert.Single(await unknownStore.LoadAsync());
        Assert.Equal(UnknownSpeakerStatus.Pending, after.Status);
        Assert.Null(after.PersonId);
    }

    private static SpeakerSnippet Snippet(int speakerId, string marker) => new(
        speakerId,
        TimeSpan.Zero,
        TimeSpan.FromSeconds(1),
        [1f, 0f, marker.Length],
        DiarizationProbability: float.NaN);

    private sealed class InMemoryUnknownSpeakerStore : IUnknownSpeakerStore
    {
        private readonly List<UnknownSpeaker> speakers = [];

        public ValueTask<IReadOnlyList<UnknownSpeaker>> LoadAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<UnknownSpeaker>>(speakers.ToArray());

        public ValueTask<UnknownSpeaker> AddOrUpdateAsync(UnknownSpeaker speaker, CancellationToken cancellationToken = default)
        {
            speakers.RemoveAll(item => item.UnknownId == speaker.UnknownId);
            speakers.Add(speaker);
            return ValueTask.FromResult(speaker);
        }

        public ValueTask<bool> RemoveAsync(string unknownId, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(speakers.RemoveAll(item => item.UnknownId == unknownId) > 0);
    }

    private sealed class FailingVoiceprintStore : IVoiceprintStore
    {
        public ValueTask<IReadOnlyList<Voiceprint>> LoadAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<Voiceprint>>([]);

        public ValueTask<Voiceprint> AddOrUpdateAsync(Voiceprint voiceprint, CancellationToken cancellationToken = default)
            => throw new IOException("voiceprint store unavailable");

        public ValueTask<bool> RemoveAsync(string personId, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(false);
    }
}
