using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Tmds.DBus.Protocol;
using System.Diagnostics;
using TranscribeCppSharp.Dictation;

namespace TranscribeCppSharp.Dictation.Desktop;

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
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        base.Initialize();
    }

    private TrayIcon? _tray;
    private DictationController? _controller;
    private FloatingVuWindow? _floating;
    private HistoryWindow? _historyWindow;
    private Window? _leaseWindow;
    private string? _parentLease;
    private DBusConnection? _notifyConnection;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string[] cliArgs = desktop.Args ?? [];
            string? modelEnvironment = Environment.GetEnvironmentVariable("TRANSCRIBE_DICTATION_MODEL");
            bool modelForced = !string.IsNullOrWhiteSpace(modelEnvironment)
                || HasNonDefaultModelArg(cliArgs);
            var startupWarnings = new List<string>();
            FloatingIndicatorPosition? savedIndicatorPosition = FloatingIndicatorPositionStore.Load(out string? indicatorWarning);
            if (indicatorWarning is not null)
            {
                startupWarnings.Add(indicatorWarning);
            }

            DictationOptions options = DictationOptions.Parse(
                desktop.Args,
                modelEnvironment);
            DictationSelection? savedSelection = null;
            if (!modelForced)
            {
                savedSelection = DictationSelectionStore.Load(out string? selectionWarning);
                if (selectionWarning is not null)
                {
                    startupWarnings.Add(selectionWarning);
                }
            }

            string? language = savedSelection?.Language;
            bool needsModelSetup = false;
            if (savedSelection is { } saved)
            {
                if (File.Exists(saved.ModelPath))
                {
                    options = options with { ModelPath = saved.ModelPath };
                }
                else
                {
                    startupWarnings.Add($"Modèle mémorisé introuvable : {saved.ModelPath}. Choisis un modèle.");
                    needsModelSetup = true;
                }
            }
            else if (!modelForced)
            {
                string? systemLanguage = DictationModelCatalog.SystemLanguageCode();
                IReadOnlyList<ModelChoice> installed = DictationModelCatalog.Choices(options.ModelPath)
                    .Where(c => c.IsInstalled)
                    .ToList();
                IReadOnlyList<ModelChoice> ordered = DictationModelCatalog.OrderForLanguage(installed, systemLanguage);
                ModelChoice? preferred = ordered.FirstOrDefault(c => c.SupportsLanguage(systemLanguage));
                preferred ??= ordered.Count > 0 ? ordered[0] : null;

                if (preferred is not null)
                {
                    options = options with { ModelPath = preferred.Path };
                    // Keep the language explicit when the system language matches; it helps
                    // multilingual models and is visible/editable in the picker.
                    if (language is null && systemLanguage is not null && preferred.SupportsLanguage(systemLanguage))
                    {
                        language = systemLanguage;
                    }
                }
                else if (!File.Exists(options.ModelPath))
                {
                    needsModelSetup = true;
                }
            }

            var statusItem = new NativeMenuItem("Starting…") { IsEnabled = false };
            var dictateItem = new NativeMenuItem("Dictate (toggle)");
            var configureItem = new NativeMenuItem("Configure shortcut");
            var modelItem = new NativeMenuItem("Modèle et langue…");
            var historyItem = new NativeMenuItem("Historique…");
            var indicatorItem = new NativeMenuItem("Hide indicator");
            var quitItem = new NativeMenuItem("Quit");

            var menu = new NativeMenu();
            menu.Items.Add(statusItem);
            menu.Items.Add(dictateItem);
            menu.Items.Add(configureItem);
            menu.Items.Add(modelItem);
            menu.Items.Add(historyItem);
            menu.Items.Add(indicatorItem);
            menu.Items.Add(quitItem);

            _tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://TranscribeCppSharp.Dictation.Desktop/Assets/icon.png"))),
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
            _floating = new FloatingVuWindow(
                savedIndicatorPosition,
                position =>
                {
                    if (!FloatingIndicatorPositionStore.Save(position, out string? error))
                    {
                        SetStatus(error ?? "Could not save floating indicator position.");
                    }
                });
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
                    _floating.FlushPosition();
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

            ModelSettingsWindow? settingsWindow = null;
            void OpenModelSettings()
            {
                if (settingsWindow is not null)
                {
                    settingsWindow.Activate();
                    return;
                }

                string currentPath = _controller?.ModelPath ?? options.ModelPath;
                IReadOnlyList<ModelChoice> choices = DictationModelCatalog.Choices(currentPath);
                settingsWindow = new ModelSettingsWindow(
                    choices,
                    currentPath,
                    language,
                    (choice, selectedLanguage) =>
                    {
                        if (_controller is null || !_controller.TryUpdateModel(choice.Path, selectedLanguage))
                        {
                            return false;
                        }

                        language = selectedLanguage;
                        if (!DictationSelectionStore.Save(new DictationSelection(choice.Path, selectedLanguage), out string? error))
                        {
                            SetStatus($"Modèle changé, mais impossible d'enregistrer le choix : {error}");
                        }
                        else
                        {
                            SetStatus($"Model: {choice.Alias} · langue {(selectedLanguage ?? "auto")}");
                        }

                        return true;
                    });
                settingsWindow.Closed += (_, _) => settingsWindow = null;
                settingsWindow.Show();
            }

            void OpenHistory()
            {
                if (_historyWindow is not null)
                {
                    _historyWindow.Activate();
                    return;
                }

                try
                {
                    var store = new DictationHistoryStore(DictationHistoryPath.ResolveDefault());
                    var viewModel = new HistoryViewModel(store);
                    _historyWindow = new HistoryWindow(viewModel);
                    _historyWindow.Closed += (_, _) => _historyWindow = null;
                    _historyWindow.Show();
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    SetStatus($"History unavailable: {ex.Message}");
                }
            }

            try
            {
                _controller = new DictationController(
                    options,
                    SetStatus,
                    AcquireParentWindowAsync,
                    (state, level) => _floating?.SetState(state, level),
                    language);
                dictateItem.Click += (_, _) => _controller.Toggle();
                configureItem.Click += (_, _) => _ = _controller.ConfigureShortcutAsync();
                modelItem.Click += (_, _) => OpenModelSettings();
                historyItem.Click += (_, _) => OpenHistory();
                quitItem.Click += (_, _) => desktop.TryShutdown();
                _tray.Clicked += (_, _) => _controller.Toggle();

                SetStatus($"Ready — {_controller.ShortcutDescription} · {DictationModelCatalog.DisplayName(_controller.ModelPath)}");
                foreach (string warning in startupWarnings.Concat(_controller.StartupWarnings))
                {
                    SetStatus(warning);
                }
                if (needsModelSetup || !File.Exists(_controller.ModelPath))
                {
                    SetStatus("Aucun modèle prêt : ouvre « Modèle et langue… » pour en télécharger un.");
                    Avalonia.Threading.Dispatcher.UIThread.Post(OpenModelSettings);
                }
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

    private static bool HasNonDefaultModelArg(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--model" && i + 1 < args.Length)
            {
                return !string.Equals(args[i + 1], DictationOptions.DefaultModelPath, StringComparison.Ordinal);
            }
        }

        return false;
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
        _floating?.FlushPosition();
        _floating?.Close();
        _floating = null;
        _historyWindow?.Close();
        _historyWindow = null;
        _parentLease = null;
        _notifyConnection?.Dispose();
        _notifyConnection = null;
    }
}
