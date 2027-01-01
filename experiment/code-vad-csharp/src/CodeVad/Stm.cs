namespace CodeVad;

/// <summary>L2 spectro-temporal modulation, ported from l2/stm.c.</summary>
internal sealed class CvStm
{
    internal const int StmWin = 400;
    internal const int StmNb = 24;
    internal const int StmWsum = 511;
    internal const int StmMaxw = 40;
    internal const int StmNdct = 16;
    internal const int StmK = 28;

    private const float PiF = 3.14159265358979f;
    private const float EpsP = 1e-10f;
    private const float StmRelax = 0.005f;

    private static readonly float[][] PriorErNs =
    {
        new[] { 6.2981e+00f, 2.9812e+00f, 9.7819e-01f },
        new[] { 8.7769e-01f, 6.2800e-01f, 3.0988e-01f },
        new[] { 2.0177e-01f, 1.9612e-01f, 1.4868e-01f },
        new[] { 9.0753e-02f, 1.0017e-01f, 8.8443e-02f },
    };

    private static readonly float[] PriorJ = { 1.6580e+00f, 9.7110e-01f, 1.4536e-02f };
    private const float PriorDm = 1.4394e-02f;
    private const float PriorDv = 6.0833e-02f;

    private static readonly float[][] Bq =
    {
        new[] { 0.030439598485827446f, 0.0f, -0.030439598485827446f, -1.935294270515442f, 0.9391207695007324f },
        new[] { 0.11059324443340302f, 0.0f, -0.11059324443340302f, -1.7229288816452026f, 0.7788135409355164f },
        new[] { 0.22192789614200592f, 0.0f, -0.22192789614200592f, -1.1343802213668823f, 0.5561441779136658f },
    };

    private static readonly float[] ARate = { 0.00995016098022461f, 0.024690091609954834f, 0.04877054691314697f };
    private const float AMean = 0.003992021083831787f;
    private const float ASt = 0.0799555778503418f;
    private const float ASw = 0.03278392553329468f;

    private static readonly int[] ScLo = { 0, 1, 4, 9 };
    private static readonly int[] ScHi = { 0, 3, 8, 15 };

    private readonly float[] _win = new float[StmWin];
    private readonly float[] _w = new float[StmWsum];
    private readonly float[,] _dct = new float[StmNdct, StmNb];
    private readonly short[] _k0 = new short[StmNb];
    private readonly short[] _nk = new short[StmNb];
    private readonly sbyte[] _reg = new sbyte[StmNb];
    private int _started;
    private readonly float[] _buf = new float[StmWin];
    private readonly float[] _mean = new float[StmNb];
    private readonly float[] _l1 = new float[StmNb];
    private readonly float[] _l2 = new float[StmNb];
    private readonly float[,,] _z = new float[StmNdct, 3, 2];
    private readonly float[,] _er = new float[4, 3];
    private readonly float[,] _j = new float[StmNb, 3];
    private float _dm;
    private float _dv;

    private static float Mel(float f)
    {
        return 2595.0f * MathF.Log10(1.0f + (f / 700.0f));
    }

    private static float Imel(float m)
    {
        return 700.0f * (MathF.Pow(10.0f, m / 2595.0f) - 1.0f);
    }

