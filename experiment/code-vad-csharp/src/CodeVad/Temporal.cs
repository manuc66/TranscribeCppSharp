namespace CodeVad;

/// <summary>L5 temporal gate and hysteresis, ported from l5/temporal.c.</summary>
internal sealed class CvTemporal
{
    private const float Gate = 0.4f;
    private const float On = 0.4043f;
    private const float Off = -0.575f;

    internal float Score;
    internal int Active;

    internal void Reset()
    {
        Score = 0.0f;
        Active = 0;
    }

    internal float Update(float kind, float active, out int decision)
    {
        float s = kind + (Gate * (active < 0.0f ? active : 0.0f));
        float a = 1.0f;

        if (s < Score)
        {
            float now = MathX.Logistic(active);
            a = (1.0f * now) + (1.0f - now);
        }

        Score += a * (s - Score);
        Active = Score >= (Active != 0 ? Off : On) ? 1 : 0;
        decision = Active;
        return MathX.Logistic(Score);
    }
}
