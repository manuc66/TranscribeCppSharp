using TranscribeCppSharp.SharedSource;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>Operating system family relevant to text injection.</summary>
internal enum PasteOs
{
    Linux,
    Windows,
    Other,
}

/// <summary>How finished dictation text reaches the focused application.</summary>
internal enum PasteBackend
{
    /// <summary>Write the text to the clipboard only.</summary>
    ClipboardOnly,

    /// <summary>Type the text with <c>wtype</c> on Wayland.</summary>
    WaylandWtype,

    /// <summary>Type the text with <c>xdotool</c> on X11.</summary>
    X11Xdotool,

    /// <summary>Type the text with Win32 <c>SendInput</c> Unicode events.</summary>
    WindowsSendInput,
}

/// <summary>Everything the paste decision depends on, captured so it can be tested.</summary>
internal sealed record PasteEnvironment(
    PasteOs Os,
    bool WaylandSession,
    bool X11Session,
    string? WtypePath,
    string? XdotoolPath,
    bool AutoPasteEnabled);

/// <summary>The chosen backend plus the truthful reason shown to the user.</summary>
internal sealed record PastePlan(PasteBackend Backend, string? ToolPath, string Reason);

/// <summary>Pure auto-paste backend selection.</summary>
internal static class PastePlanner
{
    internal static PastePlan Plan(PasteEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);

        if (!env.AutoPasteEnabled)
        {
            return new PastePlan(PasteBackend.ClipboardOnly, null, "auto-paste disabled (--no-paste)");
        }

        if (env.Os == PasteOs.Windows)
        {
            return new PastePlan(PasteBackend.WindowsSendInput, null, "SendInput");
        }

        if (env.Os != PasteOs.Linux)
        {
            return new PastePlan(PasteBackend.ClipboardOnly, null, "auto-paste is not implemented on this platform");
        }

        if (env.WaylandSession)
        {
            return !string.IsNullOrWhiteSpace(env.WtypePath)
                ? new PastePlan(PasteBackend.WaylandWtype, env.WtypePath, "wtype")
                : new PastePlan(PasteBackend.ClipboardOnly, null, "wtype not found on PATH");
        }

        if (env.X11Session)
        {
            return !string.IsNullOrWhiteSpace(env.XdotoolPath)
                ? new PastePlan(PasteBackend.X11Xdotool, env.XdotoolPath, "xdotool")
                : new PastePlan(PasteBackend.ClipboardOnly, null, "xdotool not found on PATH");
        }

        return new PastePlan(PasteBackend.ClipboardOnly, null, "no Wayland or X11 session detected");
    }
}

/// <summary>Reads the current process environment into a <see cref="PasteEnvironment"/>.</summary>
internal static class PasteDetector
{
    internal static PasteEnvironment Detect(bool autoPasteEnabled, Func<string, string?>? resolveTool = null)
    {
        resolveTool ??= name => SafeToolResolver.Resolve(name);

        PasteOs os = OperatingSystem.IsWindows()
            ? PasteOs.Windows
            : OperatingSystem.IsLinux()
                ? PasteOs.Linux
                : PasteOs.Other;

        if (os != PasteOs.Linux)
        {
            return new PasteEnvironment(os, false, false, null, null, autoPasteEnabled);
        }

        bool wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        bool x11 = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
        string? wtype = wayland ? resolveTool("wtype") : null;
        string? xdotool = !wayland && x11 ? resolveTool("xdotool") : null;

        return new PasteEnvironment(os, wayland, x11, wtype, xdotool, autoPasteEnabled);
    }
}
