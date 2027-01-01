using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Tmds.DBus.Protocol;
using System.Diagnostics;

namespace TrayDictationPoc;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Trace.Listeners.Add(new ConsoleTraceListener());
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}

public sealed class App : Application, IDisposable
{
    private TrayIcon? _tray;
    private DictationController? _controller;
    private FloatingVuWindow? _floating;
    private Window? _leaseWindow;
    private string? _parentLease;
    private DBusConnection? _notifyConnection;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string modelPath = "test-models/moonshine-streaming-tiny-Q8_0.gguf";
            bool cpuOnly = false;
            int utteranceSeconds = 15;

            string[] args = desktop.Args ?? [];
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--model" when i + 1 < args.Length:
                        modelPath = args[++i];
                        break;
                    case "--cpu":
                        cpuOnly = true;
                        break;
                    case "--utterance" when i + 1 < args.Length:
                        if (!int.TryParse(args[++i], out utteranceSeconds) || utteranceSeconds < 0 || utteranceSeconds > 60)
                        {
                            utteranceSeconds = 15;
                        }
                        break;
                }
            }

            modelPath = Environment.GetEnvironmentVariable("TRANSCRIBE_DICTATION_MODEL") ?? modelPath;

            var statusItem = new NativeMenuItem("Starting…") { IsEnabled = false };
            var dictateItem = new NativeMenuItem("Dictate (toggle)");
            var configureItem = new NativeMenuItem("Configure shortcut");
            var indicatorItem = new NativeMenuItem("Hide indicator");
            var quitItem = new NativeMenuItem("Quit");

            var menu = new NativeMenu();
            menu.Items.Add(statusItem);
            menu.Items.Add(dictateItem);
            menu.Items.Add(configureItem);
            menu.Items.Add(indicatorItem);
            menu.Items.Add(quitItem);

            _tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://TrayDictationPoc/Assets/icon.png"))),
                ToolTipText = "TranscribeCppSharp Dictation — starting…",
                Menu = menu,
            };

            // A TrayIcon only gets a platform implementation when attached to a
            // TopLevel via TrayIcon.Icons. A tray-only app still needs an
            // invisible host window for that (and for the portal parent handle).
            _leaseWindow = new Window
            {
                Width = 1,
                Height = 1,
                Opacity = 0,
                ShowInTaskbar = false,
                WindowDecorations = WindowDecorations.None,
            };
            this.SetValue(TrayIcon.IconsProperty, new TrayIcons { _tray });
            _leaseWindow.Show();
            _floating = new FloatingVuWindow();
            _floating.ToggleRequested += (_, _) => _controller?.Toggle();

            void SetIndicatorVisible(bool visible)
            {
                if (_floating is null)
                {
                    return;
                }

                if (visible)
                {
                    _floating.Show();
                }
                else
                {
                    _floating.Hide();
                }

                indicatorItem.Header = visible ? "Hide indicator" : "Show indicator";
            }

            _floating.HideRequested += (_, _) => SetIndicatorVisible(false);
            indicatorItem.Click += (_, _) => SetIndicatorVisible(!_floating.IsVisible);
            _floating.Show();

            void SetStatus(string status)
            {
                void Apply()
                {
                    statusItem.Header = status;
                    _tray!.ToolTipText = $"TranscribeCppSharp Dictation — {status}";
                    Console.Error.WriteLine(status);
                    Console.Error.Flush();
                    _floating?.SetStatus(status);
                }

                if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                {
                    Apply();
                }
                else
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(Apply);
                }

                _ = NotifyAsync(status);
            }

            try
            {
                _controller = new DictationController(
                    modelPath,
                    cpuOnly,
                    utteranceSeconds,
                    SetStatus,
                    AcquireParentWindowAsync,
                    (state, level) => _floating?.SetState(state, level));
                dictateItem.Click += (_, _) => _controller.Toggle();
                configureItem.Click += (_, _) => _ = _controller.ConfigureShortcutAsync();
                quitItem.Click += (_, _) => desktop.TryShutdown();
                _tray.Clicked += (_, _) => _controller.Toggle();

                SetStatus($"Ready — {_controller.ShortcutDescription}");
                var shortcutThread = new Thread(() =>
                {
                    SetStatus("Shortcut task starting…");
                    try
                    {
                        _controller.StartAsync().GetAwaiter().GetResult();
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
                    {
                        SetStatus($"Shortcut error: {ex.Message}");
                    }
                }) { IsBackground = true, Name = "ShortcutSetup" };
                shortcutThread.Start();
            }
            catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException)
            {
                SetStatus($"Unavailable: {ex.Message}");
                dictateItem.IsEnabled = false;
            }

            desktop.Exit += (_, _) => Shutdown();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task<string> AcquireParentWindowAsync()
    {
        return await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
        {
            return _parentLease ??= await PortalParentLease.AcquireAsync(
                _leaseWindow ?? throw new InvalidOperationException("Tray host window is not available."));
        });
    }

    private async Task NotifyAsync(string status)
    {
        try
        {
            string? address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
            if (string.IsNullOrEmpty(address))
            {
                return;
            }

            _notifyConnection ??= new DBusConnection(address);
            await _notifyConnection.ConnectAsync();
            var writer = _notifyConnection.GetMessageWriter();
            writer.WriteMethodCallHeader(
                "org.freedesktop.portal.Desktop",
                "/org/freedesktop/portal/desktop",
                "org.freedesktop.portal.Notification",
                "AddNotification",
                "sa{sv}");
            writer.WriteString("dictation-status");
            var map = writer.WriteDictionaryStart();
            writer.WriteDictionaryEntryStart();
            writer.WriteString("title");
            writer.WriteVariantString("TranscribeCppSharp Dictation");
            writer.WriteDictionaryEntryStart();
            writer.WriteString("body");
            writer.WriteVariantString(status);
            writer.WriteDictionaryEnd(map);
            await _notifyConnection.CallMethodAsync(writer.CreateMessage());
        }
        catch (Exception ex) when (ex is InvalidOperationException or Tmds.DBus.Protocol.DBusErrorReplyException or System.Net.Sockets.SocketException)
        {
            Console.Error.WriteLine($"notification failed: {ex.Message}");
        }
    }

    public void Dispose() => Shutdown();

    private void Shutdown()
    {
        _controller?.Dispose();
        _controller = null;
        _tray?.Dispose();
        _tray = null;
        _leaseWindow?.Close();
        _leaseWindow = null;
        _floating?.Close();
        _floating = null;
        _parentLease = null;
        _notifyConnection?.Dispose();
        _notifyConnection = null;
    }
}
