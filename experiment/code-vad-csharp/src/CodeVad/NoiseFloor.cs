namespace CodeVad;

internal sealed class CvRise
{
    internal float Llr;
    internal readonly float[] Snr = new float[CvTypes.Bands];
    internal float LevelDb;
    internal float Gap;
}

/// <summary>L3 noise floor and likelihood ratio, ported from l3/noise_floor.c.</summary>
internal sealed class CvNoiseFloor
{
    internal const int MinSubwindows = 8;
    internal const int MinSubframes = 16;

    private const int Warmup = 2;
    private const float NoiseMin = 1e-12f;
    private const float Silent = 1e-11f;
    private const float Voiced = 0.4f;
    private const float VoicedHeadroom = 10.0f;
    private const float StartSpread = 2.0f;
    private const int EvenFrames = 20;
    private const float EvenGap = 0.20f;
    private const float EvenLog = 0.6931f;
    private const float EvenLift = 10.0f;
    private const int Bootstrap = 20;
    private const float Smoothing = 0.5f;
    private const float NoiseKeep = 0.98f;
    private const float MinBias = 1.5f;
    private const float DdKeep = 0.85f;
    private const float XiMin = 0.03f;
    private const float GammaMax = 1000.0f;
    private const float LlrMax = 20.0f;
    private const float SnrMax = 1e4f;
    private const float PresentLlr = 0.5f;

    private readonly float[] _smooth = new float[CvTypes.Bands];
    private readonly float[] _noise = new float[CvTypes.Bands];
    private readonly float[] _clean = new float[CvTypes.Bands];
    private readonly float[,] _minimum = new float[MinSubwindows, CvTypes.Bands];
    private readonly float[] _current = new float[CvTypes.Bands];
    private readonly float[] _mean = new float[CvTypes.Bands];
    private int _unvoiced;
    private int _frames;
    private int _phase;
    private int _slot;
    private int _filled;
    private int _even;
    private float _evenLog;

    internal void Reset()
    {
        Array.Clear(_smooth);
        Array.Clear(_noise);
        Array.Clear(_clean);
        Array.Clear(_minimum);
        Array.Clear(_current);
        Array.Clear(_mean);
        _unvoiced = 0;
        _frames = 0;
        _phase = 0;
        _slot = 0;
        _filled = 0;
        _even = 0;
        _evenLog = 0.0f;
    }

    private float WindowMinimum(int b)
    {
        float m = _current[b];
        for (int i = 0; i < _filled; i++)
        {
            m = _minimum[i, b] < m ? _minimum[i, b] : m;
        }

        return m;
    }

    private float FirstEstimate(int b)
    {
        float quietest = WindowMinimum(b);
        float most;
        if (_unvoiced == 0)
        {
            return quietest / VoicedHeadroom;
        }

        most = StartSpread * quietest;
        return _mean[b] < most ? _mean[b] : most;
    }

    private float UpdateBand(int b, float p, bool starting, bool learn, bool gliding)
    {
        _smooth[b] = (Smoothing * _smooth[b]) + ((1.0f - Smoothing) * p);
        if (_smooth[b] < _current[b])
        {
            _current[b] = _smooth[b];
        }

        if (learn)
        {
            _mean[b] += (p - _mean[b]) / _unvoiced;
        }

        if (starting)
        {
            _noise[b] = FirstEstimate(b);
        }

        if (_noise[b] < NoiseMin)
        {
            _noise[b] = NoiseMin;
        }

        float gamma = p / _noise[b];
        gamma = gamma > GammaMax ? GammaMax : gamma;
        float xi = (DdKeep * _clean[b])
                   + ((1.0f - DdKeep) * (gamma > 1.0f ? gamma - 1.0f : 0.0f));
        xi = xi < XiMin ? XiMin : xi;
        float gain = xi / (1.0f + xi);
        float llr = (gamma * gain) - MathF.Log(1.0f + xi);
        llr = llr > LlrMax ? LlrMax : llr;
        _clean[b] = gamma * gain * gain;

        if (!starting)
        {
            float keep = NoiseKeep
                         + ((1.0f - NoiseKeep) * MathX.Logistic(2.0f * (llr - PresentLlr)));
            if (gliding && p > _noise[b])
            {
                keep = 1.0f;
            }

            _noise[b] = (keep * _noise[b]) + ((1.0f - keep) * p);
            if (_filled == MinSubwindows)
            {
                float low = WindowMinimum(b) * MinBias;
                if (_noise[b] < low)
                {
                    _noise[b] = low;
                }
            }
        }

        return llr;
    }

