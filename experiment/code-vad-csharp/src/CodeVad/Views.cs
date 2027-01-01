namespace CodeVad;

/// <summary>L3 temporal views of the cues, ported from l3/views.c.</summary>
internal sealed class CvViews
{
    private const int Duplicate = 27;
    private const int RelaxFrom = 31;
    private const float Relax = 0.005f;
    private const uint TMax = 1000000u;

    private readonly float[] _e1 = new float[Model.CvHdCues];
    private readonly float[] _e5 = new float[Model.CvHdCues];
    private readonly float[] _e15 = new float[Model.CvHdCues];
    private readonly float[] _jit = new float[Model.CvHdCues];
    private uint _t;

    private static float Alpha(float a, uint t)
    {
        float r = 1.0f / (float)(t + 1u + Model.CvK0);
        return r > a ? r : a;
    }

    internal void Reset()
    {
        _t = 0;
        for (int i = 0; i < Model.CvHdCues; i++)
        {
            float p = MathX.Bf16(Model.CvPriorRaw[i]);
            _e1[i] = p;
            _e5[i] = p;
            _e15[i] = p;
            _jit[i] = MathX.Bf16(Model.CvPriorJit[i]);
        }
    }

    internal void Update(ReadOnlySpan<float> cue, float presence, Span<float> v)
    {
        float r = Relax * (1.0f - presence);
        float a1 = Alpha(0.09516258f, _t);
        float a5 = Alpha(0.01980133f, _t);
        float a15 = Alpha(0.00664450f, _t);
        int i = 0;

        for (int j = 0; j < Model.CvHdCues + 1; j++)
        {
            if (j == Duplicate)
            {
                continue;
            }

            float x = cue[j];
            _e1[i] += a1 * (x - _e1[i]);
            _e5[i] += a5 * (x - _e5[i]);
            _e15[i] += (a15 * (x - _e15[i]))
                       + ((i >= RelaxFrom ? r : 0.0f) * (MathX.Bf16(Model.CvPriorRaw[i]) - _e15[i]));
            _jit[i] += a5 * (MathF.Abs(x - _e1[i]) - _jit[i]);
            v[i] = x;
            v[i + Model.CvHdCues] = _e1[i];
            v[i + (2 * Model.CvHdCues)] = _e5[i];
            v[i + (3 * Model.CvHdCues)] = _e15[i];
            v[i + (4 * Model.CvHdCues)] = _jit[i];
            i++;
        }

        _t += _t < TMax ? 1u : 0u;
    }
}
