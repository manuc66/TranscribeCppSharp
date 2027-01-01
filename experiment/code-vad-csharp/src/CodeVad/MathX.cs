namespace CodeVad;

/// <summary>L0 scalar helpers, ported from l0/mathx.c.</summary>
internal static class MathX
{
    private const float PresenceSlope = 3.0f;
    private const float PresenceMid = 0.5f;

    internal static float PowerDb(float power)
    {
        return 10.0f * MathF.Log10(power + 1e-15f);
    }

    internal static float Logistic(float x)
    {
        return 1.0f / (1.0f + MathF.Exp(-x));
    }

    internal static float Evidence(float llr)
    {
        return llr > 0.0f ? MathF.Log(1.0f + llr) : 0.0f;
    }

    internal static float Presence(float llr)
    {
        float evidence = Evidence(llr);
        float none;
        float q;
        if (evidence <= 0.0f)
        {
            return 0.0f;
        }

        none = Logistic(-PresenceSlope * PresenceMid);
        q = Logistic(PresenceSlope * (evidence - PresenceMid));
        q = q > none ? (q - none) / (1.0f - none) : 0.0f;
        return q * q;
    }

    internal static float Bf16(ushort h)
    {
        return BitConverter.Int32BitsToSingle((int)((uint)h << 16));
    }
}
