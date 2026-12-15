namespace TranscribeCppSharp;

using System;
using TranscribeCppSharp.Interop;

/// <summary>
/// A compute backend device (CPU, GPU, iGPU).
/// <see cref="Handle"/> is the runtime-owned opaque device handle, valid for
/// the life of the process (do not free). Pass it to
/// <see cref="ModelLoadParamsBuilder.WithDevice(BackendDevice)"/> for exact
/// selection, or persist <see cref="DeviceUuid"/> / <see cref="DeviceId"/>
/// and re-enumerate later.
/// </summary>
public record BackendDevice(
    string Name,
    string Description,
    string Kind,
    string DeviceId,
    ulong MemoryTotal,
    ulong MemoryFree,
    DeviceType DeviceType)
{
    /// <summary>Opaque runtime-owned device handle (IntPtr.Zero = automatic selection).</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public IntPtr Handle { get; init; } = IntPtr.Zero;

    /// <summary>
    /// Device UUID as lower-case 8-4-4-4-12 hex, or null when unknown
    /// (Vulkan and CUDA report one). Not guaranteed unique; to find a saved
    /// device again match <see cref="DeviceUuid"/>, then <see cref="DeviceId"/>,
    /// and compare <see cref="Kind"/>.
    /// </summary>
    public string? DeviceUuid { get; init; }
}
