using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using TranscribeCppSharp.SharedSource;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>Argument lists for the external text injectors, kept pure for tests.</summary>
internal static class TextInjectorCommands
{
    /// <summary><c>wtype -</c> reads the text from stdin.</summary>
    internal static string[] Wtype() => ["-"];

    /// <summary><c>xdotool type --clearmodifiers --file &lt;private file&gt;</c>.</summary>
    internal static string[] XdotoolType(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return ["type", "--clearmodifiers", "--file", path];
    }
}

/// <summary>Runs an external typing tool and feeds the text on stdin.</summary>
internal sealed class ProcessTextInjector : ITextInjector
{
    private readonly string _toolPath;
    private readonly string[] _arguments;
    private readonly string _displayName;
    private readonly TimeSpan _timeout;

    internal ProcessTextInjector(
        string toolPath,
        string[] arguments,
        string displayName,
        TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolPath);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        _toolPath = toolPath;
        _arguments = arguments;
        _displayName = displayName;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
    }

    public bool TryInject(string text, out string? error)
    {
        error = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _toolPath,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            };
            foreach (string argument in _arguments)
            {
                psi.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(psi)
                ?? throw new InvalidOperationException($"Could not start {_displayName}.");

            try
            {
                process.StandardInput.Write(text);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The tool exited before reading stdin (a failing or missing
                // argument case). Fall through to its exit code/stderr, which
                // carry the real reason instead of a broken-pipe message.
            }
            catch (InvalidOperationException)
            {
                // The process already exited and its stdin pipe is gone.
            }

            if (!process.WaitForExit((int)_timeout.TotalMilliseconds))
            {
                process.Kill(entireProcessTree: true);
                error = $"{_displayName} did not finish within {_timeout.TotalSeconds:0.#} s";
                return false;
            }

            if (process.ExitCode != 0)
            {
                string stderr = process.StandardError.ReadToEnd().Trim();
                error = stderr.Length > 0
                    ? $"{_displayName} exited with code {process.ExitCode}: {stderr}"
                    : $"{_displayName} exited with code {process.ExitCode}";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            error = ex.Message;
            return false;
        }
    }
}

/// <summary>
/// Types text with <c>xdotool</c> on X11. The text goes through an owner-only
/// temporary file rather than argv so it does not appear in the process list.
/// </summary>
internal sealed class XdotoolTextInjector : ITextInjector
{
    private readonly string _toolPath;

    internal XdotoolTextInjector(string toolPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolPath);
        _toolPath = toolPath;
    }

    public bool TryInject(string text, out string? error)
    {
        string path = Path.Combine(Path.GetTempPath(), $"tcs-dictate-{Guid.NewGuid():N}.txt");
        try
        {
            using (FileStream stream = PrivateTempFile.Create(path))
            {
                byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
                stream.Write(bytes);
            }

            var injector = new ProcessTextInjector(
                _toolPath,
                TextInjectorCommands.XdotoolType(path),
                "xdotool");
            return injector.TryInject(string.Empty, out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: the file is owner-only and in the temp directory.
            }
        }
    }
}

/// <summary>
/// Types text into the focused window with Win32 <c>SendInput</c> Unicode
/// events. Not runtime-tested on Windows in this repository; an elevated or
/// secure window can reject the events, in which case the caller falls back to
/// the clipboard.
/// </summary>
internal sealed class WindowsSendInputInjector : ITextInjector
{
    public bool TryInject(string text, out string? error)
    {
        if (!OperatingSystem.IsWindows())
        {
            error = "SendInput only runs on Windows.";
            return false;
        }

        return TryInjectOnWindows(text, out error);
    }

    [SupportedOSPlatform("windows")]
    private static bool TryInjectOnWindows(string text, out string? error)
    {
        error = null;
        const int ChunkChars = 64;
        var inputs = new List<Win32.Input>(ChunkChars * 2);

        foreach (char c in text)
        {
            if (c == '\r')
            {
                continue;
            }

            if (c == '\n')
            {
                inputs.Add(Win32.Input.Key(Win32.VkReturn, scan: 0, Win32.KeyEventKeyUp));
                inputs.Add(Win32.Input.Key(Win32.VkReturn, scan: 0, 0));
            }
            else
            {
                inputs.Add(Win32.Input.Unicode(c, Win32.KeyEventKeyUp));
                inputs.Add(Win32.Input.Unicode(c, 0));
            }

            if (inputs.Count >= ChunkChars * 2)
            {
                if (!Send(inputs, out error))
                {
                    return false;
                }

                inputs.Clear();
            }
        }

        return inputs.Count == 0 || Send(inputs, out error);
    }

    [SupportedOSPlatform("windows")]
    private static bool Send(List<Win32.Input> inputs, out string? error)
    {
        error = null;
        Win32.Input[] array = inputs.ToArray();
        uint sent = Win32.SendInput((uint)array.Length, array, Marshal.SizeOf<Win32.Input>());
        if (sent == array.Length)
        {
            return true;
        }

        int lastError = Marshal.GetLastWin32Error();
        error = sent == 0
            ? $"SendInput rejected the input (Win32 error {lastError}; an elevated or secure window may block it)"
            : $"SendInput accepted {sent} of {array.Length} events (an elevated or secure window may block the rest)";
        return false;
    }

    private static class Win32
    {
        internal const uint KeyEventKeyUp = 0x0002;
        internal const uint KeyEventUnicode = 0x0004;
        internal const ushort VkReturn = 0x0D;

        [StructLayout(LayoutKind.Sequential)]
        internal struct KeyboardInput
        {
            public ushort VirtualKey;
            public ushort ScanCode;
            public uint Flags;
            public uint Time;
            public nuint ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MouseInput
        {
            public int Dx;
            public int Dy;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public nuint ExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        internal struct InputUnion
        {
            [FieldOffset(0)]
            public KeyboardInput Keyboard;

            [FieldOffset(0)]
            public MouseInput Mouse;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Input
        {
            public uint Type;
            public InputUnion Union;

            internal static Input Unicode(char character, uint flags) => new()
            {
                Type = 1,
                Union = new InputUnion
                {
                    Keyboard = new KeyboardInput
                    {
                        VirtualKey = 0,
                        ScanCode = character,
                        Flags = KeyEventUnicode | flags,
                    },
                },
            };

            internal static Input Key(ushort virtualKey, ushort scan, uint flags) => new()
            {
                Type = 1,
                Union = new InputUnion
                {
                    Keyboard = new KeyboardInput
                    {
                        VirtualKey = virtualKey,
                        ScanCode = scan,
                        Flags = flags,
                    },
                },
            };
        }

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern uint SendInput(uint numberOfInputs, Input[] inputs, int sizeOfInput);
    }
}
