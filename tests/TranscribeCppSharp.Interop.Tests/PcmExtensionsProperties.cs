using System.Buffers.Binary;
using System.Text;
using FsCheck;
using FsCheck.Xunit;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Properties of the WAV reader: the decoded result must match the documented
/// downmix for every supported shape, including the 64 KiB conversion boundary.
/// </summary>
/// <remarks>
/// Spec decisions (2026-12-12, see the local plan): PCM / 16 kHz / 16-bit only;
/// any channel count N >= 1 is accepted and downmixed by arithmetic mean;
/// a truncated data chunk is clamped to the bytes actually present; the fmt
/// chunk must precede data and only the first data chunk is read; a partial
/// frame at the end is ignored.
/// </remarks>
public class PcmExtensionsProperties
{
    private const int SampleRate = 16000;
    private const int BytesPerSample = 2;
    private const int HeaderBytes = 44;

    [Property(MaxTest = 40)]
    public bool Decoding_MatchesTheDocumentedDownmix(int framesSeed, int channelsSeed, int sampleSeed)
    {
        // A zero-frame data chunk is rejected by the reader today; whether it
        // should return an empty array is still an open spec question (plan),
        // so this property starts at one frame rather than freezing either way.
        int frames = 1 + ((framesSeed & 0x7FFFFFFF) % 60_000);
        int channels = 1 + ((channelsSeed & 0x7FFFFFFF) % 8);
        byte[] data = BuildInterleavedData(frames, channels, sampleSeed);

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("property.wav", BuildWav(data, channels));

        float[] pcm = PcmExtensions.ReadWavToPcm(path);

        Assert.Equal(frames, pcm.Length);
        for (int frame = 0; frame < frames; frame++)
        {
            Assert.Equal(Expected(data, frame, channels), pcm[frame], 6);
        }

        return true;
    }

    /// <summary>
    /// The exact 32 768-frame boundaries of the 64 KiB conversion chunk, for
    /// channel counts that make a frame straddle it.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 8)]
    [InlineData(32_767, 1)]
    [InlineData(32_768, 1)]
    [InlineData(32_769, 1)]
    [InlineData(32_768, 2)]
    [InlineData(32_769, 2)]
    [InlineData(65_535, 3)]
    [InlineData(65_536 + 777, 8)]
    public void Decoding_MatchesTheReferenceAcrossTheChunkBoundary(int frames, int channels)
    {
        byte[] data = BuildInterleavedData(frames, channels, seed: 42);

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("boundary.wav", BuildWav(data, channels));

        float[] pcm = PcmExtensions.ReadWavToPcm(path);

        Assert.Equal(frames, pcm.Length);
        for (int frame = 0; frame < frames; frame++)
        {
            Assert.Equal(Expected(data, frame, channels), pcm[frame], 6);
        }
    }

    [Property(MaxTest = 40)]
    public bool TruncatedDataChunk_IsClampedToWhatTheFileHolds(
        int framesSeed,
        int channelsSeed,
        int keepSeed,
        int sampleSeed)
    {
        int frames = 1 + ((framesSeed & 0x7FFFFFFF) % 40_000);
        int channels = 1 + ((channelsSeed & 0x7FFFFFFF) % 8);
        byte[] data = BuildInterleavedData(frames, channels, sampleSeed);
        byte[] full = BuildWav(data, channels);

        int keepBytes = 1 + ((keepSeed & 0x7FFFFFFF) % data.Length);
        byte[] cut = new byte[HeaderBytes + keepBytes];
        Array.Copy(full, cut, cut.Length);

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("truncated.wav", cut);

        float[] pcm = PcmExtensions.ReadWavToPcm(path);

        int expectedFrames = keepBytes / (BytesPerSample * channels);
        Assert.Equal(expectedFrames, pcm.Length);
        for (int frame = 0; frame < expectedFrames; frame++)
        {
            Assert.Equal(Expected(data, frame, channels), pcm[frame], 6);
        }

        return true;
    }

