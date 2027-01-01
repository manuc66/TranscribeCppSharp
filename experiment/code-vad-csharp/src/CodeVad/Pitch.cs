namespace CodeVad;

internal sealed class CvPitch
{
    internal float Voicing;
    internal int Glide;
    internal int Held;
    internal int Voiced;
    internal float Misfit;
    internal float MisfitIn;
    internal float Fit;
}

/// <summary>L2 pitch, ported from l2/pitch.c.</summary>
internal sealed class CvPitchState
{
    internal const int LagMin = 38;
    internal const int LagMax = 213;
    internal const int PhaseBins = CvTypes.Bin4000 + 2;

    private const int BinLo = 2;
    private const int BinHi = CvTypes.Bin3000;
    private const int EnvHalf = 8;
    private const float GlideMax = 0.08f;
    private const float GlideVoicing = 0.35f;
    private const float HeldVoicing = 0.5f;
    private const int Harmonics = 8;
    private const float TrackVoicing = 0.4f;
    private const float FitMax = 0.06f;

    private int _prevLag;
    private readonly float[] _re = new float[PhaseBins];
    private readonly float[] _im = new float[PhaseBins];

    internal void Reset()
    {
        _prevLag = 0;
        Array.Clear(_re);
        Array.Clear(_im);
    }

    private static void Whiten(ReadOnlySpan<float> power, Span<float> sym)
    {
        sym.Clear();
        for (int k = BinLo; k < BinHi; k++)
        {
            float env = 0.0f;
            int lo = k > EnvHalf ? k - EnvHalf : 0;
            int hi = k + EnvHalf;
            for (int i = lo; i <= hi; i++)
            {
                env += power[i];
            }

            float v = power[k] / ((env / (hi - lo + 1)) + 1e-20f);
            sym[k] = v;
            sym[CvTypes.Win - k] = v;
        }
    }

    private void Refine(CvSpectrum sp, float f0, CvPitch output)
    {
        const float turn = 6.2831853f;
        float spacing = (float)CvTypes.SampleRate / CvTypes.Win;
        Span<float> f = stackalloc float[Harmonics];
        Span<float> w = stackalloc float[Harmonics];
        float sum = 0.0f;
        float inSum = 0.0f;
        float fit = 0.0f;
        float far = 0.0f;
        float near = 0.0f;
        int fits = 0;

        for (int h = 1; h <= Harmonics; h++)
        {
            w[h - 1] = 0.0f;
            f[h - 1] = 0.0f;
            if (h * f0 >= 4000.0f)
            {
                break;
            }

            int k = (int)((h * f0 / spacing) + 0.5f);
            int i = sp.Power[k - 1] > sp.Power[k] ? k - 1 : k;
            k = sp.Power[k + 1] > sp.Power[i] ? k + 1 : i;
            float env = 0.0f;
            for (i = k > EnvHalf ? k - EnvHalf : 0; i <= k + EnvHalf; i++)
            {
                env += sp.Power[i];
            }

            float cycles = (MathF.Atan2(
                                (sp.Im[k] * _re[k]) - (sp.Re[k] * _im[k]),
                                (sp.Re[k] * _re[k]) + (sp.Im[k] * _im[k])) / turn)
                           - ((float)(k * CvTypes.Frame % CvTypes.Win) / CvTypes.Win);
            cycles -= MathF.Floor(cycles + 0.5f);
            f[h - 1] = (k * spacing + cycles * CvTypes.SampleRate / CvTypes.Frame) / h;
            w[h - 1] = h * h * sp.Power[k] / (env + 1e-20f);
            sum += w[h - 1];
            if (MathF.Abs(f[h - 1] - f0) < FitMax * f0)
            {
                inSum += w[h - 1];
                fit += w[h - 1] * f[h - 1];
                fits++;
            }
        }

        fit = inSum > 0.0f ? fit / inSum : f0;
        for (int h = 0; h < Harmonics; h++)
        {
            float d = w[h] * (f[h] - fit) * (f[h] - fit);
            far += d;
            if (MathF.Abs(f[h] - f0) < FitMax * f0)
            {
                near += d;
            }
        }

        output.Fit = (float)fits / Harmonics;
        output.Misfit = 1731.2f / fit * MathF.Sqrt(far / (sum + 1e-20f));
        output.MisfitIn = 1731.2f / fit * MathF.Sqrt(near / (inSum + 1e-20f));
    }

    internal void Run(CvFft fft, CvSpectrum sp, CvPitch output)
    {
        Span<float> sym = stackalloc float[CvTypes.Win];
        Span<float> r = stackalloc float[CvTypes.Bins];
        Span<float> im = stackalloc float[CvTypes.Bins];
        float best = 0.0f;
        int lag = LagMin;

        output.Voicing = 0.0f;
        output.Glide = 0;
        output.Held = 0;
        output.Voiced = 0;
        output.Misfit = 0.0f;
        output.MisfitIn = 0.0f;
        output.Fit = 0.0f;

        Whiten(sp.Power, sym);
        fft.Real(sym, r, im);

        for (int i = LagMin; i <= LagMax; i++)
        {
            if (r[i] >= r[i - 1] && r[i] >= r[i + 1])
            {
                float c = r[i] / ((2.0f / 3.0f) + (fft.CosT[i] / 3.0f));
                if (c > best)
                {
                    best = c;
                    lag = i;
                }
            }
        }

        best = r[0] > 0.0f ? best / r[0] : 0.0f;
        output.Voicing = best > 1.0f ? 1.0f : best;

        int step = Math.Abs(lag - _prevLag);
        output.Glide = step >= 1 && (float)step <= GlideMax * lag && output.Voicing > GlideVoicing ? 1 : 0;
        output.Held = step <= 1 && output.Voicing > HeldVoicing ? 1 : 0;
        _prevLag = lag;

        output.Voiced = output.Voicing > TrackVoicing ? 1 : 0;
        if (output.Voiced != 0)
        {
            Refine(sp, (float)CvTypes.SampleRate / lag, output);
        }

        Array.Copy(sp.Re, _re, PhaseBins);
        Array.Copy(sp.Im, _im, PhaseBins);
    }
}
