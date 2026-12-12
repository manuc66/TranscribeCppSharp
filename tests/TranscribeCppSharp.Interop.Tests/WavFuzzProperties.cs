using System.Buffers.Binary;
using System.Text;
using FsCheck;
using FsCheck.Xunit;
using TranscribeCppSharp.Audio;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Structured hostile WAV shapes: not random bytes, but headers that lie about
/// their sizes, chunks in the wrong order, odd and zero lengths, and truncation.
/// </summary>
/// <remarks>
/// The invariant is the one the random-byte test already states: a declared size
/// never makes the reader allocate or read beyond what the file actually holds,
/// and malformed input has a defined outcome. The reader may refuse a file
/// (<see cref="InvalidDataException"/>) or decode the bytes that are really
/// there; it may not fail with an unrelated exception.
/// </remarks>
public class WavFuzzProperties
{
    private const int SampleRate = 16000;

    [Property(MaxTest = 150)]
    public bool HostileWavShapes_StayWithinTheFile(int framesSeed, int channelsSeed, int optionSeed)
    {
        byte[] file = BuildHostileWav(framesSeed, channelsSeed, optionSeed);

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("fuzz.wav", file);

        WavPcmSource? source = null;
        try
        {
            source = WavPcmSource.TryOpen(path);
        }
        catch (InvalidDataException)
        {
            // A header the streaming reader refuses is a valid answer.
        }

        if (source is not null)
        {
            using (source)
            {
                Assert.InRange(source.LengthSamples, 0, (file.Length / 2) + 1);

                try
                {
                    float[] window = source.ReadWindow(0, 128);
                    Assert.InRange(window.Length, 0, source.LengthSamples);
                }
                catch (EndOfStreamException)
                {
                    // The header lied; the clamp is what kept the read bounded.
                }
            }
        }

        try
        {
            float[] pcm = PcmExtensions.ReadWavToPcm(path);
            Assert.InRange(pcm.Length, 0, (file.Length / 2) + 1);
        }
        catch (InvalidDataException)
        {
            // A malformed file is refused, not decoded into nonsense.
        }

        return true;
    }

    [Property(MaxTest = 150)]
    public bool FilesTheStreamingReaderAccepts_AreDecodedByTheWholeFileReader(
        int framesSeed,
        int channelsSeed,
        int optionSeed)
    {
        // The two readers walk the same chunks independently. When the
        // streaming one accepts a file, the whole-file one must accept it too
        // and produce the same number of samples; `null` means "not a WAV read
        // directly" (fall back to ffmpeg), which is not a disagreement.
        byte[] file = BuildHostileWav(framesSeed, channelsSeed, optionSeed);

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("agreement.wav", file);

        WavPcmSource? source;
        try
        {
            source = WavPcmSource.TryOpen(path);
        }
        catch (InvalidDataException)
        {
            return true;
        }

        if (source is null)
        {
            return true;
        }

        using (source)
        {
            float[] pcm = PcmExtensions.ReadWavToPcm(path);
            Assert.Equal(source.LengthSamples, (long)pcm.Length);
        }

        return true;
    }

    // --- builder ------------------------------------------------------------

    /// <summary>
    /// Builds one of seventeen shapes from the seeds. The shape is deliberate;
    /// the seeds only vary the payload size and the truncation point.
    /// </summary>
    private static byte[] BuildHostileWav(int framesSeed, int channelsSeed, int optionSeed)
    {
        int option = (optionSeed & 0x7FFFFFFF) % 17;
        int channels = (channelsSeed & 0x7) + 1; // 1..8
        int effectiveChannels = option switch
        {
            8 => 0,
            9 => 32767,
            _ => channels,
        };

        int frames = 1 + ((framesSeed & 0x3F) % 64);
        int frameBytes = 2 * Math.Max(1, effectiveChannels);
        var data = new byte[frames * frameBytes];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i * 37 + framesSeed);
        }

        int rate = option == 10 ? 44_100 : SampleRate;
        short bits = option == 11 ? (short)8 : (short)16;
        short format = option == 12 ? (short)3 : (short)1;
        int fmtSize = option switch
        {
            3 => 14,
            4 => 18,
            _ => 16,
        };

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        writer.Write("RIFF"u8.ToArray());
        writer.Write(0); // file size: ignored by both readers
        writer.Write("WAVE"u8.ToArray());

        if (option == 5)
        {
            writer.Write(Chunk("JUNK", [1, 2, 3]));
        }

        if (option == 6)
        {
            // data before fmt: the whole-file reader scans for fmt and then has
            // no data left to find, and the streaming reader has no format yet.
            writer.Write(Chunk("data", data));
            writer.Write(FmtChunk(effectiveChannels, rate, bits, format, fmtSize));
            return Truncate(stream.ToArray(), framesSeed);
        }

        writer.Write(FmtChunk(effectiveChannels, rate, bits, format, fmtSize));

        if (option == 13)
        {
            writer.Write(Chunk("JUNK", []));
        }

        if (option == 16)
        {
            // A present but empty data chunk: a valid zero-sample file.
            writer.Write(Chunk("data", []));
        }
        else if (option != 15)
        {
            int? declared = option switch
            {
                1 => data.Length + 1000, // claims more than the file holds
                2 => -1,                 // negative size
                _ => null,
            };
            writer.Write(Chunk("data", data, declared));

            if (option == 14)
            {
                writer.Write(Chunk("data", data));
            }
        }

        writer.Flush();
        return Truncate(stream.ToArray(), option == 7 ? framesSeed : 0);
    }

    private static byte[] Truncate(byte[] file, int seed)
    {
        if (seed == 0 || file.Length <= 1)
        {
            return file;
        }

        int cut = 1 + ((seed & 0x7FFFFFFF) % (file.Length - 1));
        return file[..cut];
    }

    private static byte[] FmtChunk(int channels, int rate, short bits, short format, int size)
    {
        var payload = new byte[size];
        if (size >= 16)
        {
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(0), format);
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(2), (short)channels);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), rate);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8), rate * Math.Max(1, channels) * 2);
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(12), (short)(Math.Max(1, channels) * 2));
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(14), bits);
        }

        return Chunk("fmt ", payload, size);
    }

    private static byte[] Chunk(string id, byte[] payload, int? declaredSize = null)
    {
        bool pad = payload.Length % 2 != 0;
        var chunk = new byte[8 + payload.Length + (pad ? 1 : 0)];
        Encoding.ASCII.GetBytes(id, chunk.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4, 4), declaredSize ?? payload.Length);
        payload.CopyTo(chunk, 8);
        return chunk;
    }
}