    [Fact]
    public void OddDataChunk_IgnoresThePartialFrame()
    {
        const int frames = 100;
        const int channels = 2;
        byte[] data = BuildInterleavedData(frames, channels, seed: 7);
        byte[] odd = new byte[data.Length + 1];
        data.CopyTo(odd, 0);

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("odd.wav", BuildWav(odd, channels));

        Assert.Equal(frames, PcmExtensions.ReadWavToPcm(path).Length);
    }

    [Fact]
    public void JunkChunkBeforeData_IsSkipped()
    {
        // 3 payload bytes: the odd size requires the WAV pad byte after it.
        byte[] junk = Chunk("JUNK", new byte[] { 1, 2, 3 });
        byte[] data = BuildInterleavedData(20, 1, seed: 9);

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("junk.wav", BuildWav(data, channels: 1, chunkBeforeData: junk));

        Assert.Equal(20, PcmExtensions.ReadWavToPcm(path).Length);
    }

    [Fact]
    public void ZeroSizeChunkBetweenFmtAndData_IsSkipped()
    {
        // A chunk with no payload is valid RIFF. The walker must skip it
        // rather than treat the zero as a negative size or as end of file.
        byte[] data = BuildInterleavedData(6, 1, seed: 15);
        byte[] file = BuildHeaderless(new[]
        {
            FmtChunk(1),
            Chunk("JUNK", []),
            Chunk("data", data),
        });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("zero-size-chunk.wav", file);

        float[] pcm = PcmExtensions.ReadWavToPcm(path);

        Assert.Equal(6, pcm.Length);
        for (int frame = 0; frame < 6; frame++)
        {
            Assert.Equal(Expected(data, frame, 1), pcm[frame], 6);
        }
    }

    [Fact]
    public void FmtChunkWithOddSize_IsAccepted()
    {
        // fmt is normally 16 or 18 bytes; an odd size still carries the RIFF
        // pad byte, and the walker has to skip it to reach data.
        byte[] data = BuildInterleavedData(6, 2, seed: 16);
        byte[] file = BuildHeaderless(new[]
        {
            FmtChunk(2, extra: [0]),
            Chunk("data", data),
        });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("odd-fmt.wav", file);

        float[] pcm = PcmExtensions.ReadWavToPcm(path);

        Assert.Equal(6, pcm.Length);
        for (int frame = 0; frame < 6; frame++)
        {
            Assert.Equal(Expected(data, frame, 2), pcm[frame], 6);
        }
    }

    [Fact]
    public void OnlyTheFirstDataChunk_IsRead()
    {
        const int firstFrames = 10;
        const int secondFrames = 30;
        byte[] first = BuildInterleavedData(firstFrames, 1, seed: 1);
        byte[] second = BuildInterleavedData(secondFrames, 1, seed: 2);

        byte[] head = BuildWav(first, channels: 1);
        byte[] tail = Chunk("data", second);
        byte[] file = new byte[head.Length + tail.Length];
        head.CopyTo(file, 0);
        tail.CopyTo(file, head.Length);

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("two-data-chunks.wav", file);

        float[] pcm = PcmExtensions.ReadWavToPcm(path);

        Assert.Equal(firstFrames, pcm.Length);
        for (int frame = 0; frame < firstFrames; frame++)
        {
            Assert.Equal(Expected(first, frame, 1), pcm[frame], 6);
        }
    }

    [Fact]
    public void FmtAfterData_IsRejected()
    {
        // The reader scans for fmt, then looks for data after it. A stream with
        // data first therefore has no data chunk left to find.
        byte[] data = BuildInterleavedData(10, 1, seed: 3);
        byte[] file = BuildHeaderless(new[] { Chunk("data", data), FmtChunk(1) });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("fmt-after-data.wav", file);

        Assert.Throws<InvalidDataException>(() => PcmExtensions.ReadWavToPcm(path));
    }

    // --- malformed input, the branches the properties above do not reach -----

    [Fact]
    public void MissingFmtChunk_IsRejected()
    {
        byte[] file = BuildHeaderless(new[] { Chunk("data", BuildInterleavedData(4, 1, seed: 11)) });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("no-fmt.wav", file);

        Assert.Throws<InvalidDataException>(() => PcmExtensions.ReadWavToPcm(path));
    }

