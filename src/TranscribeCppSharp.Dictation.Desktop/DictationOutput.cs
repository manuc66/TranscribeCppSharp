using DictationPoc;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>Outcome category of delivering a finished dictation.</summary>
internal enum OutputKind
{
    /// <summary>Nothing to deliver.</summary>
    Empty,

    /// <summary>Typed into the focused application; the clipboard was untouched.</summary>
    Pasted,

    /// <summary>Copied to the clipboard only (disabled, unavailable or paste failed).</summary>
    ClipboardOnly,

    /// <summary>Neither paste nor clipboard worked.</summary>
    Failed,
}

/// <summary>Result of one delivery attempt.</summary>
internal sealed record OutputResult(OutputKind Kind, string Status, string? Error = null);

/// <summary>Types text into the currently focused application.</summary>
internal interface ITextInjector
{
    /// <summary>Injects <paramref name="text"/>; returns false and an error message on failure.</summary>
    bool TryInject(string text, out string? error);
}

/// <summary>
/// Delivers dictation text: tries the configured injector, and falls back to
/// the clipboard on failure or when auto-paste is unavailable. The fallback is
/// explicit in the status so the user knows where the text went.
/// </summary>
internal sealed class DictationOutput
{
    private readonly ITextInjector? _injector;
    private readonly Action<string> _writeClipboard;
    private readonly string _clipboardReason;

    internal DictationOutput(ITextInjector? injector, Action<string> writeClipboard, string clipboardReason)
    {
        ArgumentNullException.ThrowIfNull(writeClipboard);
        _injector = injector;
        _writeClipboard = writeClipboard;
        _clipboardReason = string.IsNullOrWhiteSpace(clipboardReason) ? "auto-paste unavailable" : clipboardReason;
    }

    /// <summary>Builds the output pipeline for this machine from <paramref name="autoPasteEnabled"/>.</summary>
    internal static DictationOutput Create(bool autoPasteEnabled)
    {
        PasteEnvironment env = PasteDetector.Detect(autoPasteEnabled);
        PastePlan plan = PastePlanner.Plan(env);
        ITextInjector? injector = plan.Backend switch
        {
            PasteBackend.WindowsSendInput => new WindowsSendInputInjector(),
            PasteBackend.WaylandWtype => new ProcessTextInjector(
                plan.ToolPath!,
                TextInjectorCommands.Wtype(),
                "wtype"),
            PasteBackend.X11Xdotool => new XdotoolTextInjector(plan.ToolPath!),
            _ => null,
        };

        return new DictationOutput(injector, ClipboardWriter.Write, plan.Reason);
    }

    internal OutputResult Deliver(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new OutputResult(OutputKind.Empty, "No text transcribed.");
        }

        if (_injector is null)
        {
            return CopyToClipboard(text, $"Copied {text.Length} chars to clipboard ({_clipboardReason}).", error: null);
        }

        bool injected;
        string? injectError;
        try
        {
            injected = _injector.TryInject(text, out injectError);
        }
        catch (Exception ex) when (IsExpectedDeliveryFailure(ex))
        {
            injected = false;
            injectError = ex.Message;
        }

        if (injected)
        {
            return new OutputResult(OutputKind.Pasted, $"Pasted {text.Length} chars.");
        }

        string reason = string.IsNullOrWhiteSpace(injectError) ? "unknown error" : injectError!;
        return CopyToClipboard(
            text,
            $"Auto-paste failed ({reason}); copied {text.Length} chars to clipboard.",
            reason);
    }

    private OutputResult CopyToClipboard(string text, string successStatus, string? error)
    {
        try
        {
            _writeClipboard(text);
            return new OutputResult(OutputKind.ClipboardOnly, successStatus, error);
        }
        catch (Exception ex) when (IsExpectedDeliveryFailure(ex))
        {
            string status = error is null
                ? $"Clipboard failed: {ex.Message}"
                : $"Auto-paste failed ({error}); clipboard failed: {ex.Message}";
            return new OutputResult(OutputKind.Failed, status, ex.Message);
        }
    }

    private static bool IsExpectedDeliveryFailure(Exception ex)
        => ex is InvalidOperationException
            or PlatformNotSupportedException
            or System.ComponentModel.Win32Exception
            or IOException
            or TimeoutException
            or UnauthorizedAccessException;
}
