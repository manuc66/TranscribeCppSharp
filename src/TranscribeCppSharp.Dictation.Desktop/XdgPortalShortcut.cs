#pragma warning disable CS0618 // Tmds.DBus.Protocol 0.94.1: the non-obsolete AddMatchAsync overload does not deliver signals to a dedicated thread here.
using System.ComponentModel;
using System.Diagnostics;
using Tmds.DBus.Protocol;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Global shortcut over xdg-desktop-portal's GlobalShortcuts interface (Wayland).
/// </summary>
/// <remarks>
/// Verified portal sequence on KDE Wayland 1.21+: register the app id via
/// org.freedesktop.host.portal.Registry.Register, create a session with both
/// handle_token and session_handle_token (omitting the latter crashes the
/// portal), then bind the shortcut. Binding presents a desktop permission
/// dialog that the user must approve before Activated/Deactivated arrive.
/// </remarks>
internal sealed class XdgPortalShortcut : IGlobalShortcut
{
    private const string Service = "org.freedesktop.portal.Desktop";
    private const string Path = "/org/freedesktop/portal/desktop";
    private const string GlobalInterface = "org.freedesktop.portal.GlobalShortcuts";
    private const string RegistryInterface = "org.freedesktop.host.portal.Registry";
    private const string RequestInterface = "org.freedesktop.portal.Request";
    private const string ShortcutId = "dictate";
    private const string PreferredTrigger = "<Ctrl><Alt>Space";
    private const string KdeAccelService = "org.kde.kglobalaccel";
    private const string KdeAccelPath = "/kglobalaccel";
    private const string KdeAccelInterface = "org.kde.KGlobalAccel";

    // Qt6: ControlModifier | AltModifier | Key_Space.
    private static readonly int[] PreferredTriggerKeys = [0x04000000 | 0x08000000 | 0x20];
    private static readonly string[] ActionId =
    [
        ShortcutFactory.AppId,
        ShortcutId,
        "TranscribeCppSharp Dictation",
        "Toggle local dictation",
    ];

    private readonly List<IDisposable> _subscriptions = [];
    private DBusConnection? _connection;
    private string? _sessionHandle;
    private string _parentWindow = string.Empty;
    private bool _disposed;
    private bool _kdeShortcutBound;
    private long _lastTriggerTicks;

    public string Description => $"Ctrl+Alt+Space (portal, app id {ShortcutFactory.AppId})";

    public bool SupportsRelease => true;

    public event Action? Pressed;
    public event Action? Released;
    public event Action<string>? StatusChanged;

    public Task ConfigureAsync(string parentWindow)
    {
        _parentWindow = parentWindow;
        return TryOpenConfigurationAsync();
    }

