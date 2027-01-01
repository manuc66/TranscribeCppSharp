#include <math.h>

#include "l4/head.h"

static float bf16(uint16_t h)
{
    union { uint32_t u; float f; } v;
    v.u = (uint32_t)h << 16;
    return v.f;
}

static float dot8(const signed char *w, const float *z, const cv_idx *idx, int n)
{
    float s = 0.0f;
    int i;
    for (i = 0; i < n; i++)
        s += (float)w[i] * z[idx[i]];
    return s;
}

/* log(sum exp h) */
static float lse(const float *h, int n)
{
    float m = h[0], s = 0.0f;
    int i;
    for (i = 1; i < n; i++)
        if (h[i] > m)
            m = h[i];
    for (i = 0; i < n; i++)
        s += expf(h[i] - m);
    return m + logf(s);
}

void cv_head_stage1(const float v[CV_HD_FEATS], cv_head1 *o)
{
    float z[CV_NU], h[CV_M2_K];
    int i, k, j = 0;

    for (i = 0; i < CV_NU; i++) {
#if CV_FEAT_DELTA /* steps within two ascending runs: M2's inputs, then U3's extra ones */
        j = (CV_NU > CV_M2_N && i == CV_M2_N ? 0 : j) + cv_feat[i];
#else
        j = cv_feat[i];
#endif
        z[i] = (v[j] - bf16(cv_norm_mu[i])) * bf16(cv_norm_isd[i]);
    }
    for (k = 0; k < CV_M2_K; k++) {
        float dot = 0.0f;
        for (i = 0; i < CV_M2_N; i++)
            dot += (float)cv_m2_w[k][i] * z[i];
        h[k] = cv_m2_b[k] + cv_m2_s[k] * dot;
    }
    o->logit = lse(h, CV_M2_KS) - lse(h + CV_M2_KS, CV_M2_K - CV_M2_KS);
    o->penalty = CV_U3_BIAS;
    for (k = 0; k < 2; k++) {
        float x = cv_v_b[k] + cv_v_s[k] * dot8(cv_v_w[k], z, cv_v_idx[CV_V_ROWS > 1 ? k : 0], CV_V_N);
        /* threshold-scaled softplus, capped */
        float sp = cv_u3_th[k] * (x > 0.0f ? x + logf(1.0f + expf(-x)) : logf(1.0f + expf(x)));
        o->penalty -= sp < 8.0f ? sp : 8.0f;
    }
}

float cv_head_stage2(const float ctx[CV_M5_N])
{
    float out = CV_M5_B;
    int i;
    for (i = 0; i < CV_M5_N; i++)
        out += CV_M5_S * (float)cv_m5_w[i] * (ctx[i] - bf16(cv_m5_mu[i])) * bf16(cv_m5_isd[i]);
    return out;
}
