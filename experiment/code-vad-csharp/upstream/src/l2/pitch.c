#include <math.h>
#include <stdlib.h>
#include <string.h>

#include "l2/pitch.h"

/* CV_LAG_* and these are tunable. The 1e-20 below only guards 0/0: it must stay
 * far under any real bin power so that whitening does not depend on level. */
#define BIN_LO 2            /* 62.5 Hz */
#define BIN_HI CV_BIN(3000) /* exclusive */
#define ENV_HALF 8          /* envelope half width, +-250 Hz */
#define GLIDE_MAX 0.08f     /* largest relative lag step that is one voice */
#define GLIDE_VOICING 0.35f
#define HELD_VOICING 0.5f
#define HARMONICS 8
#define TRACK_VOICING 0.4f
#define FIT_MAX 0.06f    /* a harmonic this far off belongs to something else */

void cv_pitch_reset(cv_pitch_state *s)
{
    memset(s, 0, sizeof(*s));
}

/* Each bin against the mean of its neighbourhood, mirrored to 512 points. */
static void whiten(const float power[CV_BINS], float sym[CV_WIN])
{
    int i, k;

    for (i = 0; i < CV_WIN; i++)
        sym[i] = 0.0f;
    for (k = BIN_LO; k < BIN_HI; k++) {
        float env = 0.0f;
        int lo = k > ENV_HALF ? k - ENV_HALF : 0, hi = k + ENV_HALF;
        for (i = lo; i <= hi; i++)
            env += power[i];
        sym[k] = sym[CV_WIN - k] =
            power[k] / (env / (float)(hi - lo + 1) + 1e-20f);
    }
}

/* Weighted fit of one fundamental to the instantaneous frequencies of the
 * harmonics of f0 (phase vocoder), and how far they are from it. */
static void refine(const cv_pitch_state *s, const cv_spectrum *sp, float f0,
                    cv_pitch *out)
{
    const float turn = 6.2831853f, spacing = (float)CV_SAMPLE_RATE / CV_WIN;
    float f[HARMONICS], w[HARMONICS];
    float sum = 0.0f, in = 0.0f, fit = 0.0f, far = 0.0f, near = 0.0f;
    int h, i, k, fits = 0;

    for (h = 1; h <= HARMONICS; h++) {
        float cycles, env = 0.0f;
        w[h - 1] = f[h - 1] = 0.0f;
        if (h * f0 >= 4000.0f)
            break;
        k = (int)(h * f0 / spacing + 0.5f);
        i = sp->power[k - 1] > sp->power[k] ? k - 1 : k;
        k = sp->power[k + 1] > sp->power[i] ? k + 1 : i;
        for (i = k > ENV_HALF ? k - ENV_HALF : 0; i <= k + ENV_HALF; i++)
            env += sp->power[i];
        cycles = atan2f(sp->im[k] * s->re[k] - sp->re[k] * s->im[k],
                        sp->re[k] * s->re[k] + sp->im[k] * s->im[k]) / turn -
                 (float)(k * CV_FRAME % CV_WIN) / CV_WIN;
        cycles -= floorf(cycles + 0.5f);
        f[h - 1] = (k * spacing + cycles * CV_SAMPLE_RATE / CV_FRAME) / h;
        w[h - 1] = h * h * sp->power[k] / (env + 1e-20f);
        sum += w[h - 1];
        if (fabsf(f[h - 1] - f0) < FIT_MAX * f0) {
            in += w[h - 1];
            fit += w[h - 1] * f[h - 1];
            fits++;
        }
    }
    fit = in > 0.0f ? fit / in : f0;
    for (h = 0; h < HARMONICS; h++) {
        float d = w[h] * (f[h] - fit) * (f[h] - fit);
        far += d;
        if (fabsf(f[h] - f0) < FIT_MAX * f0)
            near += d;
    }
    out->fit = (float)fits / HARMONICS;
    out->misfit = 1731.2f / fit * sqrtf(far / (sum + 1e-20f));
    out->misfit_in = 1731.2f / fit * sqrtf(near / (in + 1e-20f));
}

void cv_pitch_run(cv_pitch_state *s, const cv_fft *fft, const cv_spectrum *sp,
                  cv_pitch *out)
{
    float sym[CV_WIN], r[CV_BINS], im[CV_BINS];
    float best = 0.0f;
    int i, step, lag = CV_LAG_MIN;

    memset(out, 0, sizeof(*out));
    whiten(sp->power, sym);
    /* The DFT of a real even spectrum is its (circular) autocorrelation. */
    cv_fft_real(fft, sym, r, im);

    for (i = CV_LAG_MIN; i <= CV_LAG_MAX; i++) {
        if (r[i] >= r[i - 1] && r[i] >= r[i + 1]) {
            /* Undo the taper of the Hann window's own autocorrelation. */
            float c = r[i] / (2.0f / 3.0f + fft->cos_t[i] / 3.0f);
            if (c > best) {
                best = c;
                lag = i;
            }
        }
    }
    best = r[0] > 0.0f ? best / r[0] : 0.0f;
    out->voicing = best > 1.0f ? 1.0f : best;

    step = abs(lag - s->prev_lag);
    out->glide = step >= 1 && (float)step <= GLIDE_MAX * (float)lag &&
                 out->voicing > GLIDE_VOICING;
    out->held = step <= 1 && out->voicing > HELD_VOICING;
    s->prev_lag = lag;

    out->voiced = out->voicing > TRACK_VOICING;
    if (out->voiced)
        refine(s, sp, (float)CV_SAMPLE_RATE / (float)lag, out);
    memcpy(s->re, sp->re, sizeof(s->re));
    memcpy(s->im, sp->im, sizeof(s->im));
}