    private async Task ConfigureShortcutsAsync()
    {
        var writer = _connection!.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, Path, GlobalInterface, "ConfigureShortcuts", "osa{sv}");
        writer.WriteObjectPath(_sessionHandle!);
        writer.WriteString(_parentWindow);
        var options = writer.WriteDictionaryStart();
        writer.WriteDictionaryEnd(options);
        await _connection.CallMethodAsync(writer.CreateMessage()).ConfigureAwait(false);
    }

    public async Task StartAsync(string parentWindow)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _parentWindow = parentWindow;
        string address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")
            ?? throw new InvalidOperationException("DBUS_SESSION_BUS_ADDRESS is not set; no session bus available.");
        StatusChanged?.Invoke("Connecting to portal…");
        var connection = new DBusConnection(address);
        await connection.ConnectAsync().ConfigureAwait(false);
        _connection = connection;
        StatusChanged?.Invoke("Connected to session bus.");

        string unique = (connection.UniqueName ?? throw new InvalidOperationException("D-Bus connection has no unique name.")).TrimStart(':').Replace('.', '_');
        int pid = Environment.ProcessId;
        string createToken = $"dictreq{pid}";
        string sessionToken = $"dictsess{pid}";
        string createRequestPath = $"{Path}/request/{unique}/{createToken}";

        var createResponse = new TaskCompletionSource<(uint Response, string SessionHandle)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        AddSubscription(await connection.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Interface = RequestInterface, Member = "Response", Path = createRequestPath },
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                uint response = reader.ReadUInt32();
                var results = reader.ReadDictionaryOfStringToVariantValue();
                string session = results.TryGetValue("session_handle", out var value) ? value.GetString() : string.Empty;
                return (response, session);
            },
            (Exception? ex, (uint Response, string SessionHandle) value, object? _, object? __) =>
            {
                if (ex is not null)
                {
                    createResponse.TrySetException(ex);
                }
                else
                {
                    createResponse.TrySetResult(value);
                }
            },
            ObserverFlags.None, null, null, true).ConfigureAwait(false));

        await RegisterAppIdAsync(connection).ConfigureAwait(false);
        StatusChanged?.Invoke("Portal app id registered; creating session…");

        var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, Path, GlobalInterface, "CreateSession", "a{sv}");
        var options = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString(createToken);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("session_handle_token");
        writer.WriteVariantString(sessionToken);
        writer.WriteDictionaryEnd(options);
        string returnedRequest = await connection.CallMethodAsync<string>(
            writer.CreateMessage(),
            static (Message message, object? _) => message.GetBodyReader().ReadObjectPathAsString()).ConfigureAwait(false);
        if (returnedRequest != createRequestPath)
        {
            StatusChanged?.Invoke($"Portal CreateSession returned an unexpected request path: {returnedRequest}");
            return;
        }

        var response = await createResponse.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (response.Response != 0 || string.IsNullOrEmpty(response.SessionHandle))
        {
            StatusChanged?.Invoke($"Portal CreateSession refused (response {response.Response}).");
            return;
        }

        var activated = await connection.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Interface = GlobalInterface, Member = "Activated", Path = Path },
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                return (Session: reader.ReadObjectPathAsString(), Id: reader.ReadString());
            },
            (Exception? ex, (string Session, string Id) value, object? _, object? __) =>
            {
                if (ex is not null || _sessionHandle is null)
                {
                    return;
                }

                if (value.Session == _sessionHandle && value.Id == ShortcutId)
                {
                    RaisePressed();
                }
            },
            ObserverFlags.None, null, null, true).ConfigureAwait(false);
        AddSubscription(activated);

        // The portal's Deactivated signal is the key release for hold mode.
        var deactivated = await connection.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Interface = GlobalInterface, Member = "Deactivated", Path = Path },
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                return (Session: reader.ReadObjectPathAsString(), Id: reader.ReadString());
            },
            (Exception? ex, (string Session, string Id) value, object? _, object? __) =>
            {
                if (ex is null && _sessionHandle is not null
                    && value.Session == _sessionHandle && value.Id == ShortcutId)
                {
                    Released?.Invoke();
                }
            },
            ObserverFlags.None, null, null, true).ConfigureAwait(false);
        AddSubscription(deactivated);

        _sessionHandle = response.SessionHandle;
        StatusChanged?.Invoke("Session created; subscribing shortcut signals…");
        await SubscribeKdeShortcutAsync(connection).ConfigureAwait(false);
        _ = BindAsync(connection, unique, pid).ContinueWith(
            t => StatusChanged?.Invoke($"Shortcut error: {t.Exception?.InnerException?.Message ?? "unknown"}"),
            System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>
    /// KDE-specific fallback: xdg-desktop-portal-kde 1.21 may register the
    /// KGlobalAccel component without ever answering BindShortcuts, so no
    /// portal Activated signal is emitted even after the user assigns a key in
    /// System Settings. Listening to KGlobalAccel directly makes that key work.
    /// </summary>
    private async Task SubscribeKdeShortcutAsync(DBusConnection connection)
    {
        string componentPath = $"/component/{ShortcutFactory.AppId.Replace('.', '_')}";
        AddSubscription(await connection.AddMatchAsync(
            new MatchRule
            {
                Type = MessageType.Signal,
                Interface = "org.kde.kglobalaccel.Component",
                Member = "globalShortcutPressed",
                Path = componentPath,
            },
            static (Message message, object? _) =>
            {
                var reader = message.GetBodyReader();
                reader.ReadString(); // componentUnique
                return reader.ReadString(); // shortcutUnique
            },
            (Exception? ex, string shortcut, object? _, object? __) =>
            {
                if (ex is null && shortcut == ShortcutId)
                {
                    RaisePressed();
                }
            },
            ObserverFlags.None, null, null, true).ConfigureAwait(false));
        StatusChanged?.Invoke($"KDE shortcut bridge active for {ShortcutFactory.AppId}");
    }

    private void RaisePressed()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Exchange(ref _lastTriggerTicks, now) < 250)
        {
            return; // Both portal and KGlobalAccel may fire for the same press.
        }

        Pressed?.Invoke();
    }

    private async Task BindAsync(DBusConnection connection, string unique, int pid)
    {
        string bindToken = $"bindreq{pid}";
        string bindRequestPath = $"{Path}/request/{unique}/{bindToken}";
        var bindResponse = new TaskCompletionSource<(uint Response, string Trigger)>(TaskCreationOptions.RunContinuationsAsynchronously);
        IDisposable sub = await connection.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Interface = RequestInterface, Member = "Response", Path = bindRequestPath },
            static (Message message, object? _) => ReadBindResponse(message),
            (Exception? ex, (uint Response, string Trigger) value, object? _, object? __) =>
            {
                if (ex is not null)
                {
                    bindResponse.TrySetException(ex);
                }
                else
                {
                    bindResponse.TrySetResult(value);
                }
            },
            ObserverFlags.None, null, null, true).ConfigureAwait(false);
        AddSubscription(sub);

        var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, Path, GlobalInterface, "BindShortcuts", "oa(sa{sv})sa{sv}");
        string session = _sessionHandle ?? throw new InvalidOperationException("No portal session handle.");
        writer.WriteObjectPath(session);
        var shortcuts = writer.WriteArrayStart(DBusType.Struct);
        writer.WriteStructureStart();
        writer.WriteString(ShortcutId);
        var properties = writer.WriteArrayStart(DBusType.DictEntry);
        writer.WriteDictionaryEntryStart();
        writer.WriteString("description");
        writer.WriteVariantString("Toggle local dictation");
        writer.WriteDictionaryEntryStart();
        writer.WriteString("preferred_trigger");
        writer.WriteVariantString(PreferredTrigger);
        writer.WriteArrayEnd(properties);
        writer.WriteArrayEnd(shortcuts);
        writer.WriteString(_parentWindow);
        var options = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("handle_token");
        writer.WriteVariantString(bindToken);
        writer.WriteDictionaryEnd(options);

        string returnedRequest = await connection.CallMethodAsync<string>(
            writer.CreateMessage(),
            static (Message message, object? _) => message.GetBodyReader().ReadObjectPathAsString()).ConfigureAwait(false);
        if (returnedRequest != bindRequestPath)
        {
            StatusChanged?.Invoke($"Portal BindShortcuts returned an unexpected request path: {returnedRequest}");
            return;
        }

        // xdg-desktop-portal-kde 1.21 registers the KGlobalAccel component but
        // never answers BindShortcuts, so assign the preferred key directly
        // when the component exists and has no key yet. A key the user already
        // chose in System Settings is left alone.
        if (!_kdeShortcutBound)
        {
            await EnsureKdeShortcutAsync(connection).ConfigureAwait(false);
        }

        try
        {
            var result = await bindResponse.Task.WaitAsync(TimeSpan.FromMinutes(2)).ConfigureAwait(false);
            StatusChanged?.Invoke(result.Response != 0
                ? $"Shortcut binding was refused (response {result.Response})."
                : string.IsNullOrEmpty(result.Trigger)
                    ? "Shortcut bound with no key — use Configure shortcut in the tray menu."
                    : $"Shortcut active: {result.Trigger}");
        }
        catch (TimeoutException)
        {
            if (!_kdeShortcutBound)
            {
                StatusChanged?.Invoke("Shortcut approval timed out — assign a key in System Settings → Shortcuts or via Configure shortcut.");
            }
        }
        catch (Exception ex) when (ex is DBusErrorReplyException or InvalidOperationException)
        {
            if (!_kdeShortcutBound)
            {
                StatusChanged?.Invoke($"Shortcut binding failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// KDE fallback: assigns Ctrl+Alt+Space through KGlobalAccel when the portal
    /// never completes BindShortcuts. Existing user bindings are preserved.
    /// </summary>
    private async Task EnsureKdeShortcutAsync(DBusConnection connection)
    {
        try
        {
            var readWriter = connection.GetMessageWriter();
            readWriter.WriteMethodCallHeader(KdeAccelService, KdeAccelPath, KdeAccelInterface, "shortcut", "as");
            readWriter.WriteArray(ActionId);
            int[] existing = await connection.CallMethodAsync<int[]>(
                readWriter.CreateMessage(),
                static (Message message, object? _) =>
                {
                    var reader = message.GetBodyReader();
                    var array = reader.ReadArrayStart(DBusType.Int32);
                    var keys = new List<int>();
                    while (reader.HasNext(array))
                    {
                        keys.Add(reader.ReadInt32());
                    }

                    reader.SkipTo(array);
                    return keys.ToArray();
                }).ConfigureAwait(false);

            if (existing.Length == 0)
            {
                var writer = connection.GetMessageWriter();
                writer.WriteMethodCallHeader(KdeAccelService, KdeAccelPath, KdeAccelInterface, "setForeignShortcut", "asai");
                writer.WriteArray(ActionId);
                writer.WriteArray(PreferredTriggerKeys);
                await connection.CallMethodAsync(writer.CreateMessage()).ConfigureAwait(false);
                _kdeShortcutBound = true;
                StatusChanged?.Invoke("Shortcut active: Ctrl+Alt+Space (KGlobalAccel).");
                return;
            }

            _kdeShortcutBound = true;
            StatusChanged?.Invoke("Shortcut active (KGlobalAccel).");
        }
        catch (Exception ex) when (ex is DBusErrorReplyException or InvalidOperationException)
        {
            // No KGlobalAccel (non-KDE desktop or not registered): keep waiting
            // for the portal response and report its failure normally.
            Trace.TraceWarning($"KGlobalAccel shortcut fallback failed: {ex.Message}");
        }
    }

    private async Task TryOpenConfigurationAsync()
    {
        if (_connection is null || _sessionHandle is null)
        {
            StatusChanged?.Invoke("Portal session is not ready yet; opening system shortcut settings.");
            OpenShortcutSettingsFallback();
            return;
        }

        try
        {
            await ConfigureShortcutsAsync().ConfigureAwait(false);
            StatusChanged?.Invoke("Shortcut configuration opened.");
        }
        catch (Exception ex) when (ex is DBusErrorReplyException or InvalidOperationException)
        {
            StatusChanged?.Invoke($"Portal shortcut configuration failed ({ex.Message}); opening system shortcut settings.");
            OpenShortcutSettingsFallback();
        }
    }

    /// <summary>
    /// xdg-desktop-portal-kde 1.21 fails ConfigureShortcuts, so open the desktop's
    /// own shortcut settings where the KGlobalAccel component is listed.
    /// </summary>
    private void OpenShortcutSettingsFallback()
    {
        if (!OperatingSystem.IsLinux())
        {
            StatusChanged?.Invoke("Open your system's keyboard shortcut settings and assign Ctrl+Alt+Space.");
            return;
        }

        string[][] candidates =
        [
            ["systemsettings", "kcm_keys"],
            ["kcmshell6", "kcm_keys"],
            ["kcmshell5", "kcm_keys"],
        ];
        foreach (string[] candidate in candidates)
        {
            try
            {
                var startInfo = new ProcessStartInfo(candidate[0]) { UseShellExecute = false };
                startInfo.ArgumentList.Add(candidate[1]);
                using Process? process = Process.Start(startInfo);
                if (process is not null)
                {
                    StatusChanged?.Invoke(
                        $"Opened system shortcut settings; assign Ctrl+Alt+Space to {ShortcutFactory.AppId}.");
                    return;
                }
            }
            catch (Win32Exception ex)
            {
                // Try the next settings tool.
                Trace.TraceWarning($"shortcut settings tool '{candidate[0]}' failed: {ex.Message}");
            }
            catch (InvalidOperationException ex)
            {
                // Try the next settings tool.
                Trace.TraceWarning($"shortcut settings tool '{candidate[0]}' failed: {ex.Message}");
            }
        }

        StatusChanged?.Invoke(
            "Could not open shortcut settings automatically; open System Settings → Shortcuts and assign Ctrl+Alt+Space.");
    }

    private static (uint Response, string Trigger) ReadBindResponse(Message message)
    {
        var reader = message.GetBodyReader();
        uint response = reader.ReadUInt32();
        var results = reader.ReadDictionaryOfStringToVariantValue();
        string trigger = string.Empty;
        if (results.TryGetValue("shortcuts", out VariantValue shortcuts)
            && shortcuts.Type == VariantValueType.Array)
        {
            for (int i = 0; i < shortcuts.Count; i++)
            {
                VariantValue entry = shortcuts.GetItem(i);
                string id = entry.GetItem(0).GetString();
                if (id != ShortcutId)
                {
                    continue;
                }

                Dictionary<string, VariantValue> props = entry.GetItem(1).GetDictionary<string, VariantValue>();
                if (props.TryGetValue("trigger_description", out VariantValue value))
                {
                    trigger = value.GetString();
                }
            }
        }

        return (response, trigger);
    }

    private static async Task RegisterAppIdAsync(DBusConnection connection)
    {
        var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, Path, RegistryInterface, "Register", "sa{sv}");
        writer.WriteString(ShortcutFactory.AppId);
        var options = writer.WriteDictionaryStart();
        writer.WriteDictionaryEnd(options);
        await connection.CallMethodAsync(writer.CreateMessage()).ConfigureAwait(false);
    }

    private void AddSubscription(IDisposable subscription) => _subscriptions.Add(subscription);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (IDisposable subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _connection?.Dispose();
        _connection = null;
    }
}
