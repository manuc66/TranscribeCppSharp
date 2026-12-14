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

    private static bool IsIntegrationEnv => TestConfig.IsIntegrationTestEnvironment();

    private static bool HasSortformer => File.Exists(SortformerPath) && File.Exists(TestConfig.AudioPath);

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
    public void Sortformer_ReportsStreamingSupport()
    {
        Skip.IfNot(HasSortformer, "Sortformer model or audio not present.");

        using var model = Model.Load(SortformerPath, p => p.WithBackend(BackendRequest.BackendCpu));
        Assert.True(model.GetDiarizeInfo().SupportsStreaming);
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