    [Theory]
    [InlineData("RIFX", "WAVE")]
    [InlineData("RIFF", "WAVX")]
    public void OneWrongRiffMarker_IsRejected(string riff, string wave)
    {
        // Both markers must be checked: accepting the file when only one is
        // wrong used to be reachable by mutating || to &&.
        byte[] file = BuildWav(BuildInterleavedData(4, 1, seed: 12), channels: 1);
        Encoding.ASCII.GetBytes(riff, file.AsSpan(0, 4));
        Encoding.ASCII.GetBytes(wave, file.AsSpan(8, 4));

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("bad-marker.wav", file);

        Assert.Throws<InvalidDataException>(() => PcmExtensions.ReadWavToPcm(path));
    }

    [Fact]
    public void FmtChunkSmallerThan16_IsRejected()
    {
        byte[] file = BuildHeaderless(new[]
        {
            Chunk("fmt ", new byte[14]),
            Chunk("data", new byte[2]),
        });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("short-fmt.wav", file);

        Assert.Throws<InvalidDataException>(() => PcmExtensions.ReadWavToPcm(path));
    }

    [Fact]
    public void FmtChunkLargerThan16_IsAccepted()
    {
        // WAVEFORMATEX (and some PCM encoders) write fmt chunks longer than the
        // 16 bytes this reader needs. The extra bytes are skipped, then the
        // data chunk is still found.
        byte[] data = BuildInterleavedData(12, 2, seed: 13);
        byte[] file = BuildHeaderless(new[] { FmtChunk(2, extra: new byte[2]), Chunk("data", data) });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("long-fmt.wav", file);

        float[] pcm = PcmExtensions.ReadWavToPcm(path);

        Assert.Equal(12, pcm.Length);
        for (int frame = 0; frame < 12; frame++)
        {
            Assert.Equal(Expected(data, frame, 2), pcm[frame], 6);
        }
    }

    [Theory]
    [InlineData(true)]  // before fmt: ReadFmt hits it
    [InlineData(false)] // between fmt and data: FindDataChunk hits it
    public void NegativeChunkSize_IsRejected(bool beforeFmt)
    {
        byte[] lying = DeclaredChunk("JUNK", -1, []);
        byte[] file = beforeFmt
            ? BuildHeaderless(new[] { lying, FmtChunk(1), Chunk("data", new byte[2]) })
            : BuildHeaderless(new[] { FmtChunk(1), lying, Chunk("data", new byte[2]) });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("negative-chunk.wav", file);

        Assert.Throws<InvalidDataException>(() => PcmExtensions.ReadWavToPcm(path));
    }

    [Fact]
    public void JunkChunksBeforeFmt_AreSkipped()
    {
        // A zero-size chunk (valid RIFF) and an odd-size one with its pad byte,
        // both before fmt: the walker has to skip both to reach the format.
        byte[] data = BuildInterleavedData(8, 1, seed: 14);
        byte[] file = BuildHeaderless(new[]
        {
            Chunk("JUNK", []),
            Chunk("LIST", [1, 2, 3]),
            FmtChunk(1),
            Chunk("data", data),
        });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("junk-before-fmt.wav", file);

        float[] pcm = PcmExtensions.ReadWavToPcm(path);

        Assert.Equal(8, pcm.Length);
        for (int frame = 0; frame < 8; frame++)
        {
            Assert.Equal(Expected(data, frame, 1), pcm[frame], 6);
        }
    }

    [Theory]
    [InlineData(true)]  // a lone 4-byte footer before any fmt
    [InlineData(false)] // a lone 4-byte footer after fmt
    public void TruncatedChunkHeader_IsRejected(bool beforeFmt)
    {
        // Too short for id + size: the walker must stop and report the file as
        // missing fmt/data, not read past the end.
        byte[] footer = [1, 2, 3, 4];
        byte[] file = beforeFmt
            ? BuildHeaderless(new[] { footer })
            : BuildHeaderless(new[] { FmtChunk(1), footer });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("short-chunk-header.wav", file);

        Assert.Throws<InvalidDataException>(() => PcmExtensions.ReadWavToPcm(path));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(11)]
    public void FilesShorterThanTheRiffHeader_AreRejected(int length)
    {
        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("short.wav", new byte[length]);

        Assert.Throws<InvalidDataException>(() => PcmExtensions.ReadWavToPcm(path));
    }

