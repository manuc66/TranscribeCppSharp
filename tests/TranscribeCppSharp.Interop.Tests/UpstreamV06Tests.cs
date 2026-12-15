using System.Runtime.InteropServices;
using TranscribeCppSharp.Interop;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// The surface added by upstream transcribe.cpp 0.6: metadata-only model
/// loads, transcript style, streaming diarization and the Nemotron-3-Diarization
/// extension. Behaviour that needs a model of a matching role uses the real
/// test assets and skips when they are absent.
/// </summary>
public class UpstreamV06Tests
{
    private static string SortformerPath =>
        Path.Combine(TestConfig.RepoRoot, "test-models", "diar_streaming_sortformer_4spk-v2.1-Q8_0.gguf");

    private static string CohereNanoPath =>
        Path.Combine(TestConfig.RepoRoot, "test-models", "cohere-transcribe-2.0-nano-Q4_K_M.gguf");

    private static string NemotronDiarPath =>
        Path.Combine(TestConfig.RepoRoot, "test-models", "Nemotron-3-Diarization-Q8_0.gguf");

    private static string UnifiedAsrPath =>
        Path.Combine(TestConfig.RepoRoot, "test-models", "nemotron-labs-unified-asr-0.6b-Q4_K_M.gguf");

    private static bool IsIntegrationEnv => TestConfig.IsIntegrationTestEnvironment();

    private static bool HasSortformer => File.Exists(SortformerPath) && File.Exists(TestConfig.AudioPath);

    private static bool HasCohereNano => File.Exists(CohereNanoPath) && File.Exists(TestConfig.AudioPath);

    private static bool HasNemotronDiar => File.Exists(NemotronDiarPath) && File.Exists(TestConfig.AudioPath);

    private static bool HasUnifiedAsr => File.Exists(UnifiedAsrPath);

    private static float[] Pcm() => PcmExtensions.ReadWavToPcm(TestConfig.AudioPath);

    [Fact]
    public void NewEnumsMirrorTheNativeValues()
    {
        Assert.Equal(0, (int)TranscriptStyle.TranscriptStyleDefault);
        Assert.Equal(1, (int)TranscriptStyle.TranscriptStyleVerbatim);
        Assert.Equal(2, (int)TranscriptStyle.TranscriptStyleClean);
        Assert.Equal(11, (int)Feature.FeatureTranscriptStyle);
        Assert.Equal(0, (int)Nemotron3DiarPreset.NEMOTRON3DiarPresetDefault);
        Assert.Equal(4, (int)Nemotron3DiarPreset.NEMOTRON3DiarPresetUltraLowLatency);
    }

    [Fact]
    public void ModelLoadParamsBuilder_WithMetadataOnly_SetsTheField()
    {
        using var builder = new ModelLoadParamsBuilder();
        builder.WithMetadataOnly();

        var p = Marshal.PtrToStructure<ModelLoadParams>(builder.Build());
        Assert.True(p.metadataOnly);

        builder.WithMetadataOnly(false);
        p = Marshal.PtrToStructure<ModelLoadParams>(builder.Build());
        Assert.False(p.metadataOnly);
    }

    [Fact]
    public void RunParamsBuilder_WithTranscriptStyle_SetsTheField()
    {
        using var builder = new RunParamsBuilder();
        builder.WithTranscriptStyle(TranscriptStyle.TranscriptStyleClean);

        var p = Marshal.PtrToStructure<RunParams>(builder.Build());
        Assert.Equal(TranscriptStyle.TranscriptStyleClean, p.transcriptStyle);
    }

    [Fact]
    public void Nemotron3DiarDiarizeExtBuilder_WithPreset_ShouldSet()
    {
        using var builder = new Nemotron3DiarDiarizeExtBuilder();
        builder.WithPreset(Nemotron3DiarPreset.NEMOTRON3DiarPresetLowLatency);

        var p = Marshal.PtrToStructure<Nemotron3DiarDiarizeExt>(builder.Build());
        Assert.Equal(Nemotron3DiarPreset.NEMOTRON3DiarPresetLowLatency, p.preset);
    }

