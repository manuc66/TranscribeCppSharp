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
        Action<string>? onUpdate = null)
    {
        ArgumentNullException.ThrowIfNull(model);

        using var session = model.CreateSession();
        using var stream = session.CreateStream();
        using var microphone = new MicrophoneCapture();
        var rotation = new UtteranceRotation(utteranceSeconds);

        stream.Begin(null, sp => sp.WithCommitPolicy(commitPolicy));
        microphone.Start();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                float[] samples = microphone.ReadAvailable();
                if (samples.Length > 0)
                {
                    stream.Feed(samples);
                }

                StreamTextResult current = stream.GetCurrentText();
                onUpdate?.Invoke(Compose(rotation, current));

                if (samples.Length > 0 && rotation.AddFed(samples.Length))
                {
                    stream.Complete();
                    rotation.Close(stream.GetCurrentText().CommittedText);
                    stream.Reset();
                    stream.Begin(null, sp => sp.WithCommitPolicy(commitPolicy));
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
            return (rotation.ClosedCommittedText + stream.GetCurrentText().FullText).Trim();
        }
        finally
        {
            microphone.Stop();
        }
    }

    private static string Compose(UtteranceRotation rotation, StreamTextResult text)
        => rotation.ClosedCommittedText + text.FullText;
}
