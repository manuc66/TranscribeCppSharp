namespace TranscribeCppSharp;

using System;
using System.Runtime.InteropServices;
using TranscribeCppSharp.Interop;

/// <summary>
/// Fluent builder for an end-of-turn session's parameters
/// (<c>transcribe_turn_session_params</c>).
/// </summary>
public sealed class TurnSessionParamsBuilder : IDisposable
{
    private readonly IntPtr handle;
    private Interop.TurnSessionParams @params;
    private bool disposed;

    /// <inheritdoc/>
    public TurnSessionParamsBuilder()
    {
        AbiValidation.ValidateSize<Interop.TurnSessionParams>(AbiStruct.AbiTurnSessionParams, nameof(Interop.TurnSessionParams));
        handle = Marshal.AllocHGlobal(Marshal.SizeOf<Interop.TurnSessionParams>());
        NativeMethods.TurnSessionParamsInit(handle);
        @params = Marshal.PtrToStructure<Interop.TurnSessionParams>(handle);
    }

    /// <summary>Number of processing threads. 0 uses the default.</summary>
    public TurnSessionParamsBuilder WithThreads(int nThreads)
    {
        @params.nThreads = nThreads;
        return this;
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
