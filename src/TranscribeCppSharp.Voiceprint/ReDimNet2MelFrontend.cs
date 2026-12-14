namespace TranscribeCppSharp.Voiceprint;

using System;
using System.Collections.Generic;

/// <summary>FP32 ReDimNet2 waveform frontend reproduced from the official NumPy/PyTorch implementation.</summary>
internal static class ReDimNet2MelFrontend
{
    internal const int SampleRate = 16_000;
    internal const int MelBins = 72;
    internal const int FftLength = 512;
    internal const int FrameLength = 400;
    internal const int FrameStep = 160;
    internal const int TimeAlignment = 4;
    private const double Epsilon = 1e-8;
    private const double LowFrequency = 20;
    private const double HighFrequency = 7600;

    private static readonly float[] Hamming = CreateHammingWindow();
    private static readonly float[,] Filterbank = CreateFilterbank();
    private static readonly int[] BitReversal = CreateBitReversal();
    private static readonly float[][] StageCosines = CreateStageCosines();
    private static readonly float[][] StageSines = CreateStageSines();

    public static float[] ComputeMel(ReadOnlySpan<float> pcm)
    {
        ValidatePcm(pcm);
        float[] preemphasized = Preemphasize(Normalize(pcm));

        int padding = FrameStep / 2;
        int paddedLength = pcm.Length + (2 * padding);
        int frameCount = ((paddedLength - FrameLength) / FrameStep) + 1;
        int alignedFrames = (frameCount / TimeAlignment) * TimeAlignment;
        var melValues = new float[MelBins * frameCount];
        var sums = new double[MelBins];
        var real = new float[FftLength];
        var imaginary = new float[FftLength];

        for (int frame = 0; frame < frameCount; frame++)
        {
            FillFrame(real, imaginary, preemphasized, (frame * FrameStep) - padding);
            AccumulateMelBands(real, imaginary, melValues, sums, frame, frameCount);
        }

        return NormalizeFeatures(melValues, sums, frameCount, alignedFrames);
    }

    private static void ValidatePcm(ReadOnlySpan<float> pcm)
    {
        if (pcm.Length < SampleRate || pcm.Length > 30 * SampleRate)
        {
            throw new ArgumentException("ReDimNet2 requires 1-30 seconds of 16 kHz PCM.", nameof(pcm));
        }

        foreach (float sample in pcm)
        {
            if (!float.IsFinite(sample))
            {
                throw new ArgumentException("PCM contains NaN or infinity.", nameof(pcm));
            }
        }
    }

    private static float[] Normalize(ReadOnlySpan<float> pcm)
    {
        double mean = ComputeMean(pcm);
        double standardDeviation = ComputeStandardDeviation(pcm, mean);
        float normalizedMean = (float)mean;
        float normalizedDenominator = (float)standardDeviation + (float)Epsilon;
        var normalized = new float[pcm.Length];
        for (int i = 0; i < normalized.Length; i++)
        {
            normalized[i] = (pcm[i] - normalizedMean) / normalizedDenominator;
        }

        return normalized;
    }

    private static double ComputeMean(ReadOnlySpan<float> pcm)
    {
        double sum = 0;
        foreach (float sample in pcm)
        {
            sum += sample;
        }

        return sum / pcm.Length;
    }

    private static double ComputeStandardDeviation(ReadOnlySpan<float> pcm, double mean)
    {
        double squaredDeviation = 0;
        foreach (float sample in pcm)
        {
            double deviation = sample - mean;
            squaredDeviation += deviation * deviation;
        }

        return Math.Sqrt(squaredDeviation / pcm.Length);
    }

    private static float[] Preemphasize(float[] normalized)
    {
        var preemphasized = new float[normalized.Length];
        preemphasized[0] = (-0.97f * normalized[1]) + normalized[0];
        for (int i = 1; i < preemphasized.Length; i++)
        {
            preemphasized[i] = (-0.97f * normalized[i - 1]) + normalized[i];
        }

        return preemphasized;
    }

    private static void FillFrame(float[] real, float[] imaginary, float[] preemphasized, int paddedStart)
    {
        Array.Clear(imaginary);
        for (int sample = 0; sample < FftLength; sample++)
        {
            int preemphasizedIndex = paddedStart + sample;
            real[BitReversal[sample]] = IsWithinFrame(sample, preemphasizedIndex, preemphasized.Length)
                ? preemphasized[preemphasizedIndex] * Hamming[sample]
                : 0f;
        }

        Fft(real, imaginary);
    }

    private static bool IsWithinFrame(int sample, int preemphasizedIndex, int preemphasizedLength)
        => sample < FrameLength && preemphasizedIndex >= 0 && preemphasizedIndex < preemphasizedLength;