    internal void Reset()
    {
        float m0 = Mel(100.0f);
        float m1 = Mel(7600.0f);
        Span<float> edge = stackalloc float[StmNb + 2];
        int used = 0;

        Array.Clear(_win);
        Array.Clear(_w);
        Array.Clear(_dct);
        Array.Clear(_k0);
        Array.Clear(_nk);
        Array.Clear(_reg);
        Array.Clear(_buf);
        Array.Clear(_mean);
        Array.Clear(_l1);
        Array.Clear(_l2);
        Array.Clear(_z);
        Array.Clear(_j);
        _started = 0;

        for (int n = 0; n < StmWin; n++)
        {
            _win[n] = 0.5f - (0.5f * MathF.Cos(2.0f * PiF * (n + 0.5f) / StmWin));
        }

        for (int b = 0; b < StmNb + 2; b++)
        {
            edge[b] = Imel(m0 + ((m1 - m0) * b / (StmNb + 1)));
        }

        for (int b = 0; b < StmNb; b++)
        {
            float lo = edge[b];
            float c = edge[b + 1];
            float hi = edge[b + 2];
            int k0 = (int)MathF.Ceiling(lo / 31.25f);
            int k1 = (int)MathF.Floor(hi / 31.25f);
            if (k1 - k0 + 1 > StmMaxw)
            {
                k1 = k0 + StmMaxw - 1;
            }

            _k0[b] = (short)k0;
            _nk[b] = (short)(k1 - k0 + 1);
            for (int k = k0; k <= k1; k++)
            {
                float f = k * 31.25f;
                float v = f <= c ? (f - lo) / (c - lo) : (hi - f) / (hi - c);
                _w[used++] = v < 0.0f ? 0.0f : v;
            }

            _reg[b] = (sbyte)(c < 300.0f ? 0 : c <= 3400.0f ? 1 : 2);
        }

        for (int k = 0; k < StmNdct; k++)
        {
            for (int b = 0; b < StmNb; b++)
            {
                _dct[k, b] = MathF.Sqrt((k != 0 ? 2.0f : 1.0f) / StmNb)
                             * MathF.Cos(PiF * k * (b + 0.5f) / StmNb);
            }
        }

        for (int k = 0; k < 4; k++)
        {
            for (int n = 0; n < 3; n++)
            {
                _er[k, n] = PriorErNs[k][n];
            }
        }

        for (int b = 0; b < StmNb; b++)
        {
            for (int n = 0; n < 3; n++)
            {
                _j[b, n] = PriorJ[n];
            }
        }

        _dm = PriorDm;
        _dv = PriorDv;
    }

