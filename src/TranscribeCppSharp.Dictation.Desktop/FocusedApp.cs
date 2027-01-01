using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TranscribeCppSharp.SharedSource;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>How the focused application id is obtained on this machine.</summary>
internal enum FocusBackend
{
    None,
    WindowsForeground,
    X11Xdotool,
}

/// <summary>Environment inputs for <see cref="FocusPlanner"/>.</summary>
internal sealed record FocusEnvironment(PasteOs Os, bool WaylandSession, bool X11Session, string? XdotoolPath);

/// <summary>Chosen focused-app backend and its truthful reason.</summary>
internal sealed record FocusPlan(FocusBackend Backend, string? ToolPath, string Reason);

/// <summary>Reads the id of the application that currently has keyboard focus.</summary>
internal interface IFocusedAppProvider
{
    /// <summary>Returns the focused app id, or null when it cannot be determined.</summary>
    string? GetFocusedAppId();
}

/// <summary>Pure focused-app id helpers.</summary>
internal static class FocusedAppId
{
    /// <summary>
    /// Extracts an app id from <c>xdotool getwindowclassname</c> output: the
    /// first non-empty line, trimmed; null when there is none.
    /// </summary>
    internal static string? FromXdotoolClassName(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return null;
    }
}

/// <summary>Pure selection of the focused-app backend.</summary>
internal static class FocusPlanner
{
    internal static FocusPlan Plan(FocusEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);

        if (env.Os == PasteOs.Windows)
        {
            return new FocusPlan(FocusBackend.WindowsForeground, null, "GetForegroundWindow");
        }

        if (env.Os != PasteOs.Linux)
        {
            return new FocusPlan(FocusBackend.None, null, "focused-app detection is not implemented on this platform");
        }

        if (env.WaylandSession)
        {
            return new FocusPlan(FocusBackend.None, null, "Wayland exposes no standard focused-application API");
        }

        if (!env.X11Session)
        {
            return new FocusPlan(FocusBackend.None, null, "no X11 display detected");
        }

        return !string.IsNullOrWhiteSpace(env.XdotoolPath)
            ? new FocusPlan(FocusBackend.X11Xdotool, env.XdotoolPath, "xdotool")
            : new FocusPlan(FocusBackend.None, null, "xdotool not found on PATH");
    }
}

/// <summary>Builds the focused-app provider for this machine and reports when app rules cannot run.</summary>
internal static class FocusedAppDetector
{
    internal static IFocusedAppProvider? Create(bool appRulesConfigured, out string? warning)
    {
        warning = null;
        FocusEnvironment env = Detect();
        FocusPlan plan = FocusPlanner.Plan(env);
        IFocusedAppProvider? provider = plan.Backend switch
        {
            FocusBackend.WindowsForeground => new WindowsFocusedAppProvider(),
            FocusBackend.X11Xdotool => new XdotoolFocusedAppProvider(plan.ToolPath!),
            _ => null,
        };

        if (provider is null && appRulesConfigured)
        {
            warning = $"Per-app output rules are configured but the focused application cannot be read ({plan.Reason}); they are not applied.";
        }

        return provider;
    }

    internal static FocusEnvironment Detect(Func<string, string?>? resolveTool = null)
    {
        resolveTool ??= name => SafeToolResolver.Resolve(name);

        PasteOs os = OperatingSystem.IsWindows()
            ? PasteOs.Windows
            : OperatingSystem.IsLinux()
                ? PasteOs.Linux
                : PasteOs.Other;
        if (os != PasteOs.Linux)
        {
            return new FocusEnvironment(os, false, false, null);
        }

        bool wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        bool x11 = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
        string? xdotool = !wayland && x11 ? resolveTool("xdotool") : null;
        return new FocusEnvironment(os, wayland, x11, xdotool);
    }
}

/// <summary>Windows: foreground window owner process name.</summary>
internal sealed class WindowsFocusedAppProvider : IFocusedAppProvider
{
    public string? GetFocusedAppId()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        return GetOnWindows();
    }

    [SupportedOSPlatform("windows")]
    private static string? GetOnWindows()
    {
        try
        {
            IntPtr window = Win32.GetForegroundWindow();
            if (window == IntPtr.Zero)
            {
                return null;
            }

            _ = Win32.GetWindowThreadProcessId(window, out uint processId);
            if (processId == 0)
            {
                return null;
            }

            using Process process = Process.GetProcessById((int)processId);
            string name = process.ProcessName.Trim();
            return name.Length == 0 ? null : name;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            Trace.TraceWarning($"focused-app detection (Windows) failed: {ex.Message}");
            return null;
        }
    }

    private static class Win32
    {
        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    }
}

/// <summary>X11: active window class name through <c>xdotool</c>.</summary>
internal sealed class XdotoolFocusedAppProvider : IFocusedAppProvider
{
    private readonly string _toolPath;

    internal XdotoolFocusedAppProvider(string toolPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolPath);
        _toolPath = toolPath;
    }

    public string? GetFocusedAppId()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _toolPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("getactivewindow");
            psi.ArgumentList.Add("getwindowclassname");
            using Process? process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            if (!process.WaitForExit(1000))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            if (process.ExitCode != 0)
            {
                return null;
            }

            return FocusedAppId.FromXdotoolClassName(process.StandardOutput.ReadToEnd());
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            Trace.TraceWarning($"focused-app detection (xdotool) failed: {ex.Message}");
            return null;
        }
    }
}
