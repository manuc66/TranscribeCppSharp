namespace CodeVad;

/// <summary>L3 context of the head's stage-1 logit, ported from l3/logit_ctx.c.</summary>
internal sealed class CvLogitContext
{
    internal const int Ring = 25;
    internal const int N = 9;

    private const float A2 = 0.00498752f;
    private const uint TMax = 1000000u;

    private static readonly float[] EmaRates = { 0.09516258f, 0.01980133f, 0.00664450f, 0.00332779f };

    private readonly float[] _e = new float[4];
    private float _p2;
    private float _decay;
    private readonly float[] _mx = new float[Ring];
    private uint _t;
    private uint _pos;

    internal void Reset()
    {
        float z = MathF.Log(Model.CvPrior / (1.0f - Model.CvPrior));
        Array.Clear(_mx);
        _p2 = 0.0f;
        _t = 0;
        _pos = 0;
        for (int i = 0; i < 4; i++)
        {
            _e[i] = z;
        }

        _decay = 1.0f;
    }

    internal void Update(float l, Span<float> output)
    {
        float q = MathF.Exp(-MathF.Abs(l));
        float p = l >= 0.0f ? 1.0f / (1.0f + q) : q / (1.0f + q);
        float r = 1.0f / (float)(_t + 1u + Model.CvK0);
        uint n = _t + 1u < Ring ? _t + 1u : Ring;

        for (uint i = 0; i < 4; i++)
        {
            _e[i] += (r > EmaRates[i] ? r : EmaRates[i]) * (l - _e[i]);
        }

        _p2 = _t != 0 ? _p2 + (A2 * (p - _p2)) : p;
        _decay *= 1.0f - A2;
        if (_decay < 1e-12f)
        {
            _decay = 0.0f;
        }

        float neff = (1.0f - _decay) / A2;
        _mx[_pos] = l;
        _pos = _pos + 1u < Ring ? _pos + 1u : 0u;
        float mx = l;
        float mn = l;
        for (uint i = 0; i < n; i++)
        {
            if (_mx[i] > mx)
            {
                mx = _mx[i];
            }

            if (_mx[i] < mn)
            {
                mn = _mx[i];
            }
        }

        output[0] = l;
        for (int i = 0; i < 4; i++)
        {
            output[1 + i] = _e[i];
        }

        output[5] = ((neff * _p2) + (50.0f * Model.CvPrior)) / (neff + 50.0f);
        output[6] = mx;
        output[7] = mn;
        output[8] = l - _e[2];
        _t += _t < TMax ? 1u : 0u;
    }
}
