namespace TranscribeCppSharp;

using System;
using System.Runtime.InteropServices;
using TranscribeCppSharp.Interop;

/// <summary>
/// Fluent builder for end-of-turn run settings
/// (<c>transcribe_turn_params</c>). See <see cref="TurnSession.Run"/>.
/// </summary>
public sealed class TurnParamsBuilder : IDisposable
{
    private readonly IntPtr handle;
    private Interop.TurnParams @params;
    private bool disposed;

    /// <inheritdoc/>
    public TurnParamsBuilder()
    {
        AbiValidation.ValidateSize<Interop.TurnParams>(AbiStruct.AbiTurnParams, nameof(Interop.TurnParams));
        handle = Marshal.AllocHGlobal(Marshal.SizeOf<Interop.TurnParams>());
        NativeMethods.TurnParamsInit(handle);
        @params = Marshal.PtrToStructure<Interop.TurnParams>(handle);
    }

    /// <summary>
    /// Probability at or above which the turn counts as ended. Default: any
    /// negative value uses the model's recommended cut-off
    /// (<see cref="TurnSession.TurnInfo.Threshold"/>); otherwise 0 to 1.
    /// </summary>
    public TurnParamsBuilder WithThreshold(double threshold)
    {
        @params.threshold = threshold;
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
