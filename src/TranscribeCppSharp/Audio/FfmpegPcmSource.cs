namespace TranscribeCppSharp.Audio;

using System;
using System.IO;
using System.Runtime.InteropServices;

/// <summary>
/// Reads 16 kHz mono f32 PCM out of the raw f32 file ffmpeg produced.
/// </summary>
public sealed class FfmpegPcmSource : PcmSource
{
    private const int BytesPerSample = sizeof(float);

    private readonly string tempFile;
    private readonly FileStream stream;
    private readonly long lengthSamples;

    internal FfmpegPcmSource(string tempFile, FileStream stream, long lengthSamples)
    {
        this.tempFile = tempFile;
        this.stream = stream;
        this.lengthSamples = lengthSamples;
    }

    /// <inheritdoc />
    public override long LengthSamples => lengthSamples;

    /// <inheritdoc />
    public override float[] ReadWindow(long offset, int count)
    {
        long available = lengthSamples - offset;
        if (available <= 0 || count <= 0)
        {
            return [];
        }

        int toRead = (int)Math.Min(count, available);
        var pcm = GC.AllocateUninitializedArray<float>(toRead);
        _ = ReadWindow(offset, pcm);
        return pcm;
    }

    /// <inheritdoc />
    public override int ReadWindow(long offset, Span<float> destination)
    {
        long available = lengthSamples - offset;
        if (available <= 0 || destination.IsEmpty)
        {
            return 0;
        }

        int toRead = (int)Math.Min((long)destination.Length, available);
        ReadExactlyAt(stream, offset * BytesPerSample, MemoryMarshal.AsBytes(destination[..toRead]));
        return toRead;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            stream.Dispose();
            StagingFile.Release(tempFile);
        }

        base.Dispose(disposing);
    }
}
