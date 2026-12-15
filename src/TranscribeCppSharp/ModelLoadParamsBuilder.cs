namespace TranscribeCppSharp;

using System;
using System.Runtime.InteropServices;
using TranscribeCppSharp.Interop;

/// <summary>
/// Fluent builder for model load parameters.
/// </summary>
public sealed class ModelLoadParamsBuilder : IDisposable
{
    private readonly IntPtr handle;
    private ModelLoadParams @params;
    private bool disposed;

    /// <inheritdoc/>
    public ModelLoadParamsBuilder()
    {
        AbiValidation.ValidateSize<ModelLoadParams>(AbiStruct.AbiModelLoadParams, nameof(ModelLoadParams));
        handle = Marshal.AllocHGlobal(Marshal.SizeOf<ModelLoadParams>());
        NativeMethods.ModelLoadParamsInit(handle);
        @params = Marshal.PtrToStructure<ModelLoadParams>(handle);
    }

    /// <summary>Select the compute backend.</summary>
    public ModelLoadParamsBuilder WithBackend(BackendRequest backend)
    {
        @params.backend = backend;
        return this;
    }

    /// <summary>
    /// Whether to memory-map the model file instead of reading it into memory.
    /// Defaults to <see langword="true"/> in native transcribe.cpp; the
    /// <c>TRANSCRIBE_NO_MMAP</c> environment variable can override it.
    /// </summary>
    public ModelLoadParamsBuilder WithNoMmap(bool noMmap = true)
    {
        @params.noMmap = noMmap;
        return this;
    }

    /// <summary>
    /// Load only the model metadata: the GGUF header (key/values and tensor
    /// infos), with no tensor data, backend or weight memory. Introspection
    /// calls (<see cref="Model.Roles"/>,
    /// <see cref="Model.GetCapabilities"/>, <see cref="Model.GetMetaValue"/>,
    /// <see cref="Model.Supports"/>, <see cref="Model.Tokenize"/> and the
    /// role info queries) answer as after a full load, but every session
    /// creation is refused with <see cref="Status.ErrInvalidArg"/>.
    /// </summary>
    /// <param name="metadataOnly">
    /// Whether to load metadata only; defaults to <see langword="true"/>.
    /// Pass <see langword="false"/> to restore a full load.
    /// </param>
    public ModelLoadParamsBuilder WithMetadataOnly(bool metadataOnly = true)
    {
        @params.metadataOnly = metadataOnly;
        return this;
    }

    /// <summary>
    /// Select an exact compute device (handle from
    /// <see cref="Backends.EnumerateDevices"/>). NULL (default) means
    /// automatic selection. Exact selection never falls back to another
    /// device; a mismatched backend/device pair makes
    /// <see cref="Model.Load"/> throw <see cref="TranscribeException"/>.
    /// Handles are process-local: persist DeviceId, re-enumerate per process.
    /// A device without a handle (IntPtr.Zero, e.g. hand-constructed) is
    /// rejected — pass no device for automatic selection.
    /// </summary>
    public ModelLoadParamsBuilder WithDevice(BackendDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (device.Handle == IntPtr.Zero)
        {
            throw new ArgumentException(
                "The device has no runtime handle (IntPtr.Zero): it was not produced by " +
                $"{nameof(Backends.EnumerateDevices)}(). A zero handle means automatic allocation; omit {nameof(WithDevice)} for that instead.",
                nameof(device));
        }

        @params.device = device.Handle;
        return this;
    }

    internal bool MetadataOnly => @params.metadataOnly;

    /// <summary>Select an exact compute device by its runtime-owned handle.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public ModelLoadParamsBuilder WithDevice(IntPtr deviceHandle)
    {
        @params.device = deviceHandle;
        return this;
    }

    /// <summary>
    /// Removed in transcribe.cpp 0.2: integer GPU indices no longer exist.
    /// Enumerate <see cref="Backends.EnumerateDevices"/> and use
    /// <see cref="WithDevice(BackendDevice)"/> instead (0 is now a
    /// selectable device, no longer the auto sentinel — pass NULL /
    /// do not call WithDevice for automatic selection).
    /// </summary>
    // Kept on purpose as a migration aid: the member is [Obsolete(error: true)]
    // and only throws, so no one can call it. Deleting it would replace a
    // compile-time message that names the replacement with a missing-member error.
    [Obsolete("transcribe.cpp 0.2 removed integer gpu_device indices. Use WithDevice(BackendDevice) from Backends.EnumerateDevices() instead.", error: true)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Major Code Smell",
        "S1133:Deprecated code should be removed",
        Justification = "Migration aid: [Obsolete(error: true)] member that only throws; the message names the replacement API.")]
    public ModelLoadParamsBuilder WithGpuDevice(int device)
    {
        throw new NotSupportedException(
            "transcribe.cpp 0.2 removed integer gpu_device indices. " +
            "Enumerate Backends.EnumerateDevices() and use WithDevice() instead.");
    }

    internal IntPtr Build()
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        Marshal.StructureToPtr(@params, handle, false);
        return handle;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!disposed)
        {
            Marshal.FreeHGlobal(handle);
            disposed = true;
        }
    }
}
