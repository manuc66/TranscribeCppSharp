using TranscribeCppSharp;
using TranscribeCppSharp.Dictation.Vad;
using TranscribeCppSharp.Interop;

namespace TranscribeCppSharp.Dictation;

/// <summary>
/// One live dictation run: microphone -> streaming session -> final text.
/// </summary>
/// <remarks>
/// The caller owns the <see cref="Model"/> so a background app can load the
/// weights once and run many dictations. Only one run per model at a time is
/// allowed by upstream's thread-safety rule, which the caller enforces.
/// </remarks>
public sealed class DictationEngine(Model model)
{
    /// <summary>
    /// Captures until <paramref name="cancellationToken"/> is cancelled, then
    /// finalizes the stream and returns the full text.
    /// </summary>
    public async System.Threading.Tasks.Task<string> DictateAsync(
        StreamCommitPolicy commitPolicy,
        int utteranceSeconds,
        CancellationToken cancellationToken,
        Action<string>? onUpdate = null,
        Action<float>? onLevel = null,
        IReadOnlyList<string>? vocabulary = null,
        string? language = null,
        IVoiceEndpointDetector? endpointDetector = null)
    {
        ArgumentNullException.ThrowIfNull(model);

        using var session = model.CreateSession();
        using var stream = session.CreateStream();
        using var microphone = new MicrophoneCapture();
        var rotation = new UtteranceRotation(utteranceSeconds);
        string lastNonEmpty = string.Empty;
        Action<RunParamsBuilder>? runConfig = (vocabulary is { Count: > 0 } || !string.IsNullOrWhiteSpace(language))
            ? rp =>
            {
                if (!string.IsNullOrWhiteSpace(language))
                {
                    rp.WithLanguage(language);
                }

                if (vocabulary is { Count: > 0 })
                {
                    rp.WithVocabulary(vocabulary);
                }
            }
            : null;

        stream.Begin(runConfig, sp => sp.WithCommitPolicy(commitPolicy));
        microphone.Start();

        // Closes the current utterance at a natural boundary (time cap or VAD
        // silence) and starts a fresh one on the same stream.
        void CloseUtterance()
        {
            stream.Complete();
            rotation.Close(stream.GetCurrentText().CommittedText);
            rotation.ResetFed();
            stream.Reset();
            stream.Begin(runConfig, sp => sp.WithCommitPolicy(commitPolicy));
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                float[] samples = microphone.ReadAvailable();
                VadEndpointUpdate vadUpdate = VadEndpointUpdate.None;
                if (samples.Length > 0)
                {
                    stream.Feed(samples);
                    vadUpdate = endpointDetector?.Observe(samples) ?? VadEndpointUpdate.None;
                    if (onLevel is not null)
                    {
                        double sum = 0.0;
                        foreach (float sample in samples)
                        {
                            sum += sample * sample;
                        }

                        onLevel(MathF.Sqrt((float)(sum / samples.Length)));
                    }
                }

                StreamTextResult current = stream.GetCurrentText();
                string display = Compose(rotation, current);
                if (display.Trim().Length > 0)
                {
                    lastNonEmpty = display;
                    onUpdate?.Invoke(display);
                }

                bool timeBoundary = samples.Length > 0 && rotation.AddFed(samples.Length);
                bool vadBoundary = vadUpdate.SpeechEnded;
                if (timeBoundary || vadBoundary)
                {
                    CloseUtterance();
                }

                if (vadUpdate.AutoStopRequested)
                {
                    // Hands-free endpointing: the VAD already waited out the
                    // trailing silence, so end the dictation cleanly.
                    break;
                }

                try
                {
                    await System.Threading.Tasks.Task.Delay(50, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Cancellation ends the dictation cleanly: finalise and
                    // return whatever the stream has committed so far.
                    break;
                }
            }

            stream.Complete();
            StreamTextResult final = stream.GetCurrentText();
            string finalText = !string.IsNullOrWhiteSpace(final.FullText)
                ? final.FullText
                : final.CommittedText + final.TentativeText;
            string result = (rotation.ClosedCommittedText + finalText).Trim();
            return result.Length > 0 ? result : lastNonEmpty.Trim();
        }
        finally
        {
            microphone.Stop();
        }
    }

    private static string Compose(UtteranceRotation rotation, StreamTextResult text)
        => rotation.ClosedCommittedText + text.FullText;
}
