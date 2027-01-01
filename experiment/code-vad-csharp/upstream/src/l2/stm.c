#include <math.h>
#include <string.h>

#include "l2/stm.h"

#define PI_F 3.14159265358979f
#define EPS_P 1e-10f

/* Per quiet frame, the slow-rate modulation energies relax back to
 * prior_er_ns: 2 s, as in context.c (regression B). */
#define STM_RELAX 0.005f
/* ava_train non-speech stationary means (scratch/s3e/priors.py): the start
 * values, and where quiet relaxes to. */
static const float prior_er_ns[4][3] = {{6.2981e+00f,2.9812e+00f,9.7819e-01f},{8.7769e-01f,6.2800e-01f,3.0988e-01f},{2.0177e-01f,1.9612e-01f,1.4868e-01f},{9.0753e-02f,1.0017e-01f,8.8443e-02f}};
static const float prior_j[3] = {1.6580e+00f, 9.7110e-01f, 1.4536e-02f};
static const float prior_dm = 1.4394e-02f, prior_dv = 6.0833e-02f;
/* Band-pass biquads {b0, b1, b2, a1, a2} at the three modulation rates, and the
 * EMA rates, as float values of the reference initialisation. */
static const float bq[3][5] = {
    {0x1.f2b8eep-6f,0x0p+0f,-0x1.f2b8eep-6f,-0x1.ef6f72p+0f,0x1.e0d47p-1f},
    {0x1.c4fd6cp-4f,0x0p+0f,-0x1.c4fd6cp-4f,-0x1.b911dep+0f,0x1.8ec0a6p-1f},
    {0x1.c68222p-3f,0x0p+0f,-0x1.c68222p-3f,-0x1.2266bep+0f,0x1.1cbeeep-1f}
};
static const float a_rate[3] = {0x1.460cp-7f, 0x1.9485cp-6f, 0x1.8f874p-5f};
#define A_MEAN 0x1.059fp-8f
#define A_ST 0x1.477f8p-4f
#define A_SW 0x1.0c90ep-5f

static float mel(float f) { return 2595.0f * log10f(1.0f + f / 700.0f); }
static float imel(float m) { return 700.0f * (powf(10.0f, m / 2595.0f) - 1.0f); }

void cv_stm_reset(cv_stm *s)
{
    float m0 = mel(100.0f), m1 = mel(7600.0f), edge[STM_NB + 2];
    int b, k, n, used = 0;

    memset(s, 0, sizeof(*s));
    for (n = 0; n < STM_WIN; n++)
        s->win[n] = 0.5f - 0.5f * cosf(2.0f * PI_F * (n + 0.5f) / STM_WIN);
    for (b = 0; b < STM_NB + 2; b++)
        edge[b] = imel(m0 + (m1 - m0) * b / (STM_NB + 1));
    for (b = 0; b < STM_NB; b++) {
        float lo = edge[b], c = edge[b + 1], hi = edge[b + 2];
        int k0 = (int)ceilf(lo / 31.25f), k1 = (int)floorf(hi / 31.25f);
        if (k1 - k0 + 1 > STM_MAXW) /* the models were fitted with this cap */
            k1 = k0 + STM_MAXW - 1;
        s->k0[b] = (short)k0;
        s->nk[b] = (short)(k1 - k0 + 1);
        for (k = k0; k <= k1; k++) {
            float f = k * 31.25f, v = f <= c ? (f - lo) / (c - lo) : (hi - f) / (hi - c);
            s->w[used++] = v < 0 ? 0 : v;
        }
        s->reg[b] = c < 300.f ? 0 : c <= 3400.f ? 1 : 2;
    }
    for (k = 0; k < STM_NDCT; k++)
        for (b = 0; b < STM_NB; b++)
            s->dct[k][b] = sqrtf((k ? 2.0f : 1.0f) / STM_NB) * cosf(PI_F * k * (b + 0.5f) / STM_NB);
    for (k = 0; k < 4; k++)
        for (n = 0; n < 3; n++)
            s->Er[k][n] = prior_er_ns[k][n];
    for (b = 0; b < STM_NB; b++)
        memcpy(s->J[b], prior_j, sizeof(prior_j));
    s->dm = prior_dm;
    s->dv = prior_dv;
}

static const int SC_LO[4] = {0, 1, 4, 9}, SC_HI[4] = {0, 3, 8, 15};

