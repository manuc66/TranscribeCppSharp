using System.Reflection;
using Avalonia.Controls;
using Avalonia.Platform;

namespace TranscribeCppSharp.Dictation.Desktop;

/// <summary>
/// Acquires an XDG portal parent-window identifier for an Avalonia window.
/// </summary>
/// <remarks>
/// On X11 (including XWayland, which Avalonia selects here whenever DISPLAY is
/// set) the portal identifier is <c>x11:&lt;XID&gt;</c> from
/// <see cref="TopLevel.TryGetPlatformHandle"/>. On native Wayland, Avalonia
/// 12.2.2 implements <c>AcquirePortalParentLeaseAsync</c> privately in its
/// Wayland <c>WindowImpl</c> and has no public API yet
/// (AvaloniaUI/Avalonia#23221), so this app bridges it by reflection. Keep the
/// window and the lease alive for as long as the portal session lives.
/// </remarks>
internal static class PortalParentLease
{
    public static async Task<string> AcquireAsync(Window window)
    {
        IPlatformHandle? handle = window.TryGetPlatformHandle();
        if (handle is not null
            && (string.Equals(handle.HandleDescriptor, "x11", StringComparison.OrdinalIgnoreCase)
                || string.Equals(handle.HandleDescriptor, "XID", StringComparison.OrdinalIgnoreCase)))
        {
            return $"x11:{handle.Handle}";
        }

        PropertyInfo? implProperty = typeof(Window).GetProperty(
            "PlatformImpl",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            typeof(IWindowImpl),
            types: [],
            modifiers: null);
        object? impl = implProperty?.GetValue(window)
            ?? throw new InvalidOperationException("Could not read Avalonia Window.PlatformImpl.");

        MethodInfo? method = impl.GetType().GetMethod(
            "AcquirePortalParentLeaseAsync",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (method is null)
        {
            string candidates = string.Join(", ", impl.GetType()
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(m => m.Name.Contains("Lease", StringComparison.OrdinalIgnoreCase)
                    || m.Name.Contains("Portal", StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Name));
            throw new PlatformNotSupportedException(
                $"This Avalonia build ({impl.GetType().FullName}) has no AcquirePortalParentLeaseAsync; "
                + $"portal-related methods: [{candidates}] (handle descriptor: {handle?.HandleDescriptor}).");
        }

        object? pending = method.Invoke(impl, null)
            ?? throw new InvalidOperationException("AcquirePortalParentLeaseAsync returned null.");
        if (pending is not Task task)
        {
            throw new InvalidOperationException("AcquirePortalParentLeaseAsync did not return a Task.");
        }

        await task.ConfigureAwait(true);
        object? lease = task.GetType().GetProperty("Result")?.GetValue(task)
            ?? throw new InvalidOperationException("Portal parent lease is null.");

        return (string?)lease.GetType().GetProperty("Handle")?.GetValue(lease)
            ?? throw new InvalidOperationException("Portal parent lease has no Handle.");
    }
}
