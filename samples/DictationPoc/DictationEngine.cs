using TranscribeCppSharp;
using TranscribeCppSharp.Interop;
using TranscribeCppSharp.UI.Services;

namespace DictationPoc;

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
        string? language = null)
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

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                float[] samples = microphone.ReadAvailable();
                if (samples.Length > 0)
                {
                    stream.Feed(samples);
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

                if (samples.Length > 0 && rotation.AddFed(samples.Length))
                {
                    stream.Complete();
                    rotation.Close(stream.GetCurrentText().CommittedText);
                    stream.Reset();
                    stream.Begin(runConfig, sp => sp.WithCommitPolicy(commitPolicy));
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
