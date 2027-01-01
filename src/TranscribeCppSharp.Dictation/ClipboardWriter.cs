using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TranscribeCppSharp.SharedSource;

namespace TranscribeCppSharp.Dictation;

/// <summary>
/// Writes the finished dictation to the system clipboard.
/// </summary>
/// <remarks>
/// Linux uses <c>wl-copy</c> on Wayland and <c>xclip</c>/<c>xsel</c> on X11;
/// Windows uses the Win32 clipboard API directly. Other platforms throw
/// <see cref="PlatformNotSupportedException"/>.
/// </remarks>
public static class ClipboardWriter
{
    /// <summary>Writes <paramref name="text"/> to the system clipboard.</summary>
    /// <param name="text">The non-empty text to copy.</param>
    public static void Write(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);

        if (OperatingSystem.IsLinux())
        {
            WriteLinux(text);
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            WriteWindows(text);
            return;
        }

        throw new PlatformNotSupportedException("Clipboard writing is implemented for Linux and Windows only.");
    }

    [SupportedOSPlatform("linux")]
    private static void WriteLinux(string text)
    {
        bool wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        string? tool = null;
        List<string> args = [];

        if (wayland)
        {
            string? wlCopy = SafeToolResolver.Resolve("wl-copy");
            if (wlCopy is not null)
            {
                tool = wlCopy;
            }
        }

        if (tool is null)
        {
            string? xclip = SafeToolResolver.Resolve("xclip");
            if (xclip is not null)
            {
                tool = xclip;
                args.Add("-selection");
                args.Add("clipboard");
            }
        }

        if (tool is null)
        {
            string? xsel = SafeToolResolver.Resolve("xsel");
            if (xsel is not null)
            {
                tool = xsel;
                args.Add("--clipboard");
                args.Add("--input");
            }
        }

        if (tool is null)
        {
            throw new InvalidOperationException(
                "No trusted clipboard tool found (wl-copy, xclip or xsel). Copy the text from stdout instead.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = tool,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string argument in args)
        {
            psi.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Could not start {Path.GetFileName(tool)} for clipboard write.");
        process.StandardInput.Write(text);
        process.StandardInput.Close();

        // wl-copy/xclip/xsel fork a daemon that keeps ownership of the
        // clipboard and of the inherited stderr pipe. Reading stderr to EOF
        // here would therefore block forever; wait for the parent process
        // only, and let Dispose close our ends of the redirected pipes.
        if (!process.WaitForExit(5000))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"{Path.GetFileName(tool)} did not hand off the clipboard within 5 s.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(tool)} exited with code {process.ExitCode}.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void WriteWindows(string text)
    {
        // A clipboard can be held briefly by another process; retry instead of
        // failing on the first busy OpenClipboard.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(50);
                continue;
            }

            try
            {
                if (!EmptyClipboard())
                {
                    throw new InvalidOperationException("EmptyClipboard failed.");
                }

                char[] chars = (text + "\0").ToCharArray();
                IntPtr memory = GlobalAlloc(GmemMoveable, (nuint)(chars.Length * sizeof(char)));
                if (memory == IntPtr.Zero)
                {
                    throw new InvalidOperationException("GlobalAlloc failed for clipboard data.");
                }

                IntPtr target = GlobalLock(memory);
                if (target == IntPtr.Zero)
                {
                    GlobalFree(memory);
                    throw new InvalidOperationException("GlobalLock failed for clipboard data.");
                }

                try
                {
                    Marshal.Copy(chars, 0, target, chars.Length);
                }
                finally
                {
                    GlobalUnlock(memory);
                }

                if (SetClipboardData(CfUnicodeText, memory) == IntPtr.Zero)
                {
                    GlobalFree(memory);
                    throw new InvalidOperationException("SetClipboardData failed.");
                }

                return;
            }
            finally
            {
                CloseClipboard();
            }
        }

        throw new InvalidOperationException("Could not open the Windows clipboard (it stayed busy).");
    }

    private const uint GmemMoveable = 0x0002;
    private const uint CfUnicodeText = 13;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
