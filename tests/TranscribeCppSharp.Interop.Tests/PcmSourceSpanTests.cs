using TranscribeCppSharp.Audio;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Tests for reading PCM into a caller-provided span, which lets a long run
/// reuse one window-sized buffer instead of allocating a fresh float[] per
/// window. The WAV source converts the file in 64 KiB chunks straight into
/// that destination, so the chunk boundary, clamping and untouched tail are
/// the cases worth pinning.
/// </summary>
[Collection(nameof(PcmSourceSpanTests))]
public class PcmSourceSpanTests
{
    [Fact]
    public void ReadWindow_IntoReusedSpan_MatchesTheArrayOverloadAcrossChunkBoundaries()
    {
        // 40,000 mono frames = 80 KB of 16-bit data, so the source converts
        // across two 64 KiB chunks rather than a single read.
        const int frames = 40_000;
        var samples = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            samples[i] = ((i % 401) - 200) / 401f;
        }

        using var temp = new TempWorkspace();
        string path = temp.WriteWav("span.wav", samples);
        using WavPcmSource source = WavPcmSource.TryOpen(path)!;

        float[] expected = source.ReadWindow(0, frames);
        var destination = new float[frames + 64];
        Array.Fill(destination, -123.5f);

        int read = source.ReadWindow(0, destination);

        Assert.Equal(frames, read);
        for (int i = 0; i < frames; i++)
        {
            Assert.Equal(expected[i], destination[i], 6);
        }

        // Only the returned count may be written; the rest of the caller's
        // buffer belongs to the caller.
        Assert.Equal(-123.5f, destination[frames]);

        // An offset window into the same reused buffer matches the slice.
        int sliceRead = source.ReadWindow(1234, destination.AsSpan(0, 500));
        Assert.Equal(500, sliceRead);
        for (int i = 0; i < 500; i++)
        {
            Assert.Equal(expected[1234 + i], destination[i], 6);
        }

        // Clamps at the end and leaves the rest of the span untouched.
        Array.Fill(destination, 77f);
        int tailRead = source.ReadWindow(frames - 50, destination.AsSpan(0, 500));
        Assert.Equal(50, tailRead);
        for (int i = 0; i < 50; i++)
        {
            Assert.Equal(expected[frames - 50 + i], destination[i], 6);
        }

        Assert.Equal(77f, destination[50]);
        Assert.Equal(0, source.ReadWindow(0, Span<float>.Empty));
        Assert.Equal(0, source.ReadWindow(frames, destination.AsSpan(0, 10)));
    }

    [Fact]
    public void ReadWindow_IntoReusedSpan_AllocatesNoWindowSizedBufferPerRead()
    {
        // At 40,000 frames the old array reader allocated the result float[]
        // plus the whole raw byte[] on every call (~240 KB together). The span
        // path rents only the warmed 64 KiB conversion chunk, so after warm-up
        // a repeated read into the same destination allocates nothing.
        const int frames = 40_000;
        using var temp = new TempWorkspace();
        string path = temp.WriteWav("alloc.wav", new float[frames]);
        using WavPcmSource source = WavPcmSource.TryOpen(path)!;
        var destination = new float[frames];

        // Warm up ArrayPool's bucket before measuring.
        Assert.Equal(frames, source.ReadWindow(0, destination));

        const int Iterations = 20;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < Iterations; i++)
        {
            Assert.Equal(frames, source.ReadWindow(0, destination));
        }

        long perRead = (GC.GetTotalAllocatedBytes(precise: true) - before) / Iterations;
        Assert.True(
            perRead < 4096,
            $"reading {frames} samples into a caller span allocated {perRead} bytes per read");
    }

    [CollectionDefinition(nameof(PcmSourceSpanTests), DisableParallelization = true)]
    public class PcmSourceSpanTestGroup
    {
    }
}
