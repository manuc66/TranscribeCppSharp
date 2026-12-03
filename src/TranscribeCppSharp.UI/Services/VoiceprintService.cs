namespace TranscribeCppSharp.UI.Services;

using System.Security.Cryptography;
using System.Text;
using TranscribeCppSharp;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.MeetingAnalytics;
using TranscribeCppSharp.MeetingAnalytics.Voiceprint;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.Voiceprint;

/// <summary>Local JSON voiceprints and optional speaker suggestions. No cloud and no audio storage.</summary>
public sealed class VoiceprintService : IVoiceprintService
{
    private readonly string voiceprintPath;
    private readonly string unknownPath;

    /// <summary>Creates the service with stores beside the UI settings file.</summary>
    public VoiceprintService()
        : this(DefaultVoiceprintPath(), DefaultUnknownPath())
    {
    }

    internal VoiceprintService(string voiceprintPath, string unknownPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceprintPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(unknownPath);
        this.voiceprintPath = voiceprintPath;
        this.unknownPath = unknownPath;
    }

    public async Task<IReadOnlyList<VoiceprintProfile>> LoadProfilesAsync(CancellationToken cancellationToken = default)
    {
        ProtectStores();
        IReadOnlyList<Voiceprint> voices = await new JsonVoiceprintStore(voiceprintPath)
            .LoadAsync(cancellationToken).ConfigureAwait(false);
        return voices
            .Select(voice => new VoiceprintProfile(
                voice.PersonId,
                voice.DisplayName,
                voice.SourceSampleCount,
                voice.CreatedAt))
            .OrderBy(profile => profile.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task<bool> HasStoredDataAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(HasContent(voiceprintPath) || HasContent(unknownPath));
    }

    public async Task<VoiceprintProfile> EnrollFileAsync(
        string displayName,
        string audioPath,
        VoiceprintSettings settings,
        CancellationToken cancellationToken = default)
    {
        ValidateEnrollment(displayName, audioPath, settings);
        await EnsureNameAvailableAsync(displayName, cancellationToken).ConfigureAwait(false);
        ProtectStores();
        return await Task.Run(async () =>
        {
            float[] pcm = ReadEnrollmentPcm(audioPath);
            ISpeakerEmbedder embedder = CreateEmbedder(settings);
            using var embedderLifetime = embedder as IDisposable;
            float[] embedding = await embedder.EmbedAsync(pcm, cancellationToken).ConfigureAwait(false);
            Voiceprint voice = CreateVoiceprint(displayName, settings, embedding, 1);
            await new JsonVoiceprintStore(voiceprintPath)
                .AddOrUpdateAsync(voice, cancellationToken).ConfigureAwait(false);
            ProtectStores();
            return Profile(voice);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<VoiceprintProfile> EnrollSpeakerAsync(
        TranscriptionResult result,
        string audioPath,
        int speakerId,
        string displayName,
        VoiceprintSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ValidateEnrollment(displayName, audioPath, settings);
        await EnsureNameAvailableAsync(displayName, cancellationToken).ConfigureAwait(false);
        ProtectStores();
        return await Task.Run(async () =>
        {
            float[] pcm = AudioLoader.Load(audioPath);
            IReadOnlyList<SpeakerSnippet> snippets = SpeakerSnippetExtractor.Extract(
                pcm,
                SpeakerTurns(result),
                sampleRate: 16_000,
                minTurnMs: 1000,
                maxSnippetMs: 30_000);
            SpeakerSnippet? snippet = snippets
                .Where(item => item.RunSpeakerId == speakerId)
                .OrderByDescending(item => item.Pcm16kMono.Length)
                .FirstOrDefault();
            if (snippet is null)
            {
                throw new InvalidOperationException("This speaker has no usable audio segment of at least one second.");
            }

            ISpeakerEmbedder embedder = CreateEmbedder(settings);
            using var embedderLifetime = embedder as IDisposable;
            float[] embedding = await embedder.EmbedAsync(snippet.Pcm16kMono, cancellationToken).ConfigureAwait(false);
            Voiceprint voice = CreateVoiceprint(displayName, settings, embedding, 1);
            await new JsonVoiceprintStore(voiceprintPath)
                .AddOrUpdateAsync(voice, cancellationToken).ConfigureAwait(false);
            ProtectStores();
            return Profile(voice);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<VoiceprintProfile> IdentifyUnknownAsync(
        string unknownId,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unknownId);
        ValidateDisplayName(displayName);
        await EnsureNameAvailableAsync(displayName, cancellationToken).ConfigureAwait(false);
        ProtectStores();
        var tracker = new UnknownSpeakerTracker(
            new JsonUnknownSpeakerStore(unknownPath),
            embeddingModelId: "ui-local-unknown",
            clusterPolicy: new AmbiguityPolicy(0.5, 0.05, MaxRechecks: 0),
            voiceprintStore: new JsonVoiceprintStore(voiceprintPath));
        UnknownSpeakerIdentified identified = await tracker
            .IdentifyLaterAsync(unknownId, NewPersonId(displayName), displayName.Trim(), cancellationToken)
            .ConfigureAwait(false);
        ProtectStores();
        return Profile(identified.Voiceprint);
    }

    public async Task<VoiceResolutionResult> ResolveAsync(
        TranscriptionResult result,
        string audioPath,
        VoiceprintSettings settings,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ValidateSettings(settings);
        IReadOnlyList<SpeakerSegmentResult> turns = SpeakerTurns(result);
        if (turns.Count == 0)
        {
            throw new InvalidOperationException(
                "This transcript has no speaker turns or segment-level speaker labels to identify.");
        }

        if (!File.Exists(audioPath))
        {
            throw new FileNotFoundException("The audio for this transcript was not found.", audioPath);
        }

        ProtectStores();
        return await Task.Run(async () =>
        {
            progress?.Report("Loading the local voice model…");
            ISpeakerEmbedder embedder = CreateEmbedder(settings);
            using var embedderLifetime = embedder as IDisposable;
            progress?.Report("Reading the meeting audio…");
            float[] pcm = AudioLoader.Load(audioPath);
            var resolver = new MeetingSpeakerResolver(
                embedder,
                new JsonVoiceprintStore(voiceprintPath),
                new JsonUnknownSpeakerStore(unknownPath),
                new MeetingSpeakerResolutionOptions(
                    new AmbiguityPolicy(0.5, 0.05, MaxRechecks: 1),
                    PersistUnknownSpeakers: true,
                    MaxSnippetsPerSpeaker: 3,
                    MinTurnMs: 1000,
                    MaxSnippetMs: 30_000,
                    ModelSha256: settings.ModelSha256)
                {
                    RejectDuplicatePersonMatches = true,
                    MaxSnippetOverlapRatio = 0.5,
                });
            progress?.Report("Comparing speaker segments with saved voices…");
            MeetingSpeakerResolution resolution = await resolver.ResolveAsync(
                pcm,
                turns,
                result.Words,
                transcriptId: TranscriptId(audioPath),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            ProtectStores();
            Dictionary<int, MeetingSpeakerLabel> labels = resolution.Analytics.SpeakerLabels
                .ToDictionary(label => label.SpeakerId);
            Dictionary<int, SpeakerTalkStats> stats = resolution.Analytics.Speakers
                .ToDictionary(speaker => speaker.SpeakerId);
            var speakers = resolution.Identities
                .Select(identity =>
                {
                    MeetingSpeakerLabel label = labels[identity.RunSpeakerId];
                    return new ResolvedSpeaker(
                        identity.RunSpeakerId,
                        identity.Decision,
                        identity.PersonId,
                        identity.DisplayName,
                        label.UnknownId,
                        identity.Match.EffectiveScore,
                        identity.Match.EffectiveMargin,
                        stats[identity.RunSpeakerId].TalkTime);
                })
                .OrderBy(speaker => speaker.SpeakerId)
                .ToList();
            progress?.Report($"Compared {speakers.Count} speakers.");
            return new VoiceResolutionResult(speakers);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveProfileAsync(string personId, CancellationToken cancellationToken = default)
    {
        ProtectStores();
        await new JsonVoiceprintStore(voiceprintPath).RemoveAsync(personId, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<UnknownSpeaker> unknowns = await new JsonUnknownSpeakerStore(unknownPath)
            .LoadAsync(cancellationToken).ConfigureAwait(false);
        foreach (UnknownSpeaker unknown in unknowns.Where(item => string.Equals(item.PersonId, personId, StringComparison.Ordinal)))
        {
            await new JsonUnknownSpeakerStore(unknownPath)
                .RemoveAsync(unknown.UnknownId, cancellationToken).ConfigureAwait(false);
        }

        ProtectStores();
    }

    public async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        ProtectStores();
        IReadOnlyList<Voiceprint> voices = await new JsonVoiceprintStore(voiceprintPath)
            .LoadAsync(cancellationToken).ConfigureAwait(false);
        foreach (Voiceprint voice in voices)
        {
            await new JsonVoiceprintStore(voiceprintPath)
                .RemoveAsync(voice.PersonId, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<UnknownSpeaker> unknowns = await new JsonUnknownSpeakerStore(unknownPath)
            .LoadAsync(cancellationToken).ConfigureAwait(false);
        foreach (UnknownSpeaker unknown in unknowns)
        {
            await new JsonUnknownSpeakerStore(unknownPath)
                .RemoveAsync(unknown.UnknownId, cancellationToken).ConfigureAwait(false);
        }

        ProtectStores();
    }

    private static bool HasContent(string path)
        => File.Exists(path) && new FileInfo(path).Length > 2;

    private void ProtectStores()
    {
        PrivateFile.EnsureDirectory(Path.GetDirectoryName(Path.GetFullPath(voiceprintPath))!);
        PrivateFile.EnsureDirectory(Path.GetDirectoryName(Path.GetFullPath(unknownPath))!);
        PrivateFile.EnsureFile(voiceprintPath);
        PrivateFile.EnsureFile(unknownPath);
    }

    internal static string EffectiveModelId(VoiceprintSettings settings)
    {
        using FileStream stream = File.OpenRead(settings.ModelPath);
        string sha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return $"{settings.ModelId.Trim()}|{settings.Backend}|{sha256}";
    }

    private static string TranscriptId(string audioPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(audioPath)));
        return $"ui-{Convert.ToHexString(hash)[..16]}";
    }

    private static ISpeakerEmbedder CreateEmbedder(VoiceprintSettings settings)
        => settings.Backend == VoiceprintBackend.ReDimNet
            ? new ReDimNet2SpeakerEmbedder(
                settings.ModelPath,
                EffectiveModelId(settings),
                numThreads: 1,
                modelSha256: settings.ModelSha256)
            : new SherpaOnnxSpeakerEmbedder(
                settings.ModelPath,
                EffectiveModelId(settings),
                numThreads: 1,
                modelSha256: settings.ModelSha256);

    /// <summary>
    /// Speaker turns used for voiceprints. A model that attributes speakers itself
    /// may put the id on each text segment and emit no separate turn rows; in that
    /// case consecutive segments with the same id are grouped into turns.
    /// </summary>
    /// <param name="result">The finished transcript.</param>
    /// <returns>The turn rows to embed, empty when the run made no attribution.</returns>
    internal static IReadOnlyList<SpeakerSegmentResult> SpeakerTurns(TranscriptionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        List<SpeakerSegmentResult> turns = result.SpeakerSegments
            .Where(turn => turn.SpeakerId != 0)
            .ToList();
        return turns.Count > 0 ? turns : SpeakerTurnsFromSegments(result.Segments);
    }

    /// <summary>
    /// Groups consecutive segment-level speaker ids into turn rows. Used only when
    /// the model did not report turns of its own.
    /// </summary>
    /// <remarks>
    /// The probability is <see cref="float.NaN"/>: the segment carries an id but no
    /// confidence, and inventing one would overstate what the native layer said.
    /// </remarks>
    internal static IReadOnlyList<SpeakerSegmentResult> SpeakerTurnsFromSegments(
        IReadOnlyList<MergedSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var turns = new List<SpeakerSegmentResult>();
        foreach (MergedSegment segment in segments)
        {
            if (segment.SpeakerId == 0 || segment.End <= segment.Start)
            {
                continue;
            }

            bool continues = turns.Count > 0
                && turns[^1].SpeakerId == segment.SpeakerId
                && segment.Start <= turns[^1].End + TimeSpan.FromMilliseconds(500);
            if (continues)
            {
                if (segment.End > turns[^1].End)
                {
                    turns[^1] = turns[^1] with { End = segment.End };
                }

                continue;
            }

            turns.Add(new SpeakerSegmentResult(
                segment.Start, segment.End, segment.SpeakerId, float.NaN));
        }

        return turns;
    }

    private static Voiceprint CreateVoiceprint(string displayName, VoiceprintSettings settings, float[] embedding, int sampleCount)
        => new(
            NewPersonId(displayName),
            displayName.Trim(),
            EffectiveModelId(settings),
            embedding.Length,
            [embedding],
            DateTimeOffset.UtcNow,
            sampleCount,
            VoiceprintMatcher.SupportedSchemaVersion,
            settings.ModelSha256);

    private static VoiceprintProfile Profile(Voiceprint voice) => new(
        voice.PersonId,
        voice.DisplayName,
        voice.SourceSampleCount,
        voice.CreatedAt);

    private static float[] ReadEnrollmentPcm(string audioPath)
    {
        using PcmSource source = AudioLoader.Open(audioPath);
        int length = (int)Math.Min(source.LengthSamples, 30 * 16_000);
        if (length < 16_000)
        {
            throw new InvalidOperationException("A voice sample must contain at least one second of audio.");
        }

        return source.ReadWindow(0, length);
    }

    private static void ValidateEnrollment(string displayName, string audioPath, VoiceprintSettings settings)
    {
        ValidateDisplayName(displayName);
        ValidateSettings(settings);
        if (!File.Exists(audioPath))
        {
            throw new FileNotFoundException("The voice sample was not found.", audioPath);
        }
    }

    private static void ValidateDisplayName(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new ArgumentException("Enter a name for this voice.", nameof(displayName));
        }
    }

    internal async Task EnsureNameAvailableAsync(string displayName, CancellationToken cancellationToken = default)
    {
        ValidateDisplayName(displayName);
        IReadOnlyList<Voiceprint> voices = await new JsonVoiceprintStore(voiceprintPath)
            .LoadAsync(cancellationToken).ConfigureAwait(false);
        if (voices.Any(voice => string.Equals(voice.DisplayName, displayName.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("A voice with that name is already saved.");
        }
    }

    private static void ValidateSettings(VoiceprintSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Enum.IsDefined(settings.Backend))
        {
            throw new ArgumentException("Choose a supported voice model backend.", nameof(settings));
        }

        if (string.IsNullOrWhiteSpace(settings.ModelPath) || !File.Exists(settings.ModelPath))
        {
            throw new FileNotFoundException("Choose an existing local voice model file.", settings.ModelPath);
        }

        if (string.IsNullOrWhiteSpace(settings.ModelId))
        {
            throw new ArgumentException("The voice model needs a stable model id.", nameof(settings));
        }
    }

    private static string NewPersonId(string displayName)
    {
        var slug = new StringBuilder();
        foreach (char character in displayName.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                slug.Append(character);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        string prefix = slug.Length > 0 ? slug.ToString().Trim('-') : "voice";
        if (prefix.Length > 40)
        {
            prefix = prefix[..40].Trim('-');
        }

        return $"{prefix}-{Guid.NewGuid():N}";
    }

    private static string DefaultVoiceprintPath()
        => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(UiSettings.FilePath))!, "voiceprints.json");

    private static string DefaultUnknownPath()
        => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(UiSettings.FilePath))!, "unknown-speakers.json");
}
