namespace CodeVad;

/// <summary>L3 context, ported from l3/context.c.</summary>
internal sealed class CvContext
{
    private const float Rise = 0.12f;
    private const float Fall = 0.02f;
    private const float Relax = 0.005f;
    private const float PriorGlide = 0.45f;

    internal float Glide;

    internal void Reset()
    {
        Glide = PriorGlide;
    }

    internal void Update(float llr, CvPitch pitch)
    {
        float q = MathX.Presence(llr);
        float glide = pitch.Glide != 0 ? 1.0f : 0.0f;

        Glide += ((glide > Glide ? Rise : Fall) * q * (glide - Glide))
                 + (Relax * (1.0f - q) * (PriorGlide - Glide));
    }
}
