using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Global shortcut on X11 via <c>XGrabKey</c> on the root window. Reports both
/// key press and key release, so hold (push-to-talk) mode works on X11.
/// </summary>
/// <remarks>
/// Grabs the chord in the four CapsLock/NumLock modifier variants and enables
/// detectable auto-repeat so holding the key does not produce a release between
/// repeat events. The X11 error handler is replaced for the process so a
/// BadAccess grab (another application owns the chord) is reported instead of
/// letting Xlib terminate the process. Runtime behaviour on a real X server is
/// not verified by the test suite in this repository.
/// </remarks>
internal sealed class X11Shortcut : IGlobalShortcut
{
    private const int KeyPress = 2;
    private const int KeyRelease = 3;
    private const int MappingNotify = 34;
    private const int GrabModeAsync = 1;

    private static readonly XErrorHandler ErrorHandler = OnXError;
    private static int _grabError;

    private readonly KeyChord _chord;
    private Thread? _thread;
    private volatile bool _disposed;
    private uint _keycode;
    private IntPtr _root;
    private int _baseMask;

    internal X11Shortcut(KeyChord chord)
    {
        if (string.IsNullOrWhiteSpace(chord.Key))
        {
            throw new ArgumentException("The X11 shortcut chord needs a key.", nameof(chord));
        }

        _chord = chord;
    }

    public string Description => $"{_chord} (X11 XGrabKey)";

    public bool SupportsRelease => true;

    public event Action? Pressed;
    public event Action? Released;
    public event Action<string>? StatusChanged;

    public Task StartAsync(string parentWindow)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("X11 shortcuts only run on Linux.");
        }

        if (_thread is not null)
        {
            return Task.CompletedTask;
        }

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        StartOnLinux(started);
        return AwaitStartedAsync(started);
    }

    [SupportedOSPlatform("linux")]
    private void StartOnLinux(TaskCompletionSource started)
    {
        _thread = new Thread(() => Run(started)) { IsBackground = true, Name = "DictationX11Shortcut" };
        _thread.Start();
    }

    private static async Task AwaitStartedAsync(TaskCompletionSource started)
    {
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("X11 shortcut did not start within 5 s.");
        }
    }

    [SupportedOSPlatform("linux")]
    private void Run(TaskCompletionSource started)
    {
        IntPtr display = IntPtr.Zero;
        try
        {
            display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero)
            {
                throw new InvalidOperationException(
                    "Cannot open the X11 display (DISPLAY is set, but the server is unreachable).");
            }

            XSetErrorHandler(Marshal.GetFunctionPointerForDelegate(ErrorHandler));
            int detectable = 0;
            _ = XkbSetDetectableAutoRepeat(display, 1, out detectable);
            Grab(display);
            StatusChanged?.Invoke($"Shortcut active: {_chord} (X11 XGrabKey)");
            started.TrySetResult();
            EventLoop(display);
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            started.TrySetException(ex);
            StatusChanged?.Invoke($"Shortcut error: {ex.Message}");
        }
        finally
        {
            if (display != IntPtr.Zero)
            {
                Ungrab(display);
                _ = XSync(display, 0);
                _ = XCloseDisplay(display);
            }
        }
    }

    [SupportedOSPlatform("linux")]
    private void Grab(IntPtr display)
    {
        byte[] name = Encoding.UTF8.GetBytes(KeyChord.KeysymName(_chord.Key) + "\0");
        nuint keysym = XStringToKeysym(name);
        if (keysym == 0)
        {
            throw new InvalidOperationException($"X11 does not know the key '{_chord.Key}'.");
        }

        byte keycode = XKeysymToKeycode(display, keysym);
        if (keycode == 0)
        {
            throw new InvalidOperationException($"X11 has no keycode for '{_chord.Key}'.");
        }

        _keycode = keycode;
        _root = XDefaultRootWindow(display);
        _baseMask = X11ModifierMasks.ToMask(_chord.Modifiers);

        _grabError = 0;
        foreach (int variant in X11ModifierMasks.WithLockVariants(_baseMask))
        {
            _ = XGrabKey(display, (int)_keycode, (uint)variant, _root, 0, GrabModeAsync, GrabModeAsync);
        }

        _ = XSync(display, 0);
        if (_grabError != 0)
        {
            _keycode = 0;
            throw new InvalidOperationException(
                $"X11 refused {_chord}; another application may already own that shortcut.");
        }
    }

    [SupportedOSPlatform("linux")]
    private void Ungrab(IntPtr display)
    {
        if (_keycode == 0 || _root == IntPtr.Zero)
        {
            return;
        }

        foreach (int variant in X11ModifierMasks.WithLockVariants(_baseMask))
        {
            _ = XUngrabKey(display, (int)_keycode, (uint)variant, _root);
        }

        _keycode = 0;
    }

    [SupportedOSPlatform("linux")]
    private void Regrab(IntPtr display)
    {
        Ungrab(display);
        Grab(display);
    }

    [SupportedOSPlatform("linux")]
    private void EventLoop(IntPtr display)
    {
        IntPtr buffer = Marshal.AllocHGlobal(X11Layout.EventBufferSize(IntPtr.Size));
        try
        {
            int keycodeOffset = X11Layout.KeycodeOffset(IntPtr.Size);
            while (!_disposed)
            {
                while (XPending(display) > 0)
                {
                    _ = XNextEvent(display, buffer);
                    int type = Marshal.ReadInt32(buffer, 0);
                    if (type is KeyPress or KeyRelease)
                    {
                        uint keycode = (uint)Marshal.ReadInt32(buffer, keycodeOffset);
                        if (keycode != _keycode)
                        {
                            continue;
                        }

                        if (type == KeyPress)
                        {
                            Pressed?.Invoke();
                        }
                        else
                        {
                            Released?.Invoke();
                        }
                    }
                    else if (type == MappingNotify)
                    {
                        try
                        {
                            Regrab(display);
                        }
                        catch (InvalidOperationException ex)
                        {
                            StatusChanged?.Invoke($"Shortcut regrab failed: {ex.Message}");
                        }
                    }
                }

                Thread.Sleep(10);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public Task ConfigureAsync(string parentWindow)
    {
        StatusChanged?.Invoke($"X11 shortcut is fixed to {_chord}; no configuration UI in this build.");
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
    }

    private static int OnXError(IntPtr display, IntPtr errorEvent)
    {
        _grabError = 1;
        return 0;
    }

    private delegate int XErrorHandler(IntPtr display, IntPtr errorEvent);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(IntPtr name);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XDefaultRootWindow(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern nuint XStringToKeysym(byte[] name);

    [DllImport("libX11.so.6")]
    private static extern byte XKeysymToKeycode(IntPtr display, nuint keysym);

    [DllImport("libX11.so.6")]
    private static extern int XGrabKey(
        IntPtr display,
        int keycode,
        uint modifiers,
        IntPtr grabWindow,
        int ownerEvents,
        int pointerMode,
        int keyboardMode);

    [DllImport("libX11.so.6")]
    private static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, IntPtr grabWindow);

    [DllImport("libX11.so.6")]
    private static extern int XSync(IntPtr display, int discard);

    [DllImport("libX11.so.6")]
    private static extern int XPending(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XNextEvent(IntPtr display, IntPtr eventReturn);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XSetErrorHandler(IntPtr handler);

    [DllImport("libX11.so.6")]
    private static extern int XkbSetDetectableAutoRepeat(IntPtr display, int detectable, out int supported);
}
