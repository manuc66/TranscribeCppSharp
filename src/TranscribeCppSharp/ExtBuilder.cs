namespace TranscribeCppSharp;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

/// <summary>
/// Common base for the fluent <c>*ExtBuilder</c> types: owns the native
/// extension buffer, exposes <see cref="ThrowIfDisposed"/> / <see cref="Build"/>
/// / <see cref="Dispose()"/>, and lets each derived builder add its own fields
/// and <c>With*</c> methods.
/// </summary>
/// <typeparam name="TParams">The native extension struct held by the buffer.</typeparam>
public abstract class ExtBuilder<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)] TParams> : IDisposable
    where TParams : struct
{
    private readonly ExtBuffer<TParams> buffer;

    /// <summary>Creates the builder around the given native init function.</summary>
    protected ExtBuilder(
        Action<IntPtr> init,
        Func<TParams, ulong> sizeSelector,
        string builderName)
    {
        buffer = new ExtBuffer<TParams>(init, sizeSelector, builderName);
    }

    /// <summary>The native extension parameters, for the derived builder's <c>With*</c> methods.</summary>
    protected ref TParams Params => ref buffer.Params;

    /// <summary>Throws if the builder has been disposed.</summary>
    protected void ThrowIfDisposed() => buffer.ThrowIfDisposed();

    /// <summary>Builds the native extension pointer (same-assembly builders only).</summary>
    private protected IntPtr Build() => buffer.Build();

    /// <summary>
    /// Releases native resources owned by the derived builder (pointers, etc.).
    /// Called before the buffer itself is disposed.
    /// </summary>
    protected virtual void DisposeNativeResources()
    {
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Releases the native resources this builder owns: the derived builder's
    /// native pointers first, then the buffer itself.
    /// </summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeNativeResources();
            buffer.Dispose();
        }
    }
}