    [Fact]
    public void DiarizeParamsBuilder_WithNemotron3DiarExt_ShouldSetFamily()
    {
        using var ext = new Nemotron3DiarDiarizeExtBuilder();
        ext.WithPreset(Nemotron3DiarPreset.NEMOTRON3DiarPresetVeryLowLatency);

        using var builder = new DiarizeParamsBuilder();
        builder.WithNemotron3DiarExt(ext);

        var p = Marshal.PtrToStructure<DiarizeParams>(builder.Build());
        Assert.NotEqual(IntPtr.Zero, p.family);
        var extStruct = Marshal.PtrToStructure<Nemotron3DiarDiarizeExt>(p.family);
        Assert.Equal(Nemotron3DiarPreset.NEMOTRON3DiarPresetVeryLowLatency, extStruct.preset);
    }

    [Fact]
    public void Nemotron3DiarDiarizeExtBuilder_AfterDispose_Throws()
    {
        var builder = new Nemotron3DiarDiarizeExtBuilder();
        builder.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () => builder.WithPreset(Nemotron3DiarPreset.NEMOTRON3DiarPresetDefault));
    }

    [SkippableFact]
    public void MetadataOnlyLoad_AnswersIntrospection_AndRefusesSessions()
    {
        Skip.IfNot(IsIntegrationEnv, "Integration test assets not present.");

        using var full = Model.Load(TestConfig.ModelPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var metadata = Model.Load(
            TestConfig.ModelPath,
            p => p.WithBackend(BackendRequest.BackendCpu).WithMetadataOnly());

        Assert.False(full.IsMetadataOnly);
        Assert.True(metadata.IsMetadataOnly);
        Assert.Equal(full.Roles, metadata.Roles);
        var fullCaps = full.GetCapabilities();
        var metadataCaps = metadata.GetCapabilities();
        Assert.Equal(fullCaps.Languages, metadataCaps.Languages);
        Assert.Equal(fullCaps.MaxAudioMs, metadataCaps.MaxAudioMs);
        foreach (Feature feature in Enum.GetValues<Feature>())
        {
            Assert.Equal(full.Supports(feature), metadata.Supports(feature));
        }

        var ex = Assert.Throws<TranscribeException>(() => metadata.CreateSession());
        Assert.Equal(Status.ErrInvalidArg, ex.StatusCode);
    }

    [SkippableFact]
    public void MetadataOnlyLoad_ReportsDiarizeInfo_WithoutWeights()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(
            SortformerPath,
            p => p.WithBackend(BackendRequest.BackendCpu).WithMetadataOnly());

        Assert.True(model.Roles.HasFlag(TranscribeRole.Diarize));
        var info = model.GetDiarizeInfo();
        Assert.Equal(16000, info.SampleRate);
        Assert.Equal(4, info.MaxSpeakers);
        Assert.True(info.SupportsStreaming);

        var ex = Assert.Throws<TranscribeException>(() => model.CreateDiarizeSession());
        Assert.Equal(Status.ErrInvalidArg, ex.StatusCode);
    }

    [SkippableFact]
    public void MetadataOnlyLoad_FromTruncatedGgufHeader_StillAnswersIntrospection()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var temp = new TempWorkspace();
        string truncated = temp.Combine("sortformer-header-only.gguf");
        using (FileStream source = File.OpenRead(SortformerPath))
        {
            var head = new byte[Math.Min(source.Length, 1024 * 1024)];
            int read = source.Read(head, 0, head.Length);
            File.WriteAllBytes(truncated, head.AsSpan(0, read).ToArray());
        }

        using var model = Model.Load(
            truncated,
            p => p.WithBackend(BackendRequest.BackendCpu).WithMetadataOnly());

        Assert.True(model.Roles.HasFlag(TranscribeRole.Diarize));
        var info = model.GetDiarizeInfo();
        Assert.Equal(4, info.MaxSpeakers);
        Assert.True(info.SupportsStreaming);
    }

    [Fact]
    public void MetadataOnlyLoad_InvalidFile_Throws()
    {
        using var temp = new TempWorkspace();
        string bad = temp.Combine("not-a-model.gguf");
        File.WriteAllText(bad, "not a gguf model");

        var ex = Assert.Throws<TranscribeException>(
            () => Model.Load(bad, p => p.WithBackend(BackendRequest.BackendCpu).WithMetadataOnly()));
        Assert.NotEqual(Status.Ok, ex.StatusCode);
    }

    [SkippableFact]
    public void Sortformer_ReportsStreamingSupport()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(SortformerPath, p => p.WithBackend(BackendRequest.BackendCpu));
        Assert.True(model.GetDiarizeInfo().SupportsStreaming);
        Assert.True(model.AcceptsExtKind(ExtSlot.ExtSlotDiarizeRun, ExtensionKind.SortformerDiarize));
        Assert.False(model.AcceptsExtKind(ExtSlot.ExtSlotDiarizeRun, ExtensionKind.Nemotron3DiarDiarize));
    }

    [SkippableFact]
    public void DiarizeStream_FlushEqualsRun()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(SortformerPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var diarize = model.CreateDiarizeSession();
        float[] pcm = Pcm();

        IReadOnlyList<SpeakerSegmentResult> expected = diarize.Run(pcm);

        diarize.BeginStream();
        DiarizeSession.DiarizeResult half = diarize.Feed(pcm.AsSpan(0, pcm.Length / 2));
        Assert.True(half.ProcessedMs >= 0);
        Assert.Equal(half.SegmentCount, half.Segments.Count);
        diarize.Feed(pcm.AsSpan(pcm.Length / 2));

        DiarizeSession.DiarizeResult end = diarize.Flush();
        Assert.Equal(pcm.Length / 16, end.ProcessedMs);
        Assert.Equal(end.SegmentCount, end.Segments.Count);

        Assert.Equal(expected.Count, end.Segments.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Start, end.Segments[i].Start);
            Assert.Equal(expected[i].End, end.Segments[i].End);
            Assert.Equal(expected[i].SpeakerId, end.Segments[i].SpeakerId);
        }
    }

    [SkippableFact]
    public void DiarizeStream_LowLatencyPreset_EmitsUpdates()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(SortformerPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var diarize = model.CreateDiarizeSession();
        using var preset = new SortformerDiarizeExtBuilder()
            .WithPreset(SortformerPreset.SortformerPresetLowLatency);
        float[] pcm = Pcm();

        diarize.BeginStream(p => p.WithSortformerExt(preset));
        DiarizeSession.DiarizeResult update = diarize.Feed(pcm.AsSpan(0, pcm.Length / 2));
        Assert.True(update.ProcessedMs > 0);
        Assert.Equal(update.SegmentCount, update.Segments.Count);
        diarize.Feed(pcm.AsSpan(pcm.Length / 2));

        DiarizeSession.DiarizeResult end = diarize.Flush();
        Assert.Equal(pcm.Length / 16, end.ProcessedMs);
        Assert.NotEmpty(end.Segments);
        Assert.Equal(end.SegmentCount, end.Segments.Count);
    }

    [SkippableFact]
    public void CohereV2_ReportsTranscriptStyle_AndHonorsVerbatimAndClean()
    {
        Skip.IfNot(HasCohereNano, "Cohere Transcribe 2 Nano model or audio not present.");

        using var model = Model.Load(CohereNanoPath, p => p.WithBackend(BackendRequest.BackendCpu));
        Assert.True(model.Roles.HasFlag(TranscribeRole.Asr));
        Assert.True(model.Supports(Feature.FeatureTranscriptStyle));

        using var session = model.CreateSession();
        float[] pcm = Pcm();

        Transcript verbatim = session.Run(
            pcm, r => r.WithTranscriptStyle(TranscriptStyle.TranscriptStyleVerbatim));
        Transcript clean = session.Run(
            pcm, r => r.WithTranscriptStyle(TranscriptStyle.TranscriptStyleClean));
        Transcript byDefault = session.Run(pcm);

        Assert.Contains("country", verbatim.FullText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("country", clean.FullText, StringComparison.OrdinalIgnoreCase);
        // Upstream documents that DEFAULT resolves to VERBATIM for cohere_v2.
        Assert.Equal(verbatim.FullText, byDefault.FullText);
    }

    [SkippableFact]
    public void CohereV2_CleanRemovesDisfluencies_ThatVerbatimKeeps()
    {
        string disfluent = Path.Combine(
            TestConfig.RepoRoot, "tests", "TranscribeCppSharp.Interop.Tests", "Assets", "disfluent.wav");
        Skip.IfNot(HasCohereNano && File.Exists(disfluent), "Cohere model or disfluent audio not present.");

        using var model = Model.Load(CohereNanoPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var session = model.CreateSession();
        float[] pcm = PcmExtensions.ReadWavToPcm(disfluent);

        Transcript verbatim = session.Run(
            pcm, r => r.WithTranscriptStyle(TranscriptStyle.TranscriptStyleVerbatim));
        Transcript clean = session.Run(
            pcm, r => r.WithTranscriptStyle(TranscriptStyle.TranscriptStyleClean));

        Assert.False(string.IsNullOrWhiteSpace(verbatim.FullText));
        Assert.False(string.IsNullOrWhiteSpace(clean.FullText));
        Assert.NotEqual(verbatim.FullText, clean.FullText);
        Assert.True(
            clean.FullText.Length < verbatim.FullText.Length,
            $"verbatim: {verbatim.FullText}\nclean: {clean.FullText}");
    }

    [SkippableFact]
    public void CohereV2_BatchAndWordTimestamps_Work()
    {
        Skip.IfNot(HasCohereNano, "Cohere Transcribe 2 Nano model or audio not present.");

        using var model = Model.Load(CohereNanoPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var session = model.CreateSession();
        float[] pcm = Pcm();

        Transcript words = session.Run(pcm, r => r.WithTimestamps(TimestampKind.TimestampsWord));
        Assert.Contains("country", words.FullText, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(words.Words);
        Assert.All(words.Words, w => Assert.True(w.End >= w.Start));

        IReadOnlyList<BatchResult> batch = Batch.Run(session, [pcm, pcm]);
        Assert.Equal(2, batch.Count);
        Assert.All(batch, result =>
        {
            Assert.Contains("country", result.FullText, StringComparison.OrdinalIgnoreCase);
        });
    }

    [SkippableFact]
    public void Whisper_LanguageGate_AcceptsAdvertisedAndRejectsUnknown()
    {
        Skip.IfNot(IsIntegrationEnv, "Integration test assets not present.");

        using var model = Model.Load(TestConfig.ModelPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var session = model.CreateSession();
        float[] pcm = Pcm();

        Transcript byDefault = session.Run(pcm);
        Transcript withEnglish = session.Run(pcm, r => r.WithLanguage("en"));
        Assert.Equal(byDefault.FullText, withEnglish.FullText);

        var ex = Assert.Throws<TranscribeException>(
            () => session.Run(pcm, r => r.WithLanguage("zz")));
        Assert.Equal(Status.ErrUnsupportedLanguage, ex.StatusCode);
    }

    [SkippableFact]
    public void Cli_WithTranscriptStyle_RunsOnCohereModel()
    {
        Skip.IfNot(HasCohereNano, "Cohere Transcribe 2 Nano model or audio not present.");

        using var temp = new TempWorkspace();
        string outFile = temp.Combine("clean.txt");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int exitCode = Cli.TranscribeCommand.Run(
            [
                TestConfig.AudioPath, CohereNanoPath, "--backend", "cpu", "--no-diarize",
                "--lang", "en", "--transcript-style", "clean", "--out", outFile,
            ],
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.Contains("country", File.ReadAllText(outFile), StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public void Whisper_WithoutTranscriptStyle_KeepsDefaultBehavior()
    {
        Skip.IfNot(IsIntegrationEnv, "Integration test assets not present.");

        using var model = Model.Load(TestConfig.ModelPath, p => p.WithBackend(BackendRequest.BackendCpu));
        Assert.False(model.Supports(Feature.FeatureTranscriptStyle));

        using var session = model.CreateSession();
        float[] pcm = Pcm();
        Transcript byDefault = session.Run(pcm);
        Transcript clean = session.Run(
            pcm, r => r.WithTranscriptStyle(TranscriptStyle.TranscriptStyleClean));

        Assert.Equal(byDefault.FullText, clean.FullText);
    }

    [SkippableFact]
    public void UnifiedParakeet_BufferedStream_AcceptsOffMenuTuple_AndRejectsInvalidContexts()
    {
        Skip.IfNot(HasUnifiedAsr, "nemotron-labs-unified-asr-0.6b model not present.");

        using var model = Model.Load(UnifiedAsrPath, p => p.WithBackend(BackendRequest.BackendCpu));
        Assert.True(model.Roles.HasFlag(TranscribeRole.Asr));
        Assert.True(model.GetCapabilities().SupportsStreaming);
        using var session = model.CreateSession();

        // 70/2/5 encoder frames (5600/160/400 ms) is off the training menu and
        // accepted since v0.6; before v0.6 it was rejected.
        using (var offMenu = new ParakeetBufferedStreamExtBuilder()
            .WithLeftMs(5600).WithChunkMs(160).WithRightMs(400))
        using (var stream = session.CreateStream())
        {
            stream.Begin(streamConfig: p => p.WithParakeetBufferedStreamExt(offMenu));
            stream.Reset();
        }

        // chunk_ms = 0 (no encoder frame) is rejected.
        using (var noChunk = new ParakeetBufferedStreamExtBuilder().WithChunkMs(0))
        using (var stream = session.CreateStream())
        {
            var ex = Assert.Throws<TranscribeException>(
                () => stream.Begin(streamConfig: p => p.WithParakeetBufferedStreamExt(noChunk)));
            Assert.Equal(Status.ErrInvalidArg, ex.StatusCode);
        }

        // A left + chunk + right window over the 120 s full-attention limit is rejected.
        using (var tooLong = new ParakeetBufferedStreamExtBuilder()
            .WithLeftMs(120_000).WithChunkMs(160).WithRightMs(400))
        using (var stream = session.CreateStream())
        {
            var ex = Assert.Throws<TranscribeException>(
                () => stream.Begin(streamConfig: p => p.WithParakeetBufferedStreamExt(tooLong)));
            Assert.Equal(Status.ErrInvalidArg, ex.StatusCode);
        }

        // Values below the -1 sentinel are caller bugs.
        using (var belowSentinel = new ParakeetBufferedStreamExtBuilder().WithLeftMs(-2))
        using (var stream = session.CreateStream())
        {
            var ex = Assert.Throws<TranscribeException>(
                () => stream.Begin(streamConfig: p => p.WithParakeetBufferedStreamExt(belowSentinel)));
            Assert.Equal(Status.ErrInvalidArg, ex.StatusCode);
        }
    }

    [SkippableFact]
    public void Nemotron3Diarization_ReportsItsInfo_AndRunsAPreset()
    {
        Skip.IfNot(HasNemotronDiar, "Nemotron-3-Diarization model or audio not present.");

        using var model = Model.Load(NemotronDiarPath, p => p.WithBackend(BackendRequest.BackendCpu));
        Assert.True(model.Roles.HasFlag(TranscribeRole.Diarize));

        var info = model.GetDiarizeInfo();
        Assert.Equal(16000, info.SampleRate);
        Assert.Equal(8, info.MaxSpeakers);
        Assert.True(info.SupportsStreaming);

        using var diarize = model.CreateDiarizeSession();
        using var preset = new Nemotron3DiarDiarizeExtBuilder()
            .WithPreset(Nemotron3DiarPreset.NEMOTRON3DiarPresetLowLatency);
        IReadOnlyList<SpeakerSegmentResult> segments = diarize.Run(Pcm(), p => p.WithNemotron3DiarExt(preset));

        Assert.NotEmpty(segments);
        Assert.All(segments, s => Assert.InRange(s.SpeakerId, 1, 8));
        Assert.All(segments, s => Assert.True(s.End > s.Start));
    }

    [SkippableFact]
    public void Nemotron3Diarization_Stream_FlushEqualsRun()
    {
        Skip.IfNot(HasNemotronDiar, "Nemotron-3-Diarization model or audio not present.");

        using var model = Model.Load(NemotronDiarPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var diarize = model.CreateDiarizeSession();
        float[] pcm = Pcm();

        using (var preset = new Nemotron3DiarDiarizeExtBuilder()
            .WithPreset(Nemotron3DiarPreset.NEMOTRON3DiarPresetLowLatency))
        {
            IReadOnlyList<SpeakerSegmentResult> expected =
                diarize.Run(pcm, p => p.WithNemotron3DiarExt(preset));
            Assert.NotEmpty(expected);

            using var streamPreset = new Nemotron3DiarDiarizeExtBuilder()
                .WithPreset(Nemotron3DiarPreset.NEMOTRON3DiarPresetLowLatency);
            diarize.BeginStream(p => p.WithNemotron3DiarExt(streamPreset));
            DiarizeSession.DiarizeResult update = diarize.Feed(pcm.AsSpan(0, pcm.Length / 2));
            Assert.True(update.ProcessedMs > 0);
            Assert.Equal(update.SegmentCount, update.Segments.Count);
            diarize.Feed(pcm.AsSpan(pcm.Length / 2));

            DiarizeSession.DiarizeResult end = diarize.Flush();
            Assert.Equal(pcm.Length / 16, end.ProcessedMs);
            Assert.Equal(expected.Count, end.Segments.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].Start, end.Segments[i].Start);
                Assert.Equal(expected[i].End, end.Segments[i].End);
                Assert.Equal(expected[i].SpeakerId, end.Segments[i].SpeakerId);
            }
        }
    }

    [SkippableFact]
    public void Nemotron3Diarization_AllPresets_AreAccepted_AndInvalidIsRejected()
    {
        Skip.IfNot(HasNemotronDiar, "Nemotron-3-Diarization model or audio not present.");

        using var model = Model.Load(NemotronDiarPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var diarize = model.CreateDiarizeSession();
        float[] pcm = Pcm();

        foreach (Nemotron3DiarPreset preset in Enum.GetValues<Nemotron3DiarPreset>())
        {
            using var ext = new Nemotron3DiarDiarizeExtBuilder().WithPreset(preset);
            IReadOnlyList<SpeakerSegmentResult> segments =
                diarize.Run(pcm, p => p.WithNemotron3DiarExt(ext));
            Assert.NotEmpty(segments);
            Assert.All(segments, s => Assert.InRange(s.SpeakerId, 1, 8));
        }

        IReadOnlyList<SpeakerSegmentResult> previous = diarize.ReadSegments();
        using var bad = new Nemotron3DiarDiarizeExtBuilder()
            .WithPreset((Nemotron3DiarPreset)99);
        var ex = Assert.Throws<TranscribeException>(
            () => diarize.Run(pcm, p => p.WithNemotron3DiarExt(bad)));
        Assert.Equal(Status.ErrInvalidArg, ex.StatusCode);
        Assert.Equal(previous.Count, diarize.SegmentCount);
    }

    [SkippableFact]
    public void Nemotron3Diarization_MetadataOnly_ReportsInfoWithoutWeights()
    {
        Skip.IfNot(HasNemotronDiar, "Nemotron-3-Diarization model or audio not present.");

        using var model = Model.Load(
            NemotronDiarPath,
            p => p.WithBackend(BackendRequest.BackendCpu).WithMetadataOnly());

        Assert.True(model.Roles.HasFlag(TranscribeRole.Diarize));
        var info = model.GetDiarizeInfo();
        Assert.Equal(8, info.MaxSpeakers);
        Assert.True(info.SupportsStreaming);

        var ex = Assert.Throws<TranscribeException>(() => model.CreateDiarizeSession());
        Assert.Equal(Status.ErrInvalidArg, ex.StatusCode);
    }

    [SkippableFact]
    public void DiarizeStream_PreCancelledToken_ThrowsBeforeCall()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(SortformerPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var diarize = model.CreateDiarizeSession();
        float[] pcm = Pcm();
        diarize.BeginStream();

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => diarize.Feed(pcm.AsSpan(0, 160), cts.Token));
        Assert.Throws<OperationCanceledException>(() => diarize.Flush(cts.Token));
    }

    [SkippableFact]
    public void DiarizeStream_WithAnUncancelledToken_InstallsAndClearsTheAbortSource()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(SortformerPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var diarize = model.CreateDiarizeSession();
        float[] pcm = Pcm();
        using var cts = new CancellationTokenSource();

        diarize.BeginStream();
        DiarizeSession.DiarizeResult update =
            diarize.Feed(pcm.AsSpan(0, pcm.Length / 2), cts.Token);
        Assert.True(update.ProcessedMs >= 0);
        DiarizeSession.DiarizeResult end = diarize.Flush(cts.Token);
        Assert.True(end.ProcessedMs > 0);
    }

    [SkippableFact]
    public void DiarizeStream_AbortedMidFeed_ThrowsOperationCanceledException()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(SortformerPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var diarize = model.CreateDiarizeSession();
        using var preset = new SortformerDiarizeExtBuilder()
            .WithPreset(SortformerPreset.SortformerPresetLowLatency);
        diarize.BeginStream(p => p.WithSortformerExt(preset));

        float[] pcm = Pcm();
        float[] longPcm = SyntheticAudio.Repeat(pcm, times: 6);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(20);
        Assert.False(cts.IsCancellationRequested);

        // The native stream polls the abort callback per feed chunk; cancel the
        // token while it processes the long buffer.
        Assert.Throws<OperationCanceledException>(() => diarize.Feed(longPcm, cts.Token));
    }

    [SkippableFact]
    public void DiarizeStream_FeedWithoutBegin_ThrowsInvalidArg()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(SortformerPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var diarize = model.CreateDiarizeSession();

        var ex = Assert.Throws<TranscribeException>(() => diarize.Feed(Pcm().AsSpan(0, 160)));
        Assert.Equal(Status.ErrInvalidArg, ex.StatusCode);
    }

    [SkippableFact]
    public void DiarizeStream_ResetEndsTheStream_AndKeepsTheResult()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(SortformerPath, p => p.WithBackend(BackendRequest.BackendCpu));
        using var diarize = model.CreateDiarizeSession();
        float[] pcm = Pcm();

        using var preset = new SortformerDiarizeExtBuilder()
            .WithPreset(SortformerPreset.SortformerPresetLowLatency);
        diarize.BeginStream(p => p.WithSortformerExt(preset));
        DiarizeSession.DiarizeResult update = diarize.Feed(pcm.AsSpan(0, pcm.Length / 2));
        Assert.True(update.ProcessedMs > 0);
        diarize.Reset();

        DiarizeSession.DiarizeResult kept = diarize.ReadResult();
        Assert.Equal(update.ProcessedMs, kept.ProcessedMs);
        Assert.Equal(update.SegmentCount, kept.SegmentCount);

        var ex = Assert.Throws<TranscribeException>(() => diarize.Feed(pcm.AsSpan(0, 160)));
        Assert.Equal(Status.ErrInvalidArg, ex.StatusCode);
    }
}
