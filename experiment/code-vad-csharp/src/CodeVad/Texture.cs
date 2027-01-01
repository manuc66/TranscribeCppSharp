namespace CodeVad;

/// <summary>L3 texture statistics, ported from l3/texture.c.</summary>
internal sealed class CvTexture
{
    internal const int TxMisfit = 0;
    internal const int TxMisfitIn = 1;
    internal const int TxFit = 2;
    internal const int TxSpeed = 3;
    internal const int TxTracks = 4;
    internal const int TxSignals = CvShape.Cep + 3;

    private const float Fast = 0.05f;
    private const float Slow = 0.012f;
    private const float Relax = 0.005f;
    private const float Forget = 0.003f;
    private const float FluxMax = 6.0f;
    private const float PriorFast = 5.0f;
    private const float PriorSlow = 20.0f;
    private const float HeardMax = 1000.0f;

    private static readonly float[] TrackPrior = { 28.0f, 17.0f, 0.88f, 1.4f };
    private static readonly float[] TrackMax = { 80.0f, 40.0f, 1.0f, 4.0f };
    private static readonly float[] MeanPrior = { 2.8f, -0.3f, 0.2f, -0.8f, -0.4f, -0.3f, 0.0f, 6.6f, 0.45f, 2.6f };
    private static readonly float[] VarPrior = { 8.5f, 4.5f, 2.0f, 2.0f, 1.4f, 1.1f, 1.1f, 0.3f, 0.04f, 1.2f };

    internal float Heard;
    internal readonly float[] Track = new float[TxTracks];
    internal readonly float[] FastMeans = new float[CvShape.Cep];
    internal readonly float[] MeanValues = new float[TxSignals];
    internal readonly float[] VarValues = new float[TxSignals];

    internal void Reset()
    {
        Heard = 0.0f;
        Array.Copy(TrackPrior, Track, TxTracks);
        Array.Copy(MeanPrior, FastMeans, CvShape.Cep);
        Array.Copy(MeanPrior, MeanValues, TxSignals);
        Array.Copy(VarPrior, VarValues, TxSignals);
    }

    internal void Update(float llr, CvPitch pitch, CvShape shape, CvSpectral spectral)
    {
        float q = MathX.Presence(llr);
        float quiet = 1.0f - q;
        Span<float> now = stackalloc float[TxTracks];
        Span<float> x = stackalloc float[TxSignals];
        float fast = 1.0f / (Heard + PriorFast);
        float slow = 1.0f / (Heard + PriorSlow);

        fast = fast > Fast ? fast : Fast;
        slow = slow > Slow ? slow : Slow;
        Heard += q - (Relax * quiet * Heard);
        Heard = Heard < HeardMax ? Heard : HeardMax;

        now[TxMisfit] = pitch.Misfit;
        now[TxMisfitIn] = pitch.MisfitIn;
        now[TxFit] = pitch.Fit;
        now[TxSpeed] = shape.Speed;
        for (int i = 0; i < TxTracks; i++)
        {
            float on = i == TxSpeed || pitch.Voiced != 0 ? fast * q : 0.0f;
            float v = now[i] < TrackMax[i] ? now[i] : TrackMax[i];
            Track[i] += (on * (v - Track[i]))
                        + (Relax * quiet * (TrackPrior[i] - Track[i]));
        }

        for (int i = 0; i < CvShape.Cep; i++)
        {
            x[i] = shape.CepValues[i];
        }

        x[CvShape.Cep] = shape.Centroid;
        x[CvShape.Cep + 1] = pitch.Voicing;
        x[CvShape.Cep + 2] = spectral.FluxDb < FluxMax ? spectral.FluxDb : FluxMax;
        for (int i = 0; i < CvShape.Cep; i++)
        {
            FastMeans[i] += (fast * q * (x[i] - FastMeans[i]))
                            + (Forget * quiet * (MeanPrior[i] - FastMeans[i]));
        }

        for (int i = 0; i < TxSignals; i++)
        {
            float d = x[i] - MeanValues[i];
            MeanValues[i] += (slow * q * d) + (Forget * quiet * (MeanPrior[i] - MeanValues[i]));
            VarValues[i] += (slow * q * ((d * d) - VarValues[i]))
                            + (Forget * quiet * (VarPrior[i] - VarValues[i]));
        }
    }
}