    private static void AccumulateMelBands(
        float[] real,
        float[] imaginary,
        float[] melValues,
        double[] sums,
        int frame,
        int frameCount)
    {
        for (int mel = 0; mel < MelBins; mel++)
        {
            float energy = AccumulateBandEnergy(real, imaginary, mel);
            energy = Math.Clamp(energy, (float)Epsilon, (float)(1.0 / Epsilon));
            float value = MathF.Log(energy + (float)Epsilon);
            melValues[(mel * frameCount) + frame] = value;
            sums[mel] += value;
        }
    }

    private static float AccumulateBandEnergy(float[] real, float[] imaginary, int mel)
    {
        float energy = 0;
        for (int bin = 1; bin < FftLength / 2; bin++)
        {
            float power = Math.Clamp((real[bin] * real[bin]) + (imaginary[bin] * imaginary[bin]), (float)Epsilon, (float)(1.0 / Epsilon));
            energy += power * Filterbank[bin, mel];
        }

        return energy;
    }

    private static float[] NormalizeFeatures(float[] melValues, double[] sums, int frameCount, int alignedFrames)
    {
        var features = new float[MelBins * alignedFrames];
        for (int mel = 0; mel < MelBins; mel++)
        {
            float channelMean = (float)(sums[mel] / frameCount);
            for (int frame = 0; frame < alignedFrames; frame++)
            {
                features[(mel * alignedFrames) + frame] = melValues[(mel * frameCount) + frame] - channelMean;
            }
        }

        return features;
    }

    private static void Fft(float[] real, float[] imaginary)
    {
        for (int stageIndex = 0; stageIndex < StageCosines.Length; stageIndex++)
        {
            int stageLength = 2 << stageIndex;
            int half = stageLength / 2;
            float[] cosines = StageCosines[stageIndex];
            float[] sines = StageSines[stageIndex];
            for (int block = 0; block < FftLength; block += stageLength)
            {
                for (int offset = 0; offset < half; offset++)
                {
                    int even = block + offset;
                    int odd = even + half;
                    float oddReal = (real[odd] * cosines[offset]) - (imaginary[odd] * sines[offset]);
                    float oddImaginary = (real[odd] * sines[offset]) + (imaginary[odd] * cosines[offset]);
                    real[odd] = real[even] - oddReal;
                    imaginary[odd] = imaginary[even] - oddImaginary;
                    real[even] += oddReal;
                    imaginary[even] += oddImaginary;
                }
            }
        }
    }

    private static float[] CreateHammingWindow()
    {
        var window = new float[FrameLength];
        for (int i = 0; i < window.Length; i++)
        {
            window[i] = (float)(0.54 - (0.46 * Math.Cos((2 * Math.PI * i) / (FrameLength - 1))));
        }

        return window;
    }

    private static float[,] CreateFilterbank()
    {
        var points = new double[MelBins + 2];
        double minimumMel = HzToMel(LowFrequency);
        double maximumMel = HzToMel(HighFrequency);
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = minimumMel + ((maximumMel - minimumMel) * i / (points.Length - 1));
        }

        var filters = new float[FftLength / 2, MelBins];
        for (int bin = 1; bin < FftLength / 2; bin++)
        {
            double frequency = (SampleRate / 2.0 * bin) / ((FftLength / 2) - 1);
            double mel = HzToMel(frequency);
            for (int channel = 0; channel < MelBins; channel++)
            {
                double lower = points[channel];
                double center = points[channel + 1];
                double upper = points[channel + 2];
                filters[bin, channel] = (float)Math.Max(
                    0,
                    Math.Min((mel - lower) / (center - lower), (upper - mel) / (upper - center)));
            }
        }

        return filters;
    }

    private static double HzToMel(double value) => 2595.0 * Math.Log10(1.0 + (value / 700.0));

    private static int[] CreateBitReversal()
    {
        var reversal = new int[FftLength];
        int bits = 0;
        while ((1 << bits) < FftLength)
        {
            bits++;
        }

        for (int i = 0; i < reversal.Length; i++)
        {
            int value = i;
            int reversed = 0;
            for (int bit = 0; bit < bits; bit++)
            {
                reversed = (reversed << 1) | (value & 1);
                value >>= 1;
            }

            reversal[i] = reversed;
        }

        return reversal;
    }

    private static float[][] CreateStageCosines() => CreateStageTrigonometry(cosine: true);

    private static float[][] CreateStageSines() => CreateStageTrigonometry(cosine: false);

    private static float[][] CreateStageTrigonometry(bool cosine)
    {
        var stages = new List<float[]>();
        for (int stageLength = 2; stageLength <= FftLength; stageLength <<= 1)
        {
            var values = new float[stageLength / 2];
            for (int i = 0; i < values.Length; i++)
            {
                double angle = -2 * Math.PI * i / stageLength;
                values[i] = (float)(cosine ? Math.Cos(angle) : Math.Sin(angle));
            }

            stages.Add(values);
        }

        return stages.ToArray();
    }
}
