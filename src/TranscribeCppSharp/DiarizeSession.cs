namespace TranscribeCppSharp;

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using TranscribeCppSharp.Interop;

/// <summary>
/// Offline speaker diarization over a whole buffer, for a model that serves
/// <see cref="TranscribeRole.Diarize"/> (e.g. Sortformer).
/// </summary>
/// <remarks>
/// Introduced by upstream transcribe.cpp 0.4: diarization is a role of its own,
/// and models whose product is speaker turns no longer run through the ASR
/// session (<see cref="Model.CreateSession"/> returns
/// <see cref="Status.ErrUnsupportedRole"/> on them). Upstream transcribe.cpp
/// 0.6 adds a push-audio stream (<see cref="BeginStream"/>,
/// <see cref="Feed"/>, <see cref="Flush"/>, <see cref="Reset"/>) for models
/// whose <see cref="DiarizeInfo.SupportsStreaming"/> is true (e.g. Sortformer,
/// Nemotron-3-Diarization).
///
/// Not thread-safe. The session keeps its parent <see cref="Model"/> alive.
/// </remarks>
public sealed class DiarizeSession : IDisposable
{
    // Unread by design: roots the parent Model for the session's lifetime.
    // NOSONAR S4487
    private readonly Model model; // NOSONAR S4487
    private readonly IntPtr handle;
    private readonly AbortSource abort;
    private bool disposed;

    private DiarizeSession(IntPtr handle, Model model)
    {
        this.handle = handle;
        this.model = model;
        abort = new AbortSource((cb, ud) => NativeMethods.DiarizeSetAbortCallback(handle, cb, ud));
    }

    /// <summary>Facts about a loaded diarization model.</summary>
    /// <param name="SampleRate">Expected input sample rate (Hz).</param>
    /// <param name="MaxSpeakers">Highest speaker id the model emits.</param>
    /// <param name="SupportsStreaming">
    /// Whether the model supports <see cref="BeginStream"/>, <see cref="Feed"/>
    /// and <see cref="Flush"/>; false means those calls return
    /// <see cref="Status.ErrNotImplemented"/>.
    /// </param>
    public record DiarizeInfo(int SampleRate, int MaxSpeakers, bool SupportsStreaming = false);

    /// <summary>
    /// Summary of the last run, begin, feed or flush.
    /// </summary>
    /// <param name="ProcessedMs">
    /// Audio covered by final output; the clip length after <see cref="Run"/>
    /// or <see cref="Flush"/>. During a stream, a segment with
    /// <c>End == ProcessedMs</c> is still open.
    /// </param>
    /// <param name="SegmentCount">Number of speaker segments in the result.</param>
    /// <param name="Segments">The speaker segments, grouped by speaker and time-ordered within a speaker.</param>
    public sealed record DiarizeResult(
        long ProcessedMs,
        int SegmentCount,
        IReadOnlyList<SpeakerSegmentResult> Segments);