    private static float RiseEvidence(float g)
    {
        return g > 1.0f ? g - 1.0f - MathF.Log(g) : 0.0f;
    }

    private float Unevenness(ReadOnlySpan<float> band, out float meanLog)
    {
        float each = 0.0f;
        float mean = 0.0f;
        meanLog = 0.0f;
        for (int b = 0; b < CvTypes.Bands; b++)
        {
            float w = (float)(CvFrontend.BandEdge[b + 1] - CvFrontend.BandEdge[b])
                      / (CvFrontend.BandEdge[CvTypes.Bands] - CvFrontend.BandEdge[0]);
            float g = band[b] / _noise[b];
            each += w * RiseEvidence(g);
            mean += w * g;
            meanLog += w * MathF.Log(g + 1e-20f);
        }

        each -= RiseEvidence(mean);
        return each > 0.0f ? each : 0.0f;
    }

    private void FollowEvenRise(float gap, float meanLog)
    {
        if (gap >= EvenGap || meanLog <= EvenLog)
        {
            _even = 0;
            _evenLog = 0.0f;
            return;
        }

        _evenLog += meanLog;
        _even++;
        if (_even < EvenFrames)
        {
            return;
        }

        float lift = MathF.Exp(_evenLog / EvenFrames);
        lift = lift > EvenLift ? EvenLift : lift;
        for (int b = 0; b < CvTypes.Bands; b++)
        {
            _noise[b] *= lift;
        }

        Array.Copy(_smooth, _current, CvTypes.Bands);
        _even = 0;
        _evenLog = 0.0f;
    }

    internal void Update(ReadOnlySpan<float> band, CvPitch pitch, CvRise output)
    {
        float total = 0.0f;
        float meanLog = 0.0f;
        float level = 0.0f;

        output.Llr = 0.0f;
        output.LevelDb = 0.0f;
        output.Gap = 0.0f;
        Array.Clear(output.Snr);

        for (int b = 0; b < CvTypes.Bands; b++)
        {
            total += band[b];
            level += b >= 3 && b < 16 ? band[b] : 0.0f;
        }

        output.LevelDb = MathX.PowerDb(level);
        bool starting = _unvoiced < Bootstrap && _filled < MinSubwindows;
        if (starting && total < Silent)
        {
            Reset();
            return;
        }

        if (_frames < Warmup)
        {
            _frames++;
            return;
        }

        if (_frames == Warmup)
        {
            _frames++;
            Array.Copy(band.ToArray(), _smooth, CvTypes.Bands);
            Array.Copy(band.ToArray(), _current, CvTypes.Bands);
        }

        bool learn = starting && pitch.Voicing < Voiced && pitch.Glide == 0 && pitch.Held == 0;
        _unvoiced += learn ? 1 : 0;

        if (!starting)
        {
            output.Gap = Unevenness(band, out meanLog);
        }

        for (int b = 0; b < CvTypes.Bands; b++)
        {
            float llr = UpdateBand(b, band[b], starting, learn, pitch.Glide != 0);
            if (b >= CvFrontend.LlrBandLo && b < CvFrontend.LlrBandHi)
            {
                output.Llr += llr;
            }

            output.Snr[b] = band[b] / _noise[b];
            float snr = output.Snr[b];
            output.Snr[b] = MathF.Log(1.0f + (snr < SnrMax ? snr : SnrMax));
        }

        output.Llr /= CvFrontend.LlrBandHi - CvFrontend.LlrBandLo;
        if (!starting)
        {
            FollowEvenRise(output.Gap, meanLog);
        }

        _phase++;
        if (_phase == MinSubframes)
        {
            _phase = 0;
            for (int b = 0; b < CvTypes.Bands; b++)
            {
                _minimum[_slot, b] = _current[b];
            }

            Array.Copy(_smooth, _current, CvTypes.Bands);
            _slot = (_slot + 1) % MinSubwindows;
            if (_filled < MinSubwindows)
            {
                _filled++;
            }
        }
    }
}
