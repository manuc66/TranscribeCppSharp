namespace CodeVad;

internal sealed class CvSpectral
{
    internal float FluxDb;
}

/// <summary>L2 spectral flux, ported from l2/spectral.c.</summary>
internal sealed class CvSpectralState
{
    internal const int SpLo = CvTypes.Bin250;
    internal const int SpHi = CvTypes.Bin3500;
    internal const int SpN = SpHi - SpLo;

    private readonly float[] _db = new float[SpN];
    private int _seen;

    internal void Reset()
    {
        Array.Clear(_db);
        _seen = 0;
    }

    internal void Run(ReadOnlySpan<float> power, CvSpectral output)
    {
        float flux = 0.0f;
        for (int i = 0; i < SpN; i++)
        {
            float db = MathX.PowerDb(power[SpLo + i]);
            flux += _seen != 0 && db > _db[i] ? db - _db[i] : 0.0f;
            _db[i] = db;
        }

        _seen = 1;
        output.FluxDb = flux / SpN;
    }
}