void cv_stm_run(cv_stm *s, const cv_fft *fft, const int16_t frame[CV_FRAME], float presence,
                float out[STM_K])
{
    const float relax = STM_RELAX * (1.0f - presence);
    float x[CV_FFT_SIZE], re[CV_FFT_BINS], im[CV_FFT_BINS], L[STM_NB], S[STM_NB];
    float Ers[4][3] = {{0}}, pf[3] = {0}, pt[3] = {0}, coh[3] = {0}, ani[3] = {0}, cnt[3] = {0};
    float dnum = 0, dden = 0, d;
    int b, k, n, r, sc, g, o = 0, used = 0;

    memmove(s->buf, s->buf + CV_FRAME, (STM_WIN - CV_FRAME) * sizeof(float));
    for (n = 0; n < CV_FRAME; n++)
        s->buf[STM_WIN - CV_FRAME + n] = (float)frame[n] * (1.0f / 32768.0f);
    if (!s->started) /* the window history starts as copies of the first hop */
        for (n = 0; n < STM_WIN - CV_FRAME; n++)
            s->buf[n] = (float)frame[(n + 2 * CV_FRAME - (STM_WIN - CV_FRAME)) % CV_FRAME] * (1.0f / 32768.0f);
    for (n = 0; n < STM_WIN; n++)
        x[n] = s->buf[n] * s->win[n];
    for (; n < CV_FFT_SIZE; n++)
        x[n] = 0;
    cv_fft_real(fft, x, re, im);
    for (b = 0; b < STM_NB; b++) {
        float e = 0;
        for (k = s->k0[b]; k < s->k0[b] + s->nk[b]; k++)
            e += s->w[used++] * (re[k] * re[k] + im[k] * im[k]);
        L[b] = logf(e + EPS_P);
    }
    if (!s->started)
        for (b = 0; b < STM_NB; b++)
            s->mean[b] = s->L1[b] = s->L2[b] = L[b];
    /* ---- family 1: separable scale x rate modulation on the bed-removed spectrum ---- */
    for (b = 0; b < STM_NB; b++) {
        s->mean[b] += A_MEAN * (L[b] - s->mean[b]);
        S[b] = L[b] - s->mean[b];
    }
    for (k = 0; k < STM_NDCT; k++) {
        float c = 0;
        for (b = 0; b < STM_NB; b++)
            c += s->dct[k][b] * S[b];
        sc = k == 0 ? 0 : k <= 3 ? 1 : k <= 8 ? 2 : 3;
        for (r = 0; r < 3; r++) {
            const float *q = bq[r];
            float *z = s->z[k][r];
            float y = q[0] * c + z[0];
            z[0] = q[1] * c - q[3] * y + z[1];
            z[1] = q[2] * c - q[4] * y;
            Ers[sc][r] += y * y;
        }
    }
    for (sc = 0; sc < 4; sc++)
        for (r = 0; r < 3; r++) {
            float e = Ers[sc][r] / (SC_HI[sc] - SC_LO[sc] + 1);
            s->Er[sc][r] += a_rate[r] * (e - s->Er[sc][r]) +
                            (r == 0 ? relax : 0.0f) * (prior_er_ns[sc][r] - s->Er[sc][r]);
            out[o++] = logf(s->Er[sc][r] + 1e-4f);
        }
    for (sc = 0; sc < 4; sc++)
        out[o++] = out[sc * 3 + 1] - logf(s->Er[sc][0] + s->Er[sc][2] + 1e-4f);
    out[o++] = out[2 * 3 + 1] - out[3 * 3 + 1];
    /* ---- family 2: per-band causal structure tensor ---- */
    for (b = 1; b < STM_NB - 1; b++) {
        float gf = L[b + 1] - L[b - 1], gt = L[b] - s->L2[b];
        float *J = s->J[b];
        float tr, dif;
        J[0] += A_ST * (gf * gf - J[0]);
        J[1] += A_ST * (gt * gt - J[1]);
        J[2] += A_ST * (gf * gt - J[2]);
        tr = J[0] + J[1] + 1e-3f;
        dif = J[0] - J[1];
        g = s->reg[b];
        pf[g] += J[0];
        pt[g] += J[1];
        coh[g] += 2.0f * fabsf(J[2]) / tr;
        ani[g] += sqrtf(dif * dif + 4.0f * J[2] * J[2]) / tr;
        cnt[g] += 1;
        if (g == 1) {
            dnum += gf * gt;
            dden += 0.5f * (gf * gf + gt * gt);
        }
    }
    d = dnum / (dden + 1e-3f);
    s->dm += A_SW * (d - s->dm);
    s->dv += A_SW * (d * d - s->dv);
    out[o++] = (pf[1] - pt[1]) / (pf[1] + pt[1] + 1e-3f);
    out[o++] = coh[1] / cnt[1];
    out[o++] = ani[1] / cnt[1];
    out[o++] = logf((pf[1] + pt[1]) / cnt[1] + 1e-3f);
    out[o++] = s->dv - s->dm * s->dm;
    for (g = 0; g <= 2; g += 2) {
        float c = cnt[g] > 0 ? cnt[g] : 1;
        out[o++] = (pf[g] - pt[g]) / (pf[g] + pt[g] + 1e-3f);
        out[o++] = ani[g] / c;
        out[o++] = logf((pf[g] + pt[g]) / c + 1e-3f);
    }
    for (b = 0; b < STM_NB; b++) {
        s->L2[b] = s->L1[b];
        s->L1[b] = L[b];
    }
    s->started = 1;
}
