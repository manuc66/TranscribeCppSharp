namespace CodeVad;

internal sealed class CvActivity
{
    internal const int AcLow = 0;
    internal const int AcMiddle = 1;
    internal const int AcEvidence = 2;
    internal const int AcTop60 = 3;
    internal const int AcMean120 = 4;
    internal const int AcDrop = 5;
    internal const int AcRise = 6;
    internal const int AcCues = 7;

    internal readonly float[] Active = new float[AcCues];
    internal float Depth;
    internal float DepthSpread;
    internal float Duty;
}

/// <summary>L3 fast activity state, ported from l3/activity.c.</summary>
internal sealed class CvActivityState
{
    private const int AcPast = 20;
    private const float PeakFall = 0.15f;
    private const float SlowFall = 0.05f;
    private const float DropMax = 40.0f;
    private const float DepthMax = 35.0f;
    private const float Slow = 0.01f;
    private const float NearFade = 0.98f;
    private const float PriorDepth = 11.0f;
    private const float PriorDepthVar = 50.0f;
    private const float PriorDuty = 0.6f;

    private readonly float[] _level = new float[AcPast];
    private readonly float[] _evidence = new float[AcPast];
    private float _peak;
    private float _slowPeak;
    private float _depth;
    private float _depthVar;
    private float _duty;
    private float _near;
    private int _head;
    private int _started;

    internal void Reset()
    {
        Array.Clear(_level);
        Array.Clear(_evidence);
        _peak = 0.0f;
        _slowPeak = 0.0f;
        _depth = PriorDepth;
        _depthVar = PriorDepthVar;
        _duty = PriorDuty;
        _near = 0.0f;
        _head = 0;
        _started = 0;
    }

    private static float MeanSnr(ReadOnlySpan<float> snr, int lo, int hi)
    {
        float sum = 0.0f;
        for (int b = lo; b < hi; b++)
        {
            sum += snr[b];
        }

        return sum / (hi - lo);
    }

    private static float Larger(float a, float b)
    {
        return a > b ? a : b;
    }

    internal void Update(float llr, ReadOnlySpan<float> snr, float levelDb, CvActivity output)
    {
        float[] a = output.Active;
        if (_started == 0)
        {
            _started = 1;
            _peak = _slowPeak = levelDb;
            for (int i = 0; i < AcPast; i++)
            {
                _level[i] = levelDb;
            }
        }

        _peak = Larger(levelDb, _peak - PeakFall);
        _slowPeak = Larger(levelDb, _slowPeak - SlowFall);
        _head = (_head + 1) % AcPast;
        _level[_head] = levelDb;
        _evidence[_head] = a[CvActivity.AcEvidence] = MathX.Evidence(llr);

        a[CvActivity.AcLow] = MeanSnr(snr, 1, 5);
        a[CvActivity.AcMiddle] = MeanSnr(snr, 10, 15);
        a[CvActivity.AcTop60] = a[CvActivity.AcMean120] = 0.0f;
        for (int i = 0; i < 12; i++)
        {
            float v = _evidence[(_head + AcPast - i) % AcPast];
            a[CvActivity.AcMean120] += v / 12.0f;
            if (i < 6)
            {
                a[CvActivity.AcTop60] = Larger(a[CvActivity.AcTop60], v);
            }
        }

        a[CvActivity.AcDrop] = Larger(levelDb - _peak, -DropMax);
        float lowest = levelDb;
        for (int i = 0; i < AcPast; i++)
        {
            lowest = _level[i] < lowest ? _level[i] : lowest;
        }

        a[CvActivity.AcRise] = levelDb - lowest;

        float q = MathX.Presence(llr);
        _near = Larger(q, _near * NearFade);
        float d = _slowPeak - levelDb;
        float rate = Slow * _near * (d < DepthMax ? 1.0f : 0.2f);
        float relax = Slow * (1.0f - _near);
        d = d < DepthMax ? d : DepthMax;
        _depth += (rate * (d - _depth)) + (relax * (PriorDepth - _depth));
        _depthVar += (rate * (((d - _depth) * (d - _depth)) - _depthVar))
                     + (relax * (PriorDepthVar - _depthVar));
        _duty += (Slow * _near * (q - _duty)) + (relax * (PriorDuty - _duty));
        output.Depth = _depth;
        output.DepthSpread = 0.5f * MathF.Log(_depthVar + 1.0f);
        output.Duty = _duty;
    }
}
