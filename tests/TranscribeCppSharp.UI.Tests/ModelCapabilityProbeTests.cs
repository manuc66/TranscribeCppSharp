using TranscribeCppSharp.Interop;
using TranscribeCppSharp.UI.Services;
using Xunit;

namespace TranscribeCppSharp.UI.Tests;

/// <summary>
/// The production capability probe reads a real model metadata-only and still
/// answers every introspection query (roles, capabilities, features).
/// </summary>
public class ModelCapabilityProbeTests
{
    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "TranscribeCppSharp.slnx")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            return AppContext.BaseDirectory;
        }
    }

    [Fact]
    public void Probe_ReadsARealModel_WithoutLoadingItsWeights()
    {
        string modelPath = Path.Combine(RepoRoot, "test-models", "ggml-tiny.bin");
        if (!File.Exists(modelPath))
        {
            Assert.Skip("Whisper test model not present.");
            return;
        }

        ModelCapabilitySnapshot snapshot = ModelCapabilityProbe.Probe(modelPath);

        Assert.True(snapshot.Roles.HasFlag(TranscribeRole.Asr));
        Assert.Contains("en", snapshot.Languages);
        Assert.Contains(Feature.FeatureVocabulary, snapshot.Features);
    }

    [Fact]
    public void Probe_NonAsrModel_LeavesAsrCapabilitiesEmpty()
    {
        string modelPath = Path.Combine(
            RepoRoot, "test-models", "diar_streaming_sortformer_4spk-v2.1-Q8_0.gguf");
        if (!File.Exists(modelPath))
        {
            Assert.Skip("Sortformer test model not present.");
            return;
        }

        ModelCapabilitySnapshot snapshot = ModelCapabilityProbe.Probe(modelPath);

        Assert.True(snapshot.Roles.HasFlag(TranscribeRole.Diarize));
        Assert.False(snapshot.Roles.HasFlag(TranscribeRole.Asr));
        Assert.False(snapshot.SupportsTranslate);
        Assert.False(snapshot.SupportsLanguageDetect);
        Assert.False(snapshot.SupportsStreaming);
        Assert.False(snapshot.SupportsSpecDecode);
        Assert.Empty(snapshot.Languages);
        Assert.Empty(snapshot.TranslateTargetLanguages);
        Assert.Equal(TimestampKind.TimestampsNone, snapshot.MaxTimestampKind);
    }

    [Fact]
    public void Probe_EmptyPath_Throws()
    {
        Assert.Throws<ArgumentException>(() => ModelCapabilityProbe.Probe(""));
    }
}
