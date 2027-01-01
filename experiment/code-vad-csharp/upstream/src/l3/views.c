#include <math.h>

#include "l3/views.h"

#define DUPLICATE 27   /* this input equals input 0 */
#define RELAX_FROM 31  /* first view that relaxes in quiet: the STM cues */
#define RELAX 0.005f   /* per quiet frame, back to the prior: 2 s, as in context.c */

static float alpha(float a, unsigned t)
{
    float r = 1.0f / (float)(t + 1 + CV_K0);
    return r > a ? r : a;
}

static float bf16(uint16_t h)
{
    union { uint32_t u; float f; } v;
    v.u = (uint32_t)h << 16;
    return v.f;
}

void cv_views_reset(cv_views *s)
{
    int i;
    s->t = 0;
    for (i = 0; i < CV_HD_CUES; i++) {
        s->e1[i] = s->e5[i] = s->e15[i] = bf16(cv_prior_raw[i]);
        s->jit[i] = bf16(cv_prior_jit[i]);
    }
}

void cv_views_update(cv_views *s, const float cue[CV_HD_CUES + 1], float presence,
                     float v[CV_HD_FEATS])
{
    const float r = RELAX * (1.0f - presence);
    const float a1 = alpha(0.09516258f, s->t), a5 = alpha(0.01980133f, s->t),
                a15 = alpha(0.00664450f, s->t);
    int i, j;

    for (i = j = 0; j < CV_HD_CUES + 1; j++) {
        float x;
        if (j == DUPLICATE)
            continue;
        x = cue[j];
        s->e1[i] += a1 * (x - s->e1[i]);
        s->e5[i] += a5 * (x - s->e5[i]);
        s->e15[i] += a15 * (x - s->e15[i]) +
                     (i >= RELAX_FROM ? r : 0.0f) * (bf16(cv_prior_raw[i]) - s->e15[i]);
        s->jit[i] += a5 * (fabsf(x - s->e1[i]) - s->jit[i]);
        v[i] = x;
        v[i + CV_HD_CUES] = s->e1[i];
        v[i + 2 * CV_HD_CUES] = s->e5[i];
        v[i + 3 * CV_HD_CUES] = s->e15[i];
        v[i + 4 * CV_HD_CUES] = s->jit[i];
        i++;
    }
    s->t += s->t < CV_T_MAX;
}
