namespace TranscribeCppSharp;

/// <summary>
/// FourCC kind of a typed family extension, for
/// <see cref="Model.AcceptsExtKind(Interop.ExtSlot, ExtensionKind)"/>.
/// The raw values match the upstream <c>TRANSCRIBE_EXT_KIND_*</c> constants.
/// </summary>
public enum ExtensionKind : uint
{
    /// <summary>Whisper run parameters (<c>WRYN</c>).</summary>
    WhisperRun = 0x4E524857u,

    /// <summary>Moonshine streaming extension.</summary>
    MoonshineStreaming = 0x5453534Du,

    /// <summary>Parakeet cache-aware streaming extension.</summary>
    ParakeetStream = 0x54534B50u,

    /// <summary>Parakeet chunked-attention buffered streaming extension.</summary>
    ParakeetBufferedStream = 0x53424B50u,

    /// <summary>Voxtral realtime streaming extension.</summary>
    VoxtralRealtime = 0x54535256u,

    /// <summary>Sortformer diarization extension.</summary>
    SortformerDiarize = 0x52444653u,

    /// <summary>Nemotron-3-Diarization extension.</summary>
    Nemotron3DiarDiarize = 0x4444334Eu,
}