    internal static DiarizeSession Create(ModelHandle modelHandle, Model model, Action<DiarizeSessionParamsBuilder>? configure)
    {
        using var sessionParams = new DiarizeSessionParamsBuilder();
        configure?.Invoke(sessionParams);

        var outSession = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            var status = NativeMethods.DiarizeSessionInit(modelHandle, sessionParams.Build(), outSession);
            if (status != Status.Ok)
            {
                throw new TranscribeException(status, nameof(NativeMethods.DiarizeSessionInit));
            }

            return new DiarizeSession(Marshal.ReadIntPtr(outSession), model);
        }
        finally
        {
            Marshal.FreeHGlobal(outSession);
        }
    }

    /// <summary>
    /// Diarize a PCM buffer (16 kHz mono f32) and return the speaker segments.
    /// Supports cancellation via <paramref name="ct"/>.
    /// </summary>
    public IReadOnlyList<SpeakerSegmentResult> Run(
        ReadOnlySpan<float> pcm,
        Action<DiarizeParamsBuilder>? configure = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();

        using var runParams = new DiarizeParamsBuilder();
        configure?.Invoke(runParams);

        if (ct.CanBeCanceled)
        {
            abort.UseToken(ct);
            try
            {
                RunNative(pcm, runParams);
            }
            catch (TranscribeException ex) when (ex.StatusCode == Status.ErrAborted)
            {
                throw new OperationCanceledException(ct);
            }
            finally
            {
                abort.Clear();
            }
        }
        else
        {
            RunNative(pcm, runParams);
        }

        return ReadSegments();
    }

    /// <summary>
    /// Start a live push-audio stream. Required before <see cref="Feed"/>.
    /// Ends any previous stream and clears the result; invalid parameters
    /// change nothing. The default preset is the offline one — pass a
    /// low-latency preset (e.g. via <see cref="DiarizeParamsBuilder.WithSortformerExt"/>
    /// or <see cref="DiarizeParamsBuilder.WithNemotron3DiarExt"/>) for live use.
    /// </summary>
    public void BeginStream(Action<DiarizeParamsBuilder>? configure = null)
    {
        ThrowIfDisposed();
        using var runParams = new DiarizeParamsBuilder();
        configure?.Invoke(runParams);
        Check(
            NativeMethods.DiarizeStreamBegin(handle, runParams.Build()),
            nameof(NativeMethods.DiarizeStreamBegin));
    }

    /// <summary>
    /// Append 16 kHz mono f32 PCM to a live stream and return the whole
    /// update: every turn since <see cref="BeginStream"/> and the audio
    /// processed so far. Only open turns (a segment ending at
    /// <see cref="DiarizeResult.ProcessedMs"/>) may still change. Supports
    /// cancellation via <paramref name="ct"/>.
    /// </summary>
    /// <exception cref="TranscribeException">
    /// <see cref="Status.ErrInvalidArg"/> without a live stream; an abort or
    /// processing error ends the stream.
    /// </exception>
    public DiarizeResult Feed(ReadOnlySpan<float> pcm, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        FeedNative(pcm, ct);
        return ReadResult();
    }

    /// <summary>
    /// Process the rest of a live stream, close open turns and end the
    /// stream. The returned segments then equal <see cref="Run"/> on all fed
    /// audio (under 160 samples flushes to none; <see cref="Run"/> rejects
    /// that). Supports cancellation via <paramref name="ct"/>.
    /// </summary>
    /// <exception cref="TranscribeException">
    /// <see cref="Status.ErrInvalidArg"/> without a live stream.
    /// </exception>
    public DiarizeResult Flush(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        RunWithCancellation(
            () => Check(NativeMethods.DiarizeStreamFlush(handle), nameof(NativeMethods.DiarizeStreamFlush)),
            ct);
        return ReadResult();
    }

    /// <summary>
    /// End the live stream, drop pending audio and keep the last result.
    /// No-op with no live stream.
    /// </summary>
    public void Reset()
    {
        ThrowIfDisposed();
        NativeMethods.DiarizeStreamReset(handle);
    }

    /// <summary>
    /// Read the summary and speaker segments of the last run, begin, feed or
    /// flush. Empty before any call and after one that failed past validation.
    /// </summary>
    public DiarizeResult ReadResult()
    {
        ThrowIfDisposed();
        long processedMs = 0;
        int segmentCount = 0;
        var size = (int)NativeMethods.AbiStructSize(AbiStruct.AbiDiarizeResult);
        StackAllocHelper.RunWithBuffer(size, ptr =>
        {
            NativeMethods.DiarizeResultInit(ptr);
            var status = NativeMethods.DiarizeGetResult(handle, ptr);
            if (status != Status.Ok)
            {
                throw new TranscribeException(status, nameof(NativeMethods.DiarizeGetResult));
            }

            var result = Marshal.PtrToStructure<Interop.DiarizeResult>(ptr);
            processedMs = result.processedMs;
            segmentCount = result.nSegments;
        });

        return new DiarizeResult(processedMs, segmentCount, ReadSegments());
    }

    /// <summary>Number of speaker segments in the last result.</summary>
    public int SegmentCount
    {
        get
        {
            ThrowIfDisposed();
            var count = NativeMethods.DiarizeNSegments(handle);
            GC.KeepAlive(this);
            return count;
        }
    }

    /// <summary>Read the speaker segments of the last run, begin, feed or flush.</summary>
    public IReadOnlyList<SpeakerSegmentResult> ReadSegments()
    {
        ThrowIfDisposed();
        var count = NativeMethods.DiarizeNSegments(handle);
        var results = new List<SpeakerSegmentResult>(count);
        if (count == 0)
        {
            return results;
        }

        var size = (int)NativeMethods.AbiStructSize(AbiStruct.AbiSpeakerSegment);
        StackAllocHelper.RunWithBuffer(size, ptr =>
        {
            for (int i = 0; i < count; i++)
            {
                NativeMethods.SpeakerSegmentInit(ptr);
                var status = NativeMethods.DiarizeGetSegment(handle, i, ptr);
                if (status != Status.Ok)
                {
                    throw new TranscribeException(status, nameof(NativeMethods.DiarizeGetSegment));
                }

                var seg = Marshal.PtrToStructure<SpeakerSegment>(ptr);
                results.Add(new SpeakerSegmentResult(
                    Start: TimeSpan.FromMilliseconds(seg.t0Ms),
                    End: TimeSpan.FromMilliseconds(seg.t1Ms),
                    SpeakerId: seg.speakerId,
                    Probability: seg.p));
            }
        });

        return results;
    }

    /// <summary>Timing statistics for the last run, begin, feed or flush, or null when unavailable.</summary>
    public TimingsResult? GetTimings()
    {
        ThrowIfDisposed();
        var timingsSize = (int)NativeMethods.AbiStructSize(AbiStruct.AbiTimings);
        TimingsResult? result = null;
        StackAllocHelper.RunWithBuffer(timingsSize, ptr =>
        {
            NativeMethods.TimingsInit(ptr);
            if (NativeMethods.DiarizeGetTimings(handle, ptr) == Status.Ok)
            {
                var t = Marshal.PtrToStructure<Timings>(ptr);
                result = new TimingsResult(t.loadMs, t.melMs, t.encodeMs, t.decodeMs);
            }
        });
        return result;
    }

    private void RunNative(ReadOnlySpan<float> pcm, DiarizeParamsBuilder runParams)
    {
        var status = NativeMethods.DiarizeRun(handle, pcm, pcm.Length, runParams.Build());
        if (status != Status.Ok)
        {
            throw new TranscribeException(status, nameof(NativeMethods.DiarizeRun));
        }
    }

    private void FeedNative(ReadOnlySpan<float> pcm, CancellationToken ct)
    {
        if (!ct.CanBeCanceled)
        {
            Check(NativeMethods.DiarizeStreamFeed(handle, pcm, pcm.Length), nameof(NativeMethods.DiarizeStreamFeed));
            return;
        }

        abort.UseToken(ct);
        try
        {
            Check(NativeMethods.DiarizeStreamFeed(handle, pcm, pcm.Length), nameof(NativeMethods.DiarizeStreamFeed));
        }
        catch (TranscribeException ex) when (ex.StatusCode == Status.ErrAborted)
        {
            throw new OperationCanceledException(ct);
        }
        finally
        {
            abort.Clear();
        }
    }

    private void RunWithCancellation(Action action, CancellationToken ct)
    {
        if (!ct.CanBeCanceled)
        {
            action();
            return;
        }

        abort.UseToken(ct);
        try
        {
            action();
        }
        catch (TranscribeException ex) when (ex.StatusCode == Status.ErrAborted)
        {
            throw new OperationCanceledException(ct);
        }
        finally
        {
            abort.Clear();
        }
    }

    private static void Check(Status status, string method)
    {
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
            NativeMethods.DiarizeSessionFree(handle);
            disposed = true;
        }
    }
}