    [Fact]
    public void EmptyDataChunk_IsAValidZeroSampleFile()
    {
        // A data chunk of size 0 is present but has no audio. WavPcmSource
        // already returned a valid zero-length source for it; the whole-file
        // reader now agrees instead of calling it "no data chunk".
        byte[] file = BuildHeaderless(new[] { FmtChunk(1), Chunk("data", []) });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("empty-data.wav", file);

        Assert.Empty(PcmExtensions.ReadWavToPcm(path));
    }

    [Fact]
    public void ZeroChannels_IsRejected()
    {
        byte[] file = BuildHeaderless(new[] { FmtChunk(0), Chunk("data", new byte[2]) });

        using var temp = new TempWorkspace();
        string path = temp.WriteBytes("zero-channels.wav", file);

        Assert.Throws<InvalidDataException>(() => PcmExtensions.ReadWavToPcm(path));
    }

    // --- fixtures -----------------------------------------------------------

    private static byte[] BuildInterleavedData(int frames, int channels, int seed)
    {
        var data = new byte[frames * channels * BytesPerSample];
        var random = new Random(seed);

        for (int frame = 0; frame < frames; frame++)
        {
            for (int channel = 0; channel < channels; channel++)
            {
                short sample = (short)random.Next(short.MinValue, short.MaxValue + 1);
                BinaryPrimitives.WriteInt16LittleEndian(
                    data.AsSpan(((frame * channels) + channel) * BytesPerSample, BytesPerSample),
                    sample);
            }
        }

        return data;
    }

    private static float Expected(byte[] data, int frame, int channels)
    {
        int sum = 0;
        for (int channel = 0; channel < channels; channel++)
        {
            int offset = ((frame * channels) + channel) * BytesPerSample;
            sum += BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset, BytesPerSample));
        }

        // Same operation order as PcmExtensions.Convert, so the comparison is
        // exact for the values it can represent and any change in the constants
        // or the channel divisor is caught.
        return sum / (float)channels / 32768f;
    }

    private static byte[] BuildWav(byte[] data, int channels, byte[]? chunkBeforeData = null)
    {
        var chunks = new List<byte[]> { FmtChunk(channels) };
        if (chunkBeforeData is not null)
        {
            chunks.Add(chunkBeforeData);
        }

        chunks.Add(Chunk("data", data));
        return BuildHeaderless(chunks);
    }

    private static byte[] FmtChunk(int channels, byte[]? extra = null)
    {
        var payload = new byte[16 + (extra?.Length ?? 0)];
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(0), 1);          // PCM
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(2), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8), SampleRate * channels * BytesPerSample);
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(12), (short)(channels * BytesPerSample));
        BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(14), 16);        // bits per sample
        extra?.CopyTo(payload, 16);
        return Chunk("fmt ", payload);
    }

    /// <summary>A chunk header whose size field does not describe its payload.</summary>
    private static byte[] DeclaredChunk(string id, int declaredSize, byte[] payload)
    {
        var chunk = new byte[8 + payload.Length];
        Encoding.ASCII.GetBytes(id, chunk.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4, 4), declaredSize);
        payload.CopyTo(chunk, 8);
        return chunk;
    }

    private static byte[] Chunk(string id, byte[] payload)
    {
        bool pad = payload.Length % 2 != 0;
        var chunk = new byte[8 + payload.Length + (pad ? 1 : 0)];
        Encoding.ASCII.GetBytes(id, chunk.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(chunk.AsSpan(4, 4), payload.Length);
        payload.CopyTo(chunk, 8);
        return chunk;
    }

    private static byte[] BuildHeaderless(IEnumerable<byte[]> chunks)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        writer.Write("RIFF"u8.ToArray());
        writer.Write(0); // file size: ignored by the reader
        writer.Write("WAVE"u8.ToArray());

        foreach (byte[] chunk in chunks)
        {
            writer.Write(chunk);
        }

        writer.Flush();
        return stream.ToArray();
    }
}
