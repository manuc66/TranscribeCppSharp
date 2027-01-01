using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Global Alt+Shift+Space hotkey on Windows via RegisterHotKey and a hidden
/// message-only window.
/// </summary>
/// <remarks>
/// Compiles on every platform but is selected only on Windows. It was not
/// runtime-tested on Windows when the POC was added. RegisterHotKey fires on
/// key down and not on release, so this shortcut declares
/// <see cref="SupportsRelease"/> false and is used for toggle mode only;
/// hold mode uses <see cref="WindowsLowLevelShortcut"/>.
/// </remarks>
internal sealed class WindowsHotKeyShortcut : IGlobalShortcut
{
    private const uint ModAlt = 0x0001;
    private const uint ModCtrl = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkSpace = 0x20;
    private const int HotkeyId = 1;
    private const uint WmHotKey = 0x0312;
    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const string WindowClassName = "TranscribeCppSharpDictationHotKey";

    private Win32.WndProc? _wndProc;
    private Thread? _thread;
    private IntPtr _window = IntPtr.Zero;
    private bool _disposed;

    public string Description => "Ctrl+Alt+Space (RegisterHotKey)";

    public bool SupportsRelease => false;

    public event Action? Pressed;

    /// <summary>Never raised: RegisterHotKey has no key-up notification.</summary>
    public event Action? Released
    {
        add { }
        remove { }
    }

    public event Action<string>? StatusChanged;

    public Task StartAsync(string parentWindow)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("RegisterHotKey only runs on Windows.");
        }

        if (_thread is not null)
        {
            return Task.CompletedTask;
        }

        StartOnWindows();
        return Task.CompletedTask;
    }

    [SupportedOSPlatform("windows")]
    private void StartOnWindows()
    {
        _wndProc = OnWindowMessage;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => RunMessageLoop(started)) { IsBackground = true, Name = "DictationHotKey" };
        _thread.Start();
        started.Task.Wait(TimeSpan.FromSeconds(5));
    }

    [SupportedOSPlatform("windows")]
    private void RunMessageLoop(TaskCompletionSource started)
    {
        IntPtr instance = Win32.GetModuleHandle(null);
        var windowClass = new Win32.WndClass
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc!),
            hInstance = instance,
            lpszClassName = WindowClassName,
        };

        ushort atom = Win32.RegisterClassW(ref windowClass);
        if (atom == 0)
        {
            started.TrySetException(new InvalidOperationException("RegisterClassW failed for the hotkey window."));
            return;
        }

        IntPtr window = Win32.CreateWindowExW(
            0, WindowClassName, string.Empty, 0, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (window == IntPtr.Zero)
        {
            started.TrySetException(new InvalidOperationException("CreateWindowExW failed for the hotkey window."));
            return;
        }

        _window = window;
        bool registered = Win32.RegisterHotKey(window, HotkeyId, ModAlt | ModCtrl | ModNoRepeat, VkSpace);
        if (!registered)
        {
            Win32.PostMessageW(window, WmClose, IntPtr.Zero, IntPtr.Zero);
            started.TrySetException(new InvalidOperationException(
                "RegisterHotKey failed for Ctrl+Alt+Space; another application may own that shortcut."));
            return;
        }

        StatusChanged?.Invoke("Shortcut active: Ctrl+Alt+Space");
        started.TrySetResult();

        while (Win32.GetMessageW(out Win32.Msg message, IntPtr.Zero, 0, 0) > 0)
        {
            Win32.TranslateMessage(ref message);
            Win32.DispatchMessageW(ref message);
        }

        Win32.UnregisterHotKey(window, HotkeyId);
        Win32.UnregisterClassW(WindowClassName, instance);
        _window = IntPtr.Zero;
    }

    [SupportedOSPlatform("windows")]
    private IntPtr OnWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case WmHotKey when wParam == (IntPtr)HotkeyId:
                Pressed?.Invoke();
                return IntPtr.Zero;
            case WmClose:
                Win32.DestroyWindow(hwnd);
                return IntPtr.Zero;
            case WmDestroy:
                Win32.PostQuitMessage(0);
                return IntPtr.Zero;
            default:
                return Win32.DefWindowProcW(hwnd, message, wParam, lParam);
        }
    }

    public Task ConfigureAsync(string parentWindow)
    {
        StatusChanged?.Invoke("Windows shortcut is fixed to Ctrl+Alt+Space; no configuration UI in this POC.");
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (OperatingSystem.IsWindows() && _window != IntPtr.Zero)
        {
            Win32.PostMessageW(_window, WmClose, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(TimeSpan.FromSeconds(2));
        }
    }

    [SupportedOSPlatform("windows")]
    private static class Win32
    {
        internal delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct WndClass
        {
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string? lpszClassName;
        }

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

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern ushort RegisterClassW(ref WndClass lpWndClass);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr CreateWindowExW(
            uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        internal static extern int GetMessageW(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        internal static extern bool TranslateMessage(ref Msg lpMsg);

        [DllImport("user32.dll")]
        internal static extern IntPtr DispatchMessageW(ref Msg lpMsg);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr DefWindowProcW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        internal static extern void PostQuitMessage(int nExitCode);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr GetModuleHandle(string? lpModuleName);
    }
}
