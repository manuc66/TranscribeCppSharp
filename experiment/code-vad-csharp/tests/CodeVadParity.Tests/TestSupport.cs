using System.Text;
using Xunit;

namespace CodeVadParity.Tests;

internal static class Signal
{
    internal static uint Next(ref uint s)
    {
        s ^= s << 13;
        s ^= s >> 17;
        s ^= s << 5;
        return s;
    }

    internal static short Noise(ref uint s, int amplitude)
    {
        return (short)((int)(Next(ref s) % (uint)(2 * amplitude)) - amplitude);
    }

    internal static float[] RandomFloats(int count, float lo, float hi, uint seed = 123456789u)
    {
        uint s = seed;
        var values = new float[count];
        for (int i = 0; i < count; i++)
        {
            float u = (Next(ref s) & 0xFFFFFF) / (float)0x1000000;
            values[i] = lo + ((hi - lo) * u);
        }

        return values;
    }

    /// <summary>Deterministic 16 kHz mono PCM used by the pipeline tests.</summary>
    internal static short[][] Frames(int count)
    {
        var frames = new short[count][];
        uint rng = 0x1234567u;
        double phase = 0.0;
        for (int f = 0; f < count; f++)
        {
            var frame = new short[160];
            double t = f * 0.010;
            string section = t < 0.25 ? "silence"
                : t < 0.85 ? "noise"
                : t < 2.05 ? "voice"
                : t < 2.85 ? "loudnoise"
                : t < 3.25 ? "silence"
                : t < 3.85 ? "voice2"
                : "edges";
            for (int i = 0; i < frame.Length; i++)
            {
                double value;
                switch (section)
                {
                    case "noise":
                        value = Noise(ref rng, 30);
                        break;
                    case "voice":
                    {
                        double f0 = 145.0 + (8.0 * Math.Sin(2.0 * Math.PI * t));
                        phase += 2.0 * Math.PI * f0 / 16000.0;
                        value = (9000.0 * Math.Sin(phase))
                                + (3500.0 * Math.Sin(2.0 * phase))
                                + (1800.0 * Math.Sin(3.0 * phase))
                                + (700.0 * Math.Sin(5.0 * phase))
                                + Noise(ref rng, 120);
                        break;
                    }

                    case "loudnoise":
                        value = Noise(ref rng, 6000);
                        break;
                    case "silence":
                        value = 0;
                        break;
                    case "voice2":
                    {
                        double f0 = 210.0 - (12.0 * (t - 3.0));
                        phase += 2.0 * Math.PI * f0 / 16000.0;
                        value = (7000.0 * Math.Sin(phase)) + (2500.0 * Math.Sin(2.0 * phase))
                                + Noise(ref rng, 80);
                        break;
                    }

                    default:
                        value = ((f + i) % 3) switch
                        {
                            0 => 32767,
                            1 => -32768,
                            _ => Noise(ref rng, 32768),
                        };
                        break;
                }

                value = Math.Clamp(value, -32768.0, 32767.0);
                frame[i] = (short)value;
            }

            frames[f] = frame;
        }

        return frames;
    }

    internal static short[][] ReadWavFrames(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int pos = 12;
        int dataOffset = -1;
        int dataLength = 0;
        while (pos + 8 <= bytes.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            int size = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "data")
            {
                dataOffset = pos + 8;
                dataLength = Math.Min(size, bytes.Length - dataOffset);
                break;
            }

            pos += 8 + size + (size & 1);
        }

        if (dataOffset < 0)
        {
            throw new InvalidDataException("no data chunk in " + path);
        }

        int sampleCount = dataLength / 2;
        int frameCount = sampleCount / 160;
        var frames = new short[frameCount][];
        for (int f = 0; f < frameCount; f++)
        {
            var frame = new short[160];
            for (int i = 0; i < 160; i++)
            {
                frame[i] = BitConverter.ToInt16(bytes, dataOffset + ((f * 160 + i) * 2));
            }

            frames[f] = frame;
        }

        return frames;
    }
}

internal static class RepoPaths
{
    internal static string? FindTestAudio(string name)
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir, "test-audio", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        return null;
    }
}

internal static class Check
{
    internal static void BitsEqual(float expected, float actual, string what)
    {
        if (BitConverter.SingleToInt32Bits(expected) != BitConverter.SingleToInt32Bits(actual))
        {
            Assert.Fail($"{what}: expected {expected:R} ({BitConverter.SingleToInt32Bits(expected):X8}), got {actual:R} ({BitConverter.SingleToInt32Bits(actual):X8})");
        }
    }

    internal static void Close(float expected, float actual, string what, float tolerance)
    {
        if (float.IsNaN(expected) && float.IsNaN(actual))
        {
            return;
        }

        if (float.IsInfinity(expected) || float.IsInfinity(actual) || MathF.Abs(expected - actual) > tolerance)
        {
            Assert.Fail($"{what}: expected {expected:R}, got {actual:R} (diff {MathF.Abs(expected - actual):E3}, tolerance {tolerance:E3})");
        }
    }

    internal static void ArrayClose(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, string what, float tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Close(expected[i], actual[i], $"{what}[{i}]", tolerance);
        }
    }

    internal static void ArrayBitsEqual(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, string what)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            BitsEqual(expected[i], actual[i], $"{what}[{i}]");
        }
    }
}
