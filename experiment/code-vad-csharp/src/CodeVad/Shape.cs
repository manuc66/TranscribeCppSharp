namespace CodeVad;

internal sealed class CvShape
{
    internal const int Cep = 7;

    internal readonly float[] CepValues = new float[Cep];
    internal float Centroid;
    internal float Speed;
}

/// <summary>L2 spectral envelope, ported from l2/shape.c.</summary>
internal sealed class CvShapeState
{
    private const int CepLag = 3;
    private const float CepFloor = 1e-3f;
    private const float SpeedMax = 4.0f;

    private readonly float[,] _basis = new float[CvShape.Cep, CvTypes.Bands];
    private readonly float[] _logHz = new float[CvTypes.Bins];
    private readonly float[,] _past = new float[CepLag, CvShape.Cep];
    private int _head;
    private int _seen;

    internal void Reset()
    {
        Array.Clear(_past);
        Array.Clear(_logHz);
        _head = 0;
        _seen = 0;
        for (int k = 0; k < CvShape.Cep; k++)
        {
            for (int b = 0; b < CvTypes.Bands; b++)
            {
                _basis[k, b] = 0.31622777f * MathF.Cos(3.14159265f * (k + 1) * (b + 0.5f) / CvTypes.Bands);
            }
        }

        for (int k = 1; k < CvTypes.Bins; k++)
        {
            _logHz[k] = MathF.Log((float)k * CvTypes.SampleRate / CvTypes.Win);
        }
    }

    internal void Run(ReadOnlySpan<float> power, ReadOnlySpan<float> band, CvShape output)
    {
        Span<float> logs = stackalloc float[CvTypes.Bands];
        float floor = 1e-17f;
        float all = 1e-17f;
        float sum = 0.0f;
        float d = 0.0f;

        for (int b = 0; b < CvTypes.Bands; b++)
        {
            floor += CepFloor / CvTypes.Bands * band[b];
        }

        for (int b = 0; b < CvTypes.Bands; b++)
        {
            logs[b] = MathF.Log(band[b] + floor);
        }

        for (int k = 0; k < CvShape.Cep; k++)
        {
            float c = 0.0f;
            for (int b = 0; b < CvTypes.Bands; b++)
            {
                c += logs[b] * _basis[k, b];
            }

            output.CepValues[k] = c;
            float delta = c - _past[_head, k];
            d += delta * delta;
        }

        d = _seen < CepLag ? 0.0f : MathF.Sqrt(d / CvShape.Cep);
        output.Speed = d < SpeedMax ? d : SpeedMax;
        for (int k = 0; k < CvShape.Cep; k++)
        {
            _past[_head, k] = output.CepValues[k];
        }

        _head = (_head + 1) % CepLag;
        _seen += _seen < CepLag ? 1 : 0;

        for (int k = CvTypes.Bin94; k < CvTypes.Bin7600; k++)
        {
            all += power[k];
            sum += power[k] * _logHz[k];
        }

        output.Centroid = sum / all;
    }
}
