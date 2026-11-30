namespace TranscribeCppSharp.UI.Models;

/// <summary>Local speaker-embedding backend offered by the Voices tab.</summary>
public enum VoiceprintBackend
{
    ResNet34,
    ReDimNet,
}

/// <summary>Model and provenance used for local voice enrollment and recognition.</summary>
public sealed record VoiceprintSettings(
    VoiceprintBackend Backend,
    string ModelPath,
    string ModelId,
    string? ModelSha256)
{
    public static VoiceprintSettings Default { get; } = new(
        VoiceprintBackend.ResNet34,
        string.Empty,
        "tidyvoicex_samresnet34@hr16-ONNX-sherpa-1.13.8",
        null);

    public static string DefaultModelId(VoiceprintBackend backend) => backend == VoiceprintBackend.ReDimNet
        ? "redimnet2-b6-vb2-vox2-lm"
        : "tidyvoicex_samresnet34@hr16-ONNX-sherpa-1.13.8";
}
