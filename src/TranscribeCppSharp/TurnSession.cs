namespace TranscribeCppSharp;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using TranscribeCppSharp.Interop;

/// <summary>
/// End-of-turn detection, for a model that serves
/// <see cref="TranscribeRole.Turn"/> (upstream transcribe.cpp 0.5; e.g.
/// Smart Turn v3.2, SAVA). Tells whether the speaker has finished talking:
/// a probability near 0 means they will keep talking, near 1 that the turn
/// has ended. A pause alone is a poor signal; the model listens to how the
/// speaker sounds. This is NOT speaker identification or diarization.
/// </summary>
/// <remarks>
/// Introduced by upstream transcribe.cpp 0.5. Audio must be 16 kHz mono f32.
/// Not thread-safe. The session keeps its parent <see cref="Model"/> alive.
/// Every native <c>transcribe_turn_*</c> entry point is reachable here; the
/// raw generated <c>NativeMethods.Turn*</c> layer remains available.
/// </remarks>
public sealed class TurnSession : IDisposable
{
    // Unread by design: roots the parent Model for the session's lifetime.
    // NOSONAR S4487
    private readonly Model model;
    private readonly IntPtr handle;

    // Rooted for the session lifetime: the native library keeps this pointer.
    // Sonar S1450 would make it a local, which would let it be collected.
    // NOSONAR S1450
    private readonly AbortCallback abortCallback; // NOSONAR S1450
    private Func<bool>? userAbort;
    private CancellationToken cancellation;
    private bool tokenArmed;
    private bool disposed;

    private TurnSession(IntPtr handle, Model model)
    {
        this.handle = handle;
        this.model = model;
        abortCallback = _ => (userAbort?.Invoke() ?? false) || (tokenArmed && cancellation.IsCancellationRequested);
        NativeMethods.TurnSetAbortCallback(handle, abortCallback, IntPtr.Zero);
    }

    /// <summary>Facts about a loaded end-of-turn model.</summary>
    /// <param name="SampleRate">Required input sample rate (Hz; 16000).</param>
    /// <param name="MaxAudioMs">
    /// Longest audio <see cref="Run"/> looks at; longer audio is scored on its
    /// last <c>MaxAudioMs</c>. 0 means no limit.
    /// </param>
    /// <param name="FrameSamples">Samples per frame for streaming; 0 means the model cannot stream.</param>
    /// <param name="HasSpeech">
    /// True if the model also returns a speech probability for each frame
    /// (<see cref="ReadSpeechProbabilities"/> / <see cref="TurnResult.SpeechProbabilities"/>),
    /// so no separate VAD is needed.
    /// </param>
    /// <param name="Threshold">The model's recommended cut-off (the default <c>threshold</c>).</param>
    public record TurnInfo(int SampleRate, int MaxAudioMs, int FrameSamples, bool HasSpeech, double Threshold);

    /// <summary>
    /// Summary of the last run, feed or flush.
    /// </summary>
    /// <param name="P">
    /// After <see cref="Run"/>: probability the turn has ended at the end of the
    /// clip. 0 after feed/flush.
    /// </param>
    /// <param name="Ended">After <see cref="Run"/>: whether <paramref name="P"/> reached the threshold.</param>
    /// <param name="Probabilities">
    /// Per-frame turn probabilities; probability i is for the end of frame
    /// <paramref name="FirstFrame"/> + i. Empty for models that cannot stream.
    /// </param>
    /// <param name="FirstFrame">
    /// Index of the first returned frame, counting from 0. Always 0 after
    /// <see cref="Run"/>; for feed/flush, frames processed before this call.
    /// A frame starts at sample: frame index * <see cref="TurnInfo.FrameSamples"/>.
    /// </param>
    /// <param name="SpeechProbabilities">
    /// Per-frame speech probabilities; empty when <see cref="TurnInfo.HasSpeech"/>
    /// is false. A model may judge speech a fixed number of frames late
    /// (lookahead; SAVA: 3); <see cref="SpeechFirstFrame"/> gives its first frame.
    /// </param>
    /// <param name="SpeechFirstFrame">Index of the first returned speech frame.</param>
    public sealed record TurnResult(
        float P,
        bool Ended,
        IReadOnlyList<float> Probabilities,
        long FirstFrame,
        IReadOnlyList<float> SpeechProbabilities,
        long SpeechFirstFrame);

