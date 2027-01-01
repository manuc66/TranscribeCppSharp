using TranscribeCppSharp.Interop;

namespace TranscribeCppSharp.UI.Models;

public class StreamOptions
{
    public StreamCommitPolicy CommitPolicy { get; set; } = StreamCommitPolicy.StreamCommitAuto;
    public BackendRequest? BackendRequest { get; set; }
    public BackendDevice? Device { get; set; }

    /// <summary>
    /// Seconds of audio per utterance before the stream is closed and a new one
    /// started, to bound the native working set. 0 keeps one utterance for the
    /// whole session. The reason and the cost are documented on
    /// <c>UtteranceRotation</c> (internal) and in docs/streaming-bench.md.
    /// </summary>
    public int UtteranceSeconds { get; set; } = 30;

    /// <summary>
    /// Seconds of silence after speech that start a new transcript block when
    /// speech resumes. 0 or less disables block splitting, so the whole run
    /// stays one block.
    /// </summary>
    public double BlockPauseSeconds { get; set; } = 1.0;

    // Streaming extensions
    public uint? StablePrefixAgreement { get; set; }
    public int? MoonshineMinDecodeIntervalMs { get; set; }
    public int? ParakeetAttContextRight { get; set; }
    public int? ParakeetLeftMs { get; set; }
    public int? ParakeetChunkMs { get; set; }
    public int? ParakeetRightMs { get; set; }
    public int? VoxtralNumDelayTokens { get; set; }
    public int? VoxtralMinDecodeIntervalMs { get; set; }
}

public class StreamUpdate
{
    public string FullText { get; set; } = string.Empty;
    public string CommittedText { get; set; } = string.Empty;
    public string TentativeText { get; set; } = string.Empty;
    public bool IsFinal { get; set; }

    /// <summary>
    /// Input level of the audio fed since the previous update, 0..1, or 0 when
    /// none was fed. A display aid for the microphone meter: the service takes
    /// the square root of the RMS of the captured float samples, which is a
    /// scale chosen to keep quiet speech visible, not a calibrated dB reading.
    /// </summary>
    public double AudioLevel { get; set; }

    /// <summary>
    /// True on the update where speech resumed after a pause. The committed text
    /// as of this update is where the previous block ended and the next begins.
    /// </summary>
    public bool PauseBoundary { get; set; }
}