    internal void Run(CvFft fft, ReadOnlySpan<short> frame, float presence, Span<float> output)
    {
        float relax = StmRelax * (1.0f - presence);
        Span<float> x = stackalloc float[CvFft.FftSize];
        Span<float> re = stackalloc float[CvFft.FftBins];
        Span<float> im = stackalloc float[CvFft.FftBins];
        Span<float> l = stackalloc float[StmNb];
        Span<float> s = stackalloc float[StmNb];
        var ers = new float[4, 3];
        Span<float> pf = stackalloc float[3];
        Span<float> pt = stackalloc float[3];
        Span<float> coh = stackalloc float[3];
        Span<float> ani = stackalloc float[3];
        Span<float> cnt = stackalloc float[3];
        float dnum = 0.0f;
        float dden = 0.0f;
        int o = 0;
        int used = 0;

        Array.Copy(_buf, CvTypes.Frame, _buf, 0, StmWin - CvTypes.Frame);
        for (int n = 0; n < CvTypes.Frame; n++)
        {
            _buf[StmWin - CvTypes.Frame + n] = frame[n] * (1.0f / 32768.0f);
        }

        if (_started == 0)
        {
            for (int n = 0; n < StmWin - CvTypes.Frame; n++)
            {
                _buf[n] = frame[(n + (2 * CvTypes.Frame) - (StmWin - CvTypes.Frame)) % CvTypes.Frame] * (1.0f / 32768.0f);
            }
        }

        for (int n = 0; n < StmWin; n++)
        {
            x[n] = _buf[n] * _win[n];
        }

        for (int n = StmWin; n < CvFft.FftSize; n++)
        {
            x[n] = 0.0f;
        }

        fft.Real(x, re, im);
        for (int b = 0; b < StmNb; b++)
        {
            float e = 0.0f;
            int k0 = _k0[b];
            int nk = _nk[b];
            for (int k = k0; k < k0 + nk; k++)
            {
                e += _w[used++] * ((re[k] * re[k]) + (im[k] * im[k]));
            }

            l[b] = MathF.Log(e + EpsP);
        }

        if (_started == 0)
        {
            for (int b = 0; b < StmNb; b++)
            {
                _mean[b] = l[b];
                _l1[b] = l[b];
                _l2[b] = l[b];
            }
        }

        for (int b = 0; b < StmNb; b++)
        {
            _mean[b] += AMean * (l[b] - _mean[b]);
            s[b] = l[b] - _mean[b];
        }

        for (int k = 0; k < StmNdct; k++)
        {
            float c = 0.0f;
            for (int b = 0; b < StmNb; b++)
            {
                c += _dct[k, b] * s[b];
            }

            int sc = k == 0 ? 0 : k <= 3 ? 1 : k <= 8 ? 2 : 3;
            for (int r = 0; r < 3; r++)
            {
                float[] q = Bq[r];
                float y = (q[0] * c) + _z[k, r, 0];
                _z[k, r, 0] = (q[1] * c) - (q[3] * y) + _z[k, r, 1];
                _z[k, r, 1] = (q[2] * c) - (q[4] * y);
                ers[sc, r] += y * y;
            }
        }

        for (int sc = 0; sc < 4; sc++)
        {
            for (int r = 0; r < 3; r++)
            {
                float e = ers[sc, r] / (ScHi[sc] - ScLo[sc] + 1);
                _er[sc, r] += (ARate[r] * (e - _er[sc, r]))
                              + ((r == 0 ? relax : 0.0f) * (PriorErNs[sc][r] - _er[sc, r]));
                output[o++] = MathF.Log(_er[sc, r] + 1e-4f);
            }
        }

        for (int sc = 0; sc < 4; sc++)
        {
            output[o++] = output[(sc * 3) + 1] - MathF.Log(_er[sc, 0] + _er[sc, 2] + 1e-4f);
        }

        output[o++] = output[(2 * 3) + 1] - output[(3 * 3) + 1];

        for (int b = 1; b < StmNb - 1; b++)
        {
            float gf = l[b + 1] - l[b - 1];
            float gt = l[b] - _l2[b];
            _j[b, 0] += ASt * ((gf * gf) - _j[b, 0]);
            _j[b, 1] += ASt * ((gt * gt) - _j[b, 1]);
            _j[b, 2] += ASt * ((gf * gt) - _j[b, 2]);
            float tr = _j[b, 0] + _j[b, 1] + 1e-3f;
            float dif = _j[b, 0] - _j[b, 1];
            int g = _reg[b];
            pf[g] += _j[b, 0];
            pt[g] += _j[b, 1];
            coh[g] += 2.0f * MathF.Abs(_j[b, 2]) / tr;
            ani[g] += MathF.Sqrt((dif * dif) + (4.0f * _j[b, 2] * _j[b, 2])) / tr;
            cnt[g] += 1.0f;
            if (g == 1)
            {
                dnum += gf * gt;
                dden += 0.5f * ((gf * gf) + (gt * gt));
            }
        }

        float d = dnum / (dden + 1e-3f);
        _dm += ASw * (d - _dm);
        _dv += ASw * ((d * d) - _dv);
        output[o++] = (pf[1] - pt[1]) / (pf[1] + pt[1] + 1e-3f);
        output[o++] = coh[1] / cnt[1];
        output[o++] = ani[1] / cnt[1];
        output[o++] = MathF.Log(((pf[1] + pt[1]) / cnt[1]) + 1e-3f);
        output[o++] = _dv - (_dm * _dm);
        for (int g = 0; g <= 2; g += 2)
        {
            float c = cnt[g] > 0.0f ? cnt[g] : 1.0f;
            output[o++] = (pf[g] - pt[g]) / (pf[g] + pt[g] + 1e-3f);
            output[o++] = ani[g] / c;
            output[o++] = MathF.Log(((pf[g] + pt[g]) / c) + 1e-3f);
        }

        for (int b = 0; b < StmNb; b++)
        {
            _l2[b] = _l1[b];
            _l1[b] = l[b];
        }

        _started = 1;
    }
}