    internal static TurnSession Create(ModelHandle modelHandle, Model model, Action<TurnSessionParamsBuilder>? configure)
    {
        using var sessionParams = new TurnSessionParamsBuilder();
        configure?.Invoke(sessionParams);

        var outSession = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            var status = NativeMethods.TurnSessionInit(modelHandle, sessionParams.Build(), outSession);
            if (status != Status.Ok)
            {
                throw new TranscribeException(status, nameof(NativeMethods.TurnSessionInit));
            }

            return new TurnSession(Marshal.ReadIntPtr(outSession), model);
        }
        finally
        {
            Marshal.FreeHGlobal(outSession);
        }
    }

    /// <summary>Get what the model needs and supports.</summary>
    /// <exception cref="TranscribeException"><see cref="Status.ErrUnsupportedRole"/> if the model cannot detect turn ends.</exception>
    public TurnInfo GetInfo()
    {
        ThrowIfDisposed();
        var size = (int)NativeMethods.AbiStructSize(AbiStruct.AbiTurnInfo);
        return StackAllocHelper.RunWithBuffer(size, ptr =>
        {
            NativeMethods.TurnInfoInit(ptr);
            var status = NativeMethods.TurnGetInfo(model.Handle, ptr);
            if (status != Status.Ok)
            {
                throw new TranscribeException(status, nameof(NativeMethods.TurnGetInfo));
            }

            var info = Marshal.PtrToStructure<Interop.TurnInfo>(ptr);
            return new TurnInfo(info.sampleRate, info.maxAudioMs, info.frameSamples, info.hasSpeech, info.threshold);
        });
    }

    /// <summary>
    /// Score one clip (16 kHz mono f32): has the turn ended at the end of this
    /// audio? Pass the current turn's audio, from where the speaker started.
    /// Discards any live stream and replaces the last result. Audio longer
    /// than <see cref="TurnInfo.MaxAudioMs"/> is scored on its last
    /// <see cref="TurnInfo.MaxAudioMs"/>. Supports cancellation via
    /// <paramref name="ct"/>. Invalid input leaves the stream and last result
    /// unchanged; an abort or processing error resets the stream and clears
    /// the result.
    /// </summary>
    /// <param name="pcm">PCM samples; must not contain NaN/infinity. Length &gt; 0.</param>
    /// <param name="configure">Set run settings (<c>threshold</c>); null uses the model default.</param>
    /// <param name="ct">Cancellation token; cancellation maps to <see cref="OperationCanceledException"/>.</param>
    public TurnResult Run(
        ReadOnlySpan<float> pcm,
        Action<TurnParamsBuilder>? configure = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfZero(pcm.Length);

        using var runParams = new TurnParamsBuilder();
        configure?.Invoke(runParams);

        if (!ct.CanBeCanceled)
        {
            RunNative(pcm, runParams);
            return ReadResult();
        }

        cancellation = ct;
        tokenArmed = true;
        try
        {
            RunNative(pcm, runParams);
        }
        catch (TranscribeException ex) when (ex.StatusCode == Status.ErrAborted && ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        finally
        {
            tokenArmed = false;
            cancellation = CancellationToken.None;
        }

        return ReadResult();
    }

    /// <summary>
    /// Process incoming audio (16 kHz mono f32, no NaN/infinity), keeping an
    /// incomplete frame for the next call. n may be 0; pcm may be empty then.
    /// Returns per-frame turn probabilities for frames completed during this
    /// call plus speech probabilities for frames the model judged, via
    /// <see cref="ReadResult"/>. The stream continues until <see cref="Reset"/>,
    /// <see cref="Flush"/> or <see cref="Run"/>.
    /// </summary>
    /// <exception cref="TranscribeException"><see cref="Status.ErrNotImplemented"/> if the model cannot stream.</exception>
    public void Feed(ReadOnlySpan<float> pcm)
        => Check(NativeMethods.TurnStreamFeed(handle, pcm, pcm.Length), nameof(NativeMethods.TurnStreamFeed));

    /// <summary>
    /// Feed several streams in one call: when many users talk to one model, it
    /// processes them together, much faster than one feed each. Each session
    /// ends up exactly as after <see cref="Feed"/> on that session; read each
    /// result from its own session. Uses the thread count of
    /// <paramref name="sessions"/>[0] and checks every session's abort
    /// callback. Invalid input leaves every stream and result unchanged; an
    /// abort or processing error resets every listed stream and clears every
    /// result.
    /// </summary>
    /// <param name="sessions">Distinct sessions, all of one model; n &gt;= 1.</param>
    /// <param name="pcm">One PCM buffer per session (no NaN/infinity); may hold extra tail samples.</param>
    /// <param name="nSamples">Sample count per session; 0 with an empty buffer is allowed.</param>
    /// <exception cref="TranscribeException"><see cref="Status.ErrNotImplemented"/> if a model cannot stream.</exception>
    public static void FeedBatch(
        IReadOnlyList<TurnSession> sessions,
        IReadOnlyList<float[]> pcm,
        IReadOnlyList<int> nSamples)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(pcm);
        ArgumentNullException.ThrowIfNull(nSamples);

        int n = ValidateBatch(sessions, pcm, nSamples);
        using var batch = BatchBuffers.Allocate(sessions, pcm, nSamples, n);

        var status = NativeMethods.TurnStreamFeedBatch(batch.Sessions, batch.Pcm, batch.Counts, n);
        if (status != Status.Ok)
        {
            throw new TranscribeException(status, nameof(NativeMethods.TurnStreamFeedBatch));
        }
    }

    private static int ValidateBatch(
        IReadOnlyList<TurnSession> sessions,
        IReadOnlyList<float[]> pcm,
        IReadOnlyList<int> nSamples)
    {
        int n = sessions.Count;
        ArgumentOutOfRangeException.ThrowIfLessThan(n, 1);
        if (pcm.Count != n || nSamples.Count != n)
        {
            throw new ArgumentException("pcm and nSamples must have one entry per session.");
        }

        // Nested loop rather than a HashSet: FeedBatch is meant for a live
        // real-time loop, and a HashSet here would allocate on every call.
        for (int i = 0; i < n; i++)
        {
            TurnSession s = sessions[i] ?? throw new ArgumentNullException(nameof(sessions));
            s.ThrowIfDisposed();
            for (int j = 0; j < i; j++)
            {
                if (ReferenceEquals(sessions[j], s))
                {
                    throw new ArgumentException("sessions must be distinct.", nameof(sessions));
                }
            }
        }

        return n;
    }

    /// <summary>
    /// Pinned managed arrays for <c>transcribe_turn_stream_feed_batch</c>.
    /// Inputs and pointer tables are pinned in place for the synchronous native
    /// call instead of copying every PCM buffer into unmanaged memory on each
    /// feed; the backing arrays are rented from <see cref="ArrayPool{T}"/>.
    /// </summary>
    private sealed class BatchBuffers : IDisposable
    {
        private readonly IntPtr[] sessionPtrs;
        private readonly IntPtr[] pcmPtrs;
        private readonly int[] counts;
        private readonly GCHandle[] pcmHandles;
        private readonly int count;
        private GCHandle sessionsHandle;
        private GCHandle pcmArrayHandle;
        private GCHandle countsHandle;
        private bool disposed;

        private BatchBuffers(
            IntPtr[] sessionPtrs,
            IntPtr[] pcmPtrs,
            int[] counts,
            GCHandle[] pcmHandles,
            int count,
            GCHandle sessionsHandle,
            GCHandle pcmArrayHandle,
            GCHandle countsHandle)
        {
            this.sessionPtrs = sessionPtrs;
            this.pcmPtrs = pcmPtrs;
            this.counts = counts;
            this.pcmHandles = pcmHandles;
            this.count = count;
            this.sessionsHandle = sessionsHandle;
            this.pcmArrayHandle = pcmArrayHandle;
            this.countsHandle = countsHandle;
            Sessions = sessionsHandle.AddrOfPinnedObject();
            Pcm = pcmArrayHandle.AddrOfPinnedObject();
            Counts = countsHandle.AddrOfPinnedObject();
        }

        public IntPtr Sessions { get; }
        public IntPtr Pcm { get; }
        public IntPtr Counts { get; }

        public static BatchBuffers Allocate(
            IReadOnlyList<TurnSession> sessions,
            IReadOnlyList<float[]> pcm,
            IReadOnlyList<int> nSamples,
            int n)
        {
            var sessionPtrs = ArrayPool<IntPtr>.Shared.Rent(n);
            var pcmPtrs = ArrayPool<IntPtr>.Shared.Rent(n);
            var counts = ArrayPool<int>.Shared.Rent(n);
            var pcmHandles = ArrayPool<GCHandle>.Shared.Rent(n);
            Array.Clear(pcmHandles, 0, n);
            GCHandle sessionsHandle = default;
            GCHandle pcmArrayHandle = default;
            GCHandle countsHandle = default;

            try
            {
                for (int i = 0; i < n; i++)
                {
                    sessionPtrs[i] = sessions[i].handle;
                    int sampleCount = nSamples[i];
                    ArgumentOutOfRangeException.ThrowIfNegative(sampleCount);
                    float[] buffer = pcm[i] ?? Array.Empty<float>();
                    if (buffer.Length < sampleCount)
                    {
                        throw new ArgumentException($"pcm[{i}] shorter than nSamples[{i}].", nameof(pcm));
                    }

                    counts[i] = sampleCount;
                    if (sampleCount > 0)
                    {
                        pcmHandles[i] = GCHandle.Alloc(buffer, GCHandleType.Pinned);
                        pcmPtrs[i] = pcmHandles[i].AddrOfPinnedObject();
                    }
                    else
                    {
                        pcmPtrs[i] = IntPtr.Zero;
                    }
                }

                sessionsHandle = GCHandle.Alloc(sessionPtrs, GCHandleType.Pinned);
                pcmArrayHandle = GCHandle.Alloc(pcmPtrs, GCHandleType.Pinned);
                countsHandle = GCHandle.Alloc(counts, GCHandleType.Pinned);
                return new BatchBuffers(
                    sessionPtrs,
                    pcmPtrs,
                    counts,
                    pcmHandles,
                    n,
                    sessionsHandle,
                    pcmArrayHandle,
                    countsHandle);
            }
            catch
            {
                if (sessionsHandle.IsAllocated)
                {
                    sessionsHandle.Free();
                }

                if (pcmArrayHandle.IsAllocated)
                {
                    pcmArrayHandle.Free();
                }

                if (countsHandle.IsAllocated)
                {
                    countsHandle.Free();
                }

                for (int i = 0; i < n; i++)
                {
                    if (pcmHandles[i].IsAllocated)
                    {
                        pcmHandles[i].Free();
                        pcmHandles[i] = default;
                    }
                }

                ArrayPool<IntPtr>.Shared.Return(sessionPtrs);
                ArrayPool<IntPtr>.Shared.Return(pcmPtrs);
                ArrayPool<int>.Shared.Return(counts);
                ArrayPool<GCHandle>.Shared.Return(pcmHandles);
                throw;
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            if (sessionsHandle.IsAllocated)
            {
                sessionsHandle.Free();
                sessionsHandle = default;
            }

            if (pcmArrayHandle.IsAllocated)
            {
                pcmArrayHandle.Free();
                pcmArrayHandle = default;
            }

            if (countsHandle.IsAllocated)
            {
                countsHandle.Free();
                countsHandle = default;
            }

            for (int i = 0; i < count; i++)
            {
                if (pcmHandles[i].IsAllocated)
                {
                    pcmHandles[i].Free();
                    pcmHandles[i] = default;
                }
            }

            ArrayPool<IntPtr>.Shared.Return(sessionPtrs);
            ArrayPool<IntPtr>.Shared.Return(pcmPtrs);
            ArrayPool<int>.Shared.Return(counts);
            ArrayPool<GCHandle>.Shared.Return(pcmHandles);
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// Process leftover audio (zero padding the last frame), then end the
    /// stream. Returns that frame's turn probability (if audio was left over)
    /// and the speech probabilities of every frame not yet judged. The next
    /// feed starts a new stream at frame 0.
    /// </summary>
    public void Flush() => Check(NativeMethods.TurnStreamFlush(handle), nameof(NativeMethods.TurnStreamFlush));

    /// <summary>
    /// Discard the stream and leftover audio without processing them; the next
    /// feed starts at frame 0. Keeps the last result.
    /// </summary>
    public void Reset()
    {
        ThrowIfDisposed();
        NativeMethods.TurnStreamReset(handle);
    }

    /// <summary>Get the summary of the last run, feed or flush. Empty before any processing.</summary>
    public TurnResult ReadResult()
    {
        ThrowIfDisposed();
        var size = (int)NativeMethods.AbiStructSize(AbiStruct.AbiTurnResult);
        TurnResult? result = null;
        StackAllocHelper.RunWithBuffer(size, ptr =>
        {
            NativeMethods.TurnResultInit(ptr);
            var status = NativeMethods.TurnGetResult(handle, ptr);
            if (status != Status.Ok)
            {
                throw new TranscribeException(status, nameof(NativeMethods.TurnGetResult));
            }

            var r = Marshal.PtrToStructure<Interop.TurnResult>(ptr);
            result = new TurnResult(
                r.p,
                r.ended,
                ReadFloats(NativeMethods.TurnProbs(handle), r.nProbs),
                r.firstFrame,
                ReadFloats(NativeMethods.TurnSpeechProbs(handle), r.nSpeechProbs),
                r.speechFirstFrame);
        });

        return result!;
    }

    /// <summary>The last call's <c>n_probs</c> turn probabilities (see <see cref="TurnResult.Probabilities"/>).</summary>
    public IReadOnlyList<float> ReadProbabilities() => ReadResult().Probabilities;

    /// <summary>The last call's <c>n_speech_probs</c> speech probabilities (see <see cref="TurnResult.SpeechProbabilities"/>).</summary>
    public IReadOnlyList<float> ReadSpeechProbabilities() => ReadResult().SpeechProbabilities;

    /// <summary>
    /// Model load and last-call processing times in milliseconds; null when
    /// unavailable. <c>melMs</c> = a separate audio front end (Smart Turn's
    /// log-mel), <c>encodeMs</c> = the model's compute (SAVA: its front end
    /// included; after feed-batch, the time of the batched computes it took
    /// part in), <c>decodeMs</c> = 0. See <see cref="TimingsResult"/>.
    /// </summary>
    public TimingsResult? GetTimings()
    {
        ThrowIfDisposed();
        var timingsSize = (int)NativeMethods.AbiStructSize(AbiStruct.AbiTimings);
        TimingsResult? result = null;
        StackAllocHelper.RunWithBuffer(timingsSize, ptr =>
        {
            NativeMethods.TimingsInit(ptr);
            if (NativeMethods.TurnGetTimings(handle, ptr) == Status.Ok)
            {
                var t = Marshal.PtrToStructure<Timings>(ptr);
                result = new TimingsResult(t.loadMs, t.melMs, t.encodeMs, t.decodeMs);
            }
        });

        return result;
    }

    /// <summary>
    /// Register a custom abort callback checked during run, feed, feed-batch
    /// and flush; return true from <paramref name="callback"/> to stop with
    /// <see cref="Status.ErrAborted"/>. Pass null to clear. Combines with any
    /// <see cref="CancellationToken"/> passed to <see cref="Run"/>. This is
    /// the high-level form of <c>transcribe_turn_set_abort_callback</c>; the
    /// raw generated <c>NativeMethods.TurnSetAbortCallback</c> remains
    /// available.
    /// </summary>
    public void SetAbortCallback(Func<bool>? callback)
    {
        ThrowIfDisposed();
        userAbort = callback;
    }

    private void RunNative(ReadOnlySpan<float> pcm, TurnParamsBuilder runParams)
    {
        var status = NativeMethods.TurnRun(handle, pcm, pcm.Length, runParams.Build());
        if (status != Status.Ok)
        {
            throw new TranscribeException(status, nameof(NativeMethods.TurnRun));
        }
    }

    private static float[] ReadFloats(IntPtr ptr, int count)
    {
        if (count <= 0 || ptr == IntPtr.Zero)
        {
            return Array.Empty<float>();
        }

        var buffer = new float[count];
        Marshal.Copy(ptr, buffer, 0, count);
        return buffer;
    }

    private void Check(Status status, string method)
    {
        ThrowIfDisposed();
        if (status != Status.Ok)
        {
            throw new TranscribeException(status, method);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!disposed)
        {
            NativeMethods.TurnSessionFree(handle);
            disposed = true;
        }
    }
}
