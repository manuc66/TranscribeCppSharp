using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TranscribeCppSharp;
using TranscribeCppSharp.Audio;
using TranscribeCppSharp.Dictation;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.Models;
using TranscribeCppSharp.SharedSource;
using TranscribeCppSharp.UI.Models;
using System.Runtime.CompilerServices;

namespace TranscribeCppSharp.UI.Services;

public partial class TranscriptionService
{
    public async IAsyncEnumerable<Models.StreamUpdate> StreamTranscribeAsync(
        string modelPath,
        StreamOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var model = LoadModel(modelPath, options.BackendRequest, options.Device);

        // Block boundaries come from the Silero VAD probabilities when the VAD
        // model can be resolved (it is downloaded once, ~1.2 MB, and cached);
        // otherwise they fall back to the input-level detector, which is less
        // reliable in background noise.
        (Model? VadModel, VadSession? Session, VadPauseTracker? Tracker)? vad = TryCreateVadPauses(options);
        var pauses = new PauseDetector(options.BlockPauseSeconds);

        try
        {
            using var session = model.CreateSession();
            using var stream = session.CreateStream();
            using var microphone = new MicrophoneCapture();

            // One utterance may be closed and a new one begun every
            // options.UtteranceSeconds of audio; zero leaves a single utterance
            // for the whole session. See UtteranceRotation for why.
            var rotation = new UtteranceRotation(options.UtteranceSeconds);

            await System.Threading.Tasks.Task.Run(() => stream.Begin(null, streamConfig => Configure(streamConfig, options)), cancellationToken);

            microphone.Start();

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var samples = microphone.ReadAvailable();
                    if (samples.Length > 0)
                    {
                        await System.Threading.Tasks.Task.Run(() => stream.Feed(samples), cancellationToken);
                    }

                    double level = InputLevel(samples);
                    bool pauseBoundary = false;
                    if (vad is { } vadDetector)
                    {
                        if (samples.Length > 0)
                        {
                            IReadOnlyList<float> probabilities = await System.Threading.Tasks.Task.Run(
                                () =>
                                {
                                    vadDetector.Session!.Feed(samples);
                                    return vadDetector.Session.ReadResult().Probabilities;
                                },
                                cancellationToken);
                            foreach (float probability in probabilities)
                            {
                                pauseBoundary |= vadDetector.Tracker!.Add(probability);
                            }
                        }
                    }
                    else
                    {
                        pauseBoundary = pauses.Add(level, samples.Length);
                    }

                    var text = stream.GetCurrentText();
                    yield return Compose(rotation, text, isFinal: false, level, pauseBoundary);

                    if (samples.Length > 0 && rotation.AddFed(samples.Length))
                    {
                        await RotateUtterance(stream, rotation, options, cancellationToken);
                    }

                    await System.Threading.Tasks.Task.Delay(50, cancellationToken);
                }

                var finalText = stream.GetCurrentText();
                yield return Compose(rotation, finalText, isFinal: true);

                stream.Complete();
            }
            finally
            {
                microphone.Stop();
            }
        }
        finally
        {
            vad?.Session?.Dispose();
            vad?.VadModel?.Dispose();
            model.Dispose();
        }
    }

    private const string StreamingVadModel = "silero-vad-v6.2";

    /// <summary>
    /// Loads the Silero VAD model and creates the pause tracker. Any failure
    /// (offline first run, missing model, model that does not serve VAD) is
    /// logged and returns null so the stream still runs with the level-based
    /// fallback instead of failing to start.
    /// </summary>
    private static (Model? VadModel, VadSession? Session, VadPauseTracker? Tracker)? TryCreateVadPauses(
        StreamOptions options)
    {
        Model? vadModel = null;
        try
        {
            vadModel = LoadModel(StreamingVadModel, options.BackendRequest, options.Device);
            if (!vadModel.Roles.HasFlag(TranscribeRole.Vad))
            {
                throw new InvalidOperationException(
                    $"{StreamingVadModel} does not serve the VAD role.");
            }

            VadSession.VadInfo info = vadModel.GetVadInfo();
            VadSession vadSession = vadModel.CreateVadSession();
            var tracker = new VadPauseTracker(options.BlockPauseSeconds, info.SampleRate, info.FrameSamples);
            (Model? VadModel, VadSession? Session, VadPauseTracker? Tracker) result =
                (vadModel, vadSession, tracker);
            vadModel = null; // owned by the result now
            return result;
        }
        catch (Exception ex)
        {
            UiLog.Failure("streaming VAD pause detector (falling back to the level detector)", ex);
            return null;
        }
        finally
        {
            vadModel?.Dispose();
        }
    }

    /// <summary>
    /// Closes the current utterance and starts a new one on the same stream.
    /// </summary>
    /// <remarks>
    /// Finalize commits the utterance's remaining tentative text, reset clears
    /// the family's per-utterance state (the part that grows with the audio) and
    /// begin starts the next utterance reusing the stream's buffers. All three
    /// run off the UI thread, like <c>Feed</c>. The committed text is read
    /// between finalize and reset, while it is still there, and is then held by
    /// <paramref name="rotation"/> to prepend to the new utterance.
    /// </remarks>
    private static async System.Threading.Tasks.Task RotateUtterance(
        StreamSession stream,
        UtteranceRotation rotation,
        StreamOptions options,
        CancellationToken cancellationToken)
    {
        await System.Threading.Tasks.Task.Run(
            () =>
            {
                stream.Complete();
                rotation.Close(stream.GetCurrentText().CommittedText);
                stream.Reset();
                stream.Begin(null, streamConfig => Configure(streamConfig, options));
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// One update, with the text of the utterances already closed prepended so
    /// the display stays a single growing transcript across a rotation.
    /// </summary>
    private static Models.StreamUpdate Compose(
        UtteranceRotation rotation,
        StreamTextResult text,
        bool isFinal,
        double audioLevel = 0,
        bool pauseBoundary = false)
    {
        string closed = rotation.ClosedCommittedText;
        return new Models.StreamUpdate
        {
            FullText = closed + text.FullText,
            CommittedText = closed + text.CommittedText,
            TentativeText = text.TentativeText,
            IsFinal = isFinal,
            AudioLevel = audioLevel,
            PauseBoundary = pauseBoundary,
        };
    }



    /// <summary>
    /// Display level of one captured chunk: the square root of its RMS, clamped
    /// to 0..1. The square root spreads the quiet range of speech over the
    /// meter; it is a presentation scale, not a calibrated measurement.
    /// </summary>
    internal static double InputLevel(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0)
        {
            return 0;
        }

        double sum = 0;
        foreach (float sample in samples)
        {
            sum += (double)sample * sample;
        }

        double rms = Math.Sqrt(sum / samples.Length);
        return Math.Clamp(Math.Sqrt(rms), 0, 1);
    }
}
