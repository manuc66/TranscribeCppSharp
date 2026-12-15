namespace TranscribeCppSharp.Audio;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Text;

/// <summary>
/// Reads 16 kHz mono f32 PCM out of a 16-bit PCM WAV, straight from the file.
/// </summary>
public sealed class WavPcmSource : PcmSource
{
    private const int BytesPerSample = 2;

    private readonly FileStream stream;
    private readonly int channels;

    private WavPcmSource(FileStream stream, long dataStart, int dataSize, int channels)
    {
        this.stream = stream;
        this.channels = channels;
        DataStart = dataStart;
        DataSize = dataSize;
    }

    private long DataStart { get; }

    private int DataSize { get; }

    /// <inheritdoc />
    public override long LengthSamples => DataSize / (BytesPerSample * channels);

    /// <summary>
    /// Opens <paramref name="path"/>, or returns null when it is not a WAV this
    /// can read directly, so the caller can fall back to ffmpeg.
    /// </summary>
    public static WavPcmSource? TryOpen(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        try
        {
            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
            if (stream.Length < 12)
            {
                return null;
            }

            string riff = ReadFourCC(reader);
            _ = reader.ReadInt32();
            string wave = ReadFourCC(reader);
            if (riff != "RIFF" || wave != "WAVE")
            {
                return null;
            }

            (long dataStart, int dataSize, int channels) = WalkChunks(stream, reader);

            if (channels <= 0)
            {
                return null;
            }

            return new WavPcmSource(stream, dataStart, dataSize, channels);
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or IOException
                                      or UnauthorizedAccessException or NotSupportedException)
        {
            stream.Dispose();
            return null;
        }
        catch (InvalidDataException)
        {
            stream.Dispose();
            throw;
        }
    }

    private static string ReadFourCC(BinaryReader reader)
    {
        Span<byte> four = stackalloc byte[4];
        int read = 0;
        while (read < 4)
        {
            int n = reader.BaseStream.Read(four[read..]);
            if (n == 0)
            {
                throw new EndOfStreamException("truncated RIFF header");
            }

            read += n;
        }

        return Encoding.ASCII.GetString(four);
    }

    private static (long DataStart, int DataSize, int Channels) WalkChunks(Stream stream, BinaryReader reader)
    {
        WavFormat format = default;

        while (stream.Position < stream.Length)
        {
            if (stream.Length - stream.Position < 8)
            {
                break;
            }

            string id = ReadFourCC(reader);
            int size = ReadInt32(reader);
            if (size < 0)
            {
                throw new InvalidDataException($"Negative chunk size for '{id}'");
            }

            if (id == "data")
            {
                return DataChunk(stream, size, format);
            }

            format = ReadFormatChunk(reader, stream, id, size) ?? format;

            if (size % 2 != 0)
            {
                stream.Position++;
            }
        }

        throw new InvalidDataException("WAV file has no data chunk");
    }

    /// <summary>
    /// Reads a "fmt " chunk into the format the next chunks are checked against,
    /// and skips any other chunk. Null when the chunk held no format.
    /// </summary>
    private static WavFormat? ReadFormatChunk(BinaryReader reader, Stream stream, string id, int size)
    {
        if (id == "fmt " && size >= 16)
        {
            int audioFormat = ReadInt16(reader);
            int channels = ReadInt16(reader);
            int sampleRate = ReadInt32(reader);
            _ = ReadInt32(reader);
            _ = ReadInt16(reader);
            int bitsPerSample = ReadInt16(reader);
            Skip(stream, size - 16);
            return new WavFormat(audioFormat, channels, sampleRate, bitsPerSample);
        }

        Skip(stream, size);
        return null;
    }

    /// <summary>
    /// Checks the format the "data" chunk needs and sizes it from what the file
    /// actually holds, not from what the header claims.
    /// </summary>
    private static (long DataStart, int DataSize, int Channels) DataChunk(Stream stream, int size, WavFormat format)
    {
        long start = stream.Position;
        if (format.AudioFormat != 1)
        {
            throw new InvalidDataException($"Unsupported audio format {format.AudioFormat} (expected PCM = 1)");
        }

        if (format.BitsPerSample != 16)
        {
            throw new InvalidDataException($"Expected 16-bit, got {format.BitsPerSample}-bit");
        }

        if (format.SampleRate != 16_000)
        {
            throw new InvalidDataException($"Expected 16kHz, got {format.SampleRate}Hz");
        }

        // The size comes from the header and the file may be shorter: a 44-byte
        // file claiming 2 GB used to size the read buffer from the claim, before
        // the first read failed. The chunk is what the file actually holds.
        long available = Math.Max(0, stream.Length - start);
        return (start, (int)Math.Min(size, available), format.Channels);
    }

    private static int ReadInt32(BinaryReader reader)
    {
        Span<byte> b = stackalloc byte[4];
        reader.BaseStream.ReadExactly(b);
        return BinaryPrimitives.ReadInt32LittleEndian(b);
    }

    private static short ReadInt16(BinaryReader reader)
    {
        Span<byte> b = stackalloc byte[2];
        reader.BaseStream.ReadExactly(b);
        return BinaryPrimitives.ReadInt16LittleEndian(b);
    }

    private static void Skip(Stream stream, long count)
    {
        if (count > 0)
        {
            stream.Position += count;
        }
    }

    /// <inheritdoc />
    public override float[] ReadWindow(long offset, int count)
    {
        long available = LengthSamples - offset;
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
        long available = LengthSamples - offset;
        if (available <= 0 || destination.IsEmpty)
        {
            return 0;
        }

        int toRead = (int)Math.Min((long)destination.Length, available);
        int frameBytes = BytesPerSample * channels;

        // Convert a small fixed-size chunk at a time instead of renting a byte
        // buffer the size of the whole window: a 300 s stereo window is 19 MB of
        // 16-bit samples, which would otherwise allocate on the large object
        // heap alongside the caller's destination span.
        const int ConvertChunkBytes = 64 * 1024;
        int framesPerChunk = Math.Max(1, ConvertChunkBytes / frameBytes);
        int chunkBytes = framesPerChunk * frameBytes;
        var raw = ArrayPool<byte>.Shared.Rent(chunkBytes);
        try
        {
            int written = 0;
            while (written < toRead)
            {
                int frames = Math.Min(framesPerChunk, toRead - written);
                int bytes = frames * frameBytes;
                ReadExactlyAt(
                    stream,
                    DataStart + ((offset + written) * frameBytes),
                    raw.AsSpan(0, bytes));
                PcmConversion.Convert16BitFrames(
                    raw.AsSpan(0, bytes),
                    frames,
                    channels,
                    destination.Slice(written, frames));
                written += frames;
            }

            return toRead;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            stream.Dispose();
        }

        base.Dispose(disposing);
    }

    private readonly record struct WavFormat(int AudioFormat, int Channels, int SampleRate, int BitsPerSample);
}
