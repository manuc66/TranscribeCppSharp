namespace TranscribeCppSharp.Audio;

using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

/// <summary>
/// Conversion of interleaved 16-bit PCM frames into mono float samples,
/// shared by the whole-file WAV reader and the windowed PCM source.
/// </summary>
internal static class PcmConversion
{
    /// <summary>
    /// Converts <paramref name="frames"/> interleaved 16-bit little-endian
    /// frames from <paramref name="source"/> into <paramref name="destination"/>,
    /// downmixing <paramref name="channels"/> channels to their average.
    /// </summary>
    public static void Convert16BitFrames(
        ReadOnlySpan<byte> source,
        int frames,
        int channels,
        Span<float> destination)
    {
        int frameBytes = channels * sizeof(short);
        source = source[..(frames * frameBytes)];
        destination = destination[..frames];

        if (BitConverter.IsLittleEndian)
        {
            ReadOnlySpan<short> samples = MemoryMarshal.Cast<byte, short>(source);
            if (channels == 1)
            {
                for (int i = 0; i < frames; i++)
                {
                    destination[i] = samples[i] / 32768f;
                }

                return;
            }

            for (int i = 0; i < frames; i++)
            {
                int sum = 0;
                int frameOffset = i * channels;
                for (int ch = 0; ch < channels; ch++)
                {
                    sum += samples[frameOffset + ch];
                }

                destination[i] = sum / (float)channels / 32768f;
            }

            return;
        }

        ConvertBigEndian(source, frames, channels, destination);
    }

    private static void ConvertBigEndian(
        ReadOnlySpan<byte> source,
        int frames,
        int channels,
        Span<float> destination)
    {
        int frameBytes = channels * sizeof(short);
        if (channels == 1)
        {
            for (int i = 0; i < frames; i++)
            {
                destination[i] = BinaryPrimitives.ReadInt16LittleEndian(source.Slice(i * 2, 2)) / 32768f;
            }

            return;
        }

        for (int i = 0; i < frames; i++)
        {
            int sum = 0;
            int frameOffset = i * frameBytes;
            for (int ch = 0; ch < channels; ch++)
            {
                sum += BinaryPrimitives.ReadInt16LittleEndian(source.Slice(frameOffset + (ch * 2), 2));
            }

            destination[i] = sum / (float)channels / 32768f;
        }
    }
}
