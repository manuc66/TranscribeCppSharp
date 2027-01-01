namespace CodeVad;

/// <summary>L0 512-point real FFT, ported from l0/fft.c.</summary>
internal sealed class CvFft
{
    internal const int FftSize = 512;
    internal const int FftBins = (FftSize / 2) + 1;
    internal const int Half = FftSize / 2;

    internal readonly float[] CosT = new float[Half];
    internal readonly float[] SinT = new float[Half];

    internal void Init()
    {
        for (int k = 0; k < Half; k++)
        {
            double a = -2.0 * 3.14159265358979323846 * k / FftSize;
            CosT[k] = (float)Math.Cos(a);
            SinT[k] = (float)Math.Sin(a);
        }
    }

    internal void Real(ReadOnlySpan<float> x, Span<float> re, Span<float> im)
    {
        Span<float> zr = stackalloc float[Half];
        Span<float> zi = stackalloc float[Half];
        int j = 0;

        for (int i = 0; i < Half; i++)
        {
            int bit = Half >> 1;
            zr[j] = x[2 * i];
            zi[j] = x[(2 * i) + 1];
            while ((j & bit) != 0)
            {
                j ^= bit;
                bit >>= 1;
            }

            j |= bit;
        }

        for (int len = 2; len <= Half; len <<= 1)
        {
            int step = FftSize / len;
            for (int i = 0; i < Half; i += len)
            {
                for (int k = 0; k < len / 2; k++)
                {
                    float wr = CosT[k * step];
                    float wi = SinT[k * step];
                    int a = i + k;
                    int b = a + (len / 2);
                    float tr = (zr[b] * wr) - (zi[b] * wi);
                    float ti = (zr[b] * wi) + (zi[b] * wr);
                    zr[b] = zr[a] - tr;
                    zi[b] = zi[a] - ti;
                    zr[a] += tr;
                    zi[a] += ti;
                }
            }
        }

        re[0] = zr[0] + zi[0];
        im[0] = 0.0f;
        re[Half] = zr[0] - zi[0];
        im[Half] = 0.0f;
        for (int k = 1; k < Half; k++)
        {
            float er = 0.5f * (zr[k] + zr[Half - k]);
            float ei = 0.5f * (zi[k] - zi[Half - k]);
            float orr = 0.5f * (zi[k] + zi[Half - k]);
            float oi = -0.5f * (zr[k] - zr[Half - k]);
            re[k] = er + (orr * CosT[k]) - (oi * SinT[k]);
            im[k] = ei + (orr * SinT[k]) + (oi * CosT[k]);
        }
    }
}
