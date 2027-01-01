namespace CodeVad;

/// <summary>L4 active-frame scorer, ported from l4/scorer.c.</summary>
internal static class CvScorer
{
    internal const int KindCues = 25;
    internal const int Cues = 32;
    internal const int ActiveCues = Cues - KindCues;

    private const float Clip = 4.0f;
    private const float ActiveBias = 0.470627f;

    private static readonly float[] Mean = { 2.29023f, 2.0243f, 1.26372f, 1.56055f, 1.32615f, -11.946f, 9.41634f };
    private static readonly float[] PerSd = { 0.386504f, 0.430763f, 0.859855f, 0.872222f, 0.952042f, 0.0814398f, 0.0619403f };
    private static readonly float[] ActiveW = { 0.385795f, -0.835005f, 1.03847f, 0.884341f, 0.782666f, 0.391727f, 0.417223f };

    private static float Standard(ReadOnlySpan<float> cue, int i)
    {
        float z = (cue[i] - Mean[i - KindCues]) * PerSd[i - KindCues];
        return z > Clip ? Clip : z < -Clip ? -Clip : z;
    }

    internal static float Active(ReadOnlySpan<float> cue)
    {
        float sum = ActiveBias;
        for (int i = KindCues; i < Cues; i++)
        {
            sum += ActiveW[i - KindCues] * Standard(cue, i);
        }

        return sum;
    }
}
