namespace CodeVad;

internal sealed class CvHead1
{
    internal float Logit;
    internal float Penalty;
}

/// <summary>L4 frame head, ported from l4/head.c.</summary>
internal static class CvHead
{
    private static float Dot8(sbyte[] w, ReadOnlySpan<float> z, byte[] idx, int n)
    {
        float s = 0.0f;
        for (int i = 0; i < n; i++)
        {
            s += w[i] * z[idx[i]];
        }

        return s;
    }

    private static float Lse(ReadOnlySpan<float> h, int start, int n)
    {
        float m = h[start];
        float s = 0.0f;
        for (int i = 1; i < n; i++)
        {
            if (h[start + i] > m)
            {
                m = h[start + i];
            }
        }

        for (int i = 0; i < n; i++)
        {
            s += MathF.Exp(h[start + i] - m);
        }

        return m + MathF.Log(s);
    }

    internal static void Stage1(ReadOnlySpan<float> v, CvHead1 output)
    {
        Span<float> z = stackalloc float[Model.CvNu];
        Span<float> h = stackalloc float[Model.CvM2K];
        int j = 0;

        for (int i = 0; i < Model.CvNu; i++)
        {
            if (Model.CvNu > Model.CvM2N && i == Model.CvM2N)
            {
                j = 0;
            }

            j += Model.CvFeat[i];
            z[i] = (v[j] - MathX.Bf16(Model.CvNormMu[i])) * MathX.Bf16(Model.CvNormIsd[i]);
        }

        for (int k = 0; k < Model.CvM2K; k++)
        {
            float dot = 0.0f;
            for (int i = 0; i < Model.CvM2N; i++)
            {
                dot += Model.CvM2W[k][i] * z[i];
            }

            h[k] = Model.CvM2B[k] + (Model.CvM2S[k] * dot);
        }

        output.Logit = Lse(h, 0, Model.CvM2Ks) - Lse(h, Model.CvM2Ks, Model.CvM2K - Model.CvM2Ks);
        float penalty = Model.CvU3Bias;
        for (int k = 0; k < 2; k++)
        {
            float x = Model.CvVB[k] + (Model.CvVS[k] * Dot8(Model.CvVW[k], z, Model.CvVIdx[0], Model.CvVN));
            float sp = Model.CvU3Th[k]
                       * (x > 0.0f ? x + MathF.Log(1.0f + MathF.Exp(-x)) : MathF.Log(1.0f + MathF.Exp(x)));
            penalty -= sp < 8.0f ? sp : 8.0f;
        }

        output.Penalty = penalty;
    }

    internal static float Stage2(ReadOnlySpan<float> ctx)
    {
        float output = Model.CvM5B;
        for (int i = 0; i < Model.CvM5N; i++)
        {
            output += Model.CvM5S
                      * Model.CvM5W[i]
                      * (ctx[i] - MathX.Bf16(Model.CvM5Mu[i]))
                      * MathX.Bf16(Model.CvM5Isd[i]);
        }

        return output;
    }
}
