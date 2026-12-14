using TranscribeCppSharp.UI.Models;

namespace TranscribeCppSharp.UI.Services;

/// <summary>
/// What a run is doing, in the order the service does it. The phases exist so the
/// tab can say which part is slow instead of showing a bar that sits at zero while
/// a model loads or a file is decoded.
/// </summary>
public enum TranscriptionPhase
{
    /// <summary>
    /// The selected model is being loaded (its weights read from disk, its device
    /// resolved). No work on the audio has started, and there is no fraction to
    /// report: the native library exposes no progress for a load.
    /// </summary>
    Preparing,

    /// <summary>
    /// The audio is being read or decoded (a WAV directly, anything else through
    /// ffmpeg). Also unmeasured: the decoder reports no fraction.
    /// </summary>
    ReadingAudio,

    /// <summary>
    /// A VAD model is finding the speech intervals the transcriber will run over.
    /// The pass is opt-in and its effect is unmeasured; it reports no fraction, so
    /// the tab shows it as indeterminate.
    /// </summary>
    DetectingSpeech,

    /// <summary>
    /// The audio is being processed by the selected model. On the offline ASR path
    /// this is split into windows and each finished window reports its fraction;
    /// the other roles run one native call and report no fraction until they
    /// return.
    /// </summary>
    Transcribing,

    /// <summary>
    /// Speaker turns are being produced: either the separate diarizer chained
    /// after the transcriber, or a model whose role is diarization. The diarizer
    /// runs the whole buffer in one native call and reports no finer progress.
    /// </summary>
    Diarizing,
}

/// <summary>One countable step of an offline run.</summary>
/// <remarks>
/// The fraction on <see cref="IProgress{T}"/> is what the bar fills with; this is
/// the same work named as a step, so the UI can say "window 3 of 12" instead of
/// only 25%. <see cref="Completed"/> may be 0: the first report announces the
/// total before the first window has finished. <see cref="WindowSeconds"/> is the
/// window the service is about to use; a value smaller than the caller asked for
/// means an earlier attempt did not fit in memory and the service lowered it.
/// </remarks>
public sealed record TranscriptionStep(
    TranscriptionPhase Phase,
    int Completed,
    int Total,
    int? WindowSeconds = null);

/// <summary>Where one file of a batch is, when there is nothing finer to report.</summary>
/// <remarks>
/// The batch runs a whole file in one native call, so unlike the single-file path
/// it has no window callback and no fraction within a file. These are the steps it
/// can state truthfully: the file started, and it finished or failed.
/// </remarks>
public enum BatchFilePhase
{
    /// <summary>The file has been opened and the native call is in flight.</summary>
    Started,

    /// <summary>The file produced a result.</summary>
    Completed,

    /// <summary>The file could not be read or the model failed on it.</summary>
    Failed,
}

/// <summary>One file of a batch, named and counted.</summary>
/// <param name="Index">1-based position in the queue the batch was given.</param>
/// <param name="Count">Size of that queue.</param>
/// <param name="AudioPath">The file this step is about.</param>
/// <param name="Phase">Started, completed or failed.</param>
public sealed record BatchFileStep(int Index, int Count, string AudioPath, BatchFilePhase Phase);

/// <summary>
/// The optional channels a transcription reports through, grouped so the
/// internal run helpers do not have to pass four separate interfaces around:
/// the fraction of the run, the live preview text, the phase, and the
/// per-step progress.
/// </summary>
/// <param name="Fraction">Fraction of the run completed, 0..1.</param>
/// <param name="LiveText">Preview text rebuilt as segments arrive.</param>
/// <param name="Phase">The step the run is in, for an indeterminate bar.</param>
/// <param name="Step">Window/step progress, for the "window 1 of N" line.</param>
internal sealed record TranscriptionProgress(
    IProgress<double>? Fraction = null,
    IProgress<string>? LiveText = null,
    IProgress<TranscriptionPhase>? Phase = null,
    IProgress<TranscriptionStep>? Step = null);

public interface ITranscriptionService
{
    // Four optional progress channels and the token: the conventional shape for
    // a long-running async API in .NET. Each is independently optional, and a
    // parameter object would force every caller and test double to wrap them.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Major Code Smell",
        "S107:Methods should not have too many parameters",
        Justification = "Conventional async API: four optional progress channels plus the cancellation token.")]
    Task<TranscriptionResult> TranscribeAsync(
        string audioPath,
        string modelPath,
        TranscriptionOptions options,
        IProgress<double>? progress = null,
        IProgress<string>? liveText = null,
        IProgress<TranscriptionPhase>? phase = null,
        IProgress<TranscriptionStep>? stepProgress = null,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<StreamUpdate> StreamTranscribeAsync(
        string modelPath,
        StreamOptions options,
        CancellationToken cancellationToken = default);

    Task<List<BatchItemResult>> BatchTranscribeAsync(
        IReadOnlyList<string> audioPaths,
        string modelPath,
        TranscriptionOptions options,
        IProgress<int>? progress = null,
        IProgress<BatchFileStep>? fileStepProgress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs at most one window of <paramref name="audioPath"/> with the selected
    /// settings and reports whether it held, without producing a transcript.
    /// </summary>
    /// <remarks>
    /// It exercises the same allocation as the first window of a real run, which is
    /// what an out-of-memory failure at <c>Run</c> is about. It does not test later
    /// windows, the diarizer, or the decoder's output length; the UI says so where
    /// the button is.
    /// </remarks>
    Task<MemoryProbeResult> ProbeMemoryAsync(
        string audioPath,
        string modelPath,
        TranscriptionOptions options,
        CancellationToken cancellationToken = default);
}
