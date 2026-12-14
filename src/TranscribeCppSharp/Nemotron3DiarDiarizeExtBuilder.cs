namespace TranscribeCppSharp;

using System;
using TranscribeCppSharp.Interop;

/// <summary>
/// Fluent builder for the Nemotron-3-Diarization extension parameters
/// (upstream transcribe.cpp 0.6).
/// </summary>
/// <remarks>
/// Nemotron-3-Diarization serves <see cref="TranscribeRole.Diarize"/> and
/// takes this extension on <c>transcribe_diarize_params::family</c> (the
/// DIARIZE_RUN extension slot), for both the offline run and a live stream.
/// Pass it to <see cref="DiarizeParamsBuilder.WithNemotron3DiarExt"/>.
/// </remarks>
public sealed class Nemotron3DiarDiarizeExtBuilder : ExtBuilder<Nemotron3DiarDiarizeExt>
{
    /// <summary>Creates a new builder.</summary>
    public Nemotron3DiarDiarizeExtBuilder()
        : base(
            NativeMethods.Nemotron3DiarDiarizeExtInit,
            static p => p.ext.size,
            nameof(Nemotron3DiarDiarizeExtBuilder))
    {
    }

    /// <summary>Streaming operating point (latency/accuracy trade-off).</summary>
    public Nemotron3DiarDiarizeExtBuilder WithPreset(Nemotron3DiarPreset preset)
    {
        ThrowIfDisposed();
        Params.preset = preset;
        return this;
    }

    internal new IntPtr Build() => base.Build();

    // Dispose is inherited from ExtBuilder<T>.
}
