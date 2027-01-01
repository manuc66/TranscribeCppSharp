namespace CodeVad;

internal static class CvTypes
{
    internal const int SampleRate = 16000;
    internal const int Frame = 160;
    internal const int Win = 512;
    internal const int Bins = (Win / 2) + 1;
    internal const int Bands = 20;

    // CV_BIN(hz) = ((hz * CV_WIN) + CV_SAMPLE_RATE / 2) / CV_SAMPLE_RATE,
    // evaluated at compile time for the frequencies used by the C code.
    internal const int Bin94 = 3;
    internal const int Bin250 = 8;
    internal const int Bin3000 = 96;
    internal const int Bin3500 = 112;
    internal const int Bin4000 = 128;
    internal const int Bin7600 = 243;
}

internal sealed class CvSpectrum
{
    internal readonly float[] Re = new float[CvTypes.Bins];
    internal readonly float[] Im = new float[CvTypes.Bins];
    internal readonly float[] Power = new float[CvTypes.Bins];
    internal readonly float[] Band = new float[CvTypes.Bands];
}

/// <summary>L1 front-end, ported from l1/frontend.c.</summary>
internal sealed class CvFrontend
{
    private const double HpHz = 75.0;
    private const float FloorRel = 1e-4f;

    internal const int LlrBandLo = 1;
    internal const int LlrBandHi = CvTypes.Bands;

    internal static readonly byte[] BandEdge =
    {
        3, 5, 7, 9, 12, 15, 18, 22, 26, 31, 37,
        44, 52, 62, 74, 88, 105, 125, 154, 192, 243,
    };

    internal readonly CvFft Fft = new();
    internal readonly float[] Window = new float[CvTypes.Win];
    internal readonly float[] History = new float[CvTypes.Win];
    internal float Scale;
    internal float B0;
    internal float A1;
    internal float A2;
    internal float Z1;
    internal float Z2;

    internal void Reset()
    {
        const double pi = 3.14159265358979323846;
        double w0 = 2.0 * pi * HpHz / CvTypes.SampleRate;
        double alpha = Math.Sin(w0) * Math.Sqrt(0.5);
        double a0 = 1.0 + alpha;
        double energy = 0.0;

        Array.Clear(Window);
        Array.Clear(History);
        Z1 = 0.0f;
        Z2 = 0.0f;
        Fft.Init();
        for (int i = 0; i < CvTypes.Win; i++)
        {
            double w = 0.5 - (0.5 * Math.Cos(2.0 * pi * i / CvTypes.Win));
            Window[i] = (float)w;
            energy += w * w;
        }

        Scale = (float)(2.0 / (CvTypes.Win * energy));
        B0 = (float)((1.0 + Math.Cos(w0)) / (2.0 * a0));
        A1 = (float)(-2.0 * Math.Cos(w0) / a0);
        A2 = (float)((1.0 - alpha) / a0);
    }

    internal void Run(ReadOnlySpan<short> input, CvSpectrum output)
    {
        Span<float> buf = stackalloc float[CvTypes.Win];
        int newest = CvTypes.Win - CvTypes.Frame;

        Array.Copy(History, CvTypes.Frame, History, 0, CvTypes.Win - CvTypes.Frame);
        for (int i = 0; i < CvTypes.Frame; i++)
        {
            float x = input[i] / 32768.0f;
            float y = (B0 * x) + Z1;
            Z1 = (-2.0f * B0 * x) - (A1 * y) + Z2;
            Z2 = (B0 * x) - (A2 * y);
            History[newest + i] = y;
        }

        if (MathF.Abs(Z1) + MathF.Abs(Z2) < 1e-20f)
        {
            Z1 = Z2 = 0.0f;
        }

        for (int i = 0; i < CvTypes.Win; i++)
        {
            buf[i] = History[i] * Window[i];
        }

        Fft.Real(buf, output.Re, output.Im);
        float floor = 0.0f;
        for (int i = 0; i < CvTypes.Bins; i++)
        {
            output.Power[i] = Scale * ((output.Re[i] * output.Re[i]) + (output.Im[i] * output.Im[i]));
            floor += output.Power[i];
        }

        floor *= FloorRel / CvTypes.Bins;
        for (int i = 0; i < CvTypes.Bins; i++)
        {
            output.Power[i] += floor;
        }

        for (int b = 0; b < CvTypes.Bands; b++)
        {
            float sum = 0.0f;
            for (int i = BandEdge[b]; i < BandEdge[b + 1]; i++)
            {
                sum += output.Power[i];
            }

            output.Band[b] = sum;
        }
    }
}
