using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Windows hold-mode shortcut: Ctrl+Alt+Space through a low-level keyboard hook
/// (<c>WH_KEYBOARD_LL</c>), which reports both key down and key up and swallows
/// the chord so the space does not reach the focused application.
/// </summary>
/// <remarks>
/// Compiles on every platform but is selected only on Windows for hold mode.
/// It was not runtime-tested on Windows in this repository. Toggle mode keeps
/// <see cref="WindowsHotKeyShortcut"/> (RegisterHotKey).
/// </remarks>
internal sealed class WindowsLowLevelShortcut : IGlobalShortcut
{
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;
    private Win32.HookProc? _hookProc;
    private TaskCompletionSource? _started;
    private bool _spaceDown;
    private bool _disposed;

    public string Description => "Ctrl+Alt+Space (low-level hook, hold)";

    public bool SupportsRelease => true;

    public event Action? Pressed;
    public event Action? Released;
    public event Action<string>? StatusChanged;

    public Task StartAsync(string parentWindow)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The Windows keyboard hook only runs on Windows.");
        }

        if (_thread is not null)
        {
            return Task.CompletedTask;
        }

        _started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _hookProc = HookCallback;
        _thread = new Thread(Run) { IsBackground = true, Name = "DictationKeyboardHook" };
        _thread.Start();
        return AwaitStartedAsync(_started);
    }

    private static async Task AwaitStartedAsync(TaskCompletionSource started)
    {
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("Windows keyboard hook did not start within 5 s.");
        }
    }

    [SupportedOSPlatform("windows")]
    private void Run()
    {
        _threadId = Win32.GetCurrentThreadId();
        _hook = Win32.SetWindowsHookExW(Win32.WhKeyboardLl, _hookProc!, Win32.GetModuleHandleW(null), 0);
        if (_hook == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            _started!.TrySetException(new InvalidOperationException($"SetWindowsHookExW failed (Win32 error {error})."));
            return;
        }

        StatusChanged?.Invoke("Shortcut active: Ctrl+Alt+Space (hold)");
        _started!.TrySetResult();

        while (Win32.GetMessageW(out Win32.Msg message, IntPtr.Zero, 0, 0) > 0)
        {
            _ = Win32.TranslateMessage(ref message);
            _ = Win32.DispatchMessageW(ref message);
        }

        if (_hook != IntPtr.Zero)
        {
            _ = Win32.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    [SupportedOSPlatform("windows")]
    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<Win32.LowLevelKeyboardInput>(lParam);
            if (info.VirtualKey == Win32.VkSpace)
            {
                long message = wParam.ToInt64();
                bool down = message == Win32.WmKeyDown || message == Win32.WmSysKeyDown;
                bool up = message == Win32.WmKeyUp || message == Win32.WmSysKeyUp;

                if (down && !_spaceDown && Win32.IsDown(Win32.VkControl) && Win32.IsDown(Win32.VkMenu))
                {
                    _spaceDown = true;
                    Pressed?.Invoke();
                    return (IntPtr)1;
                }

                if (up && _spaceDown)
                {
                    _spaceDown = false;
                    Released?.Invoke();
                    return (IntPtr)1;
                }
            }
        }

        return Win32.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    public Task ConfigureAsync(string parentWindow)
    {
        StatusChanged?.Invoke("Windows hold shortcut is fixed to Ctrl+Alt+Space; no configuration UI in this build.");
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (OperatingSystem.IsWindows() && _threadId != 0)
        {
            _ = Win32.PostThreadMessageW(_threadId, Win32.WmQuit, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(TimeSpan.FromSeconds(2));
        }

        _thread = null;
    }

    private static class Win32
    {
        internal const int WhKeyboardLl = 13;
        internal const uint WmKeyDown = 0x0100;
        internal const uint WmKeyUp = 0x0101;
        internal const uint WmSysKeyDown = 0x0104;
        internal const uint WmSysKeyUp = 0x0105;
        internal const uint WmQuit = 0x0012;
        internal const uint VkSpace = 0x20;
        internal const int VkControl = 0x11;
        internal const int VkMenu = 0x12;

        internal delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Msg
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct LowLevelKeyboardInput
        {
            public uint VirtualKey;
            public uint ScanCode;
            public uint Flags;
            public uint Time;
            public nuint ExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        internal static extern int GetMessageW(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        internal static extern bool TranslateMessage(ref Msg lpMsg);

        [DllImport("user32.dll")]
        internal static extern IntPtr DispatchMessageW(ref Msg lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr GetModuleHandleW(string? lpModuleName);

        internal static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }
}
