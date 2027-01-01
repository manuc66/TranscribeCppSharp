#include <math.h>
#include <string.h>

#include "l3/logit_ctx.h"

#define A2 0.00498752f

void cv_logit_ctx_reset(cv_logit_ctx *c)
{
    float z = logf(CV_PRIOR / (1.0f - CV_PRIOR));
    int i;
    memset(c, 0, sizeof(*c));
    for (i = 0; i < 4; i++)
        c->e[i] = z;
    c->decay = 1.0f;
}

void cv_logit_ctx_update(cv_logit_ctx *c, float l, float out[CV_LC_N])
{
    static const float a[4] = {0.09516258f, 0.01980133f, 0.00664450f, 0.00332779f};
    /* sign-stable logistic: expf never overflows */
    float q = expf(-fabsf(l)), p = l >= 0.0f ? 1.0f / (1.0f + q) : q / (1.0f + q);
    float r = 1.0f / (float)(c->t + 1 + CV_K0), neff, mx = l, mn = l;
    unsigned i, n = c->t + 1 < CV_LC_RING ? c->t + 1 : CV_LC_RING;

    for (i = 0; i < 4; i++)
        c->e[i] += (r > a[i] ? r : a[i]) * (l - c->e[i]);
    c->p2 = c->t ? c->p2 + A2 * (p - c->p2) : p;
    c->decay *= 1.0f - A2;
    if (c->decay < 1e-12f) /* gone for good: keep it out of float subnormals */
        c->decay = 0.0f;
    neff = (1.0f - c->decay) / A2;
    c->mx[c->pos] = l;
    c->pos = c->pos + 1u < CV_LC_RING ? c->pos + 1u : 0u;
    for (i = 0; i < n; i++) {
        if (c->mx[i] > mx)
            mx = c->mx[i];
        if (c->mx[i] < mn)
            mn = c->mx[i];
    }
    out[0] = l;
    for (i = 0; i < 4; i++)
        out[1 + i] = c->e[i];
    out[5] = (neff * c->p2 + 50.0f * CV_PRIOR) / (neff + 50.0f);
    out[6] = mx;
    out[7] = mn;
    out[8] = l - c->e[2];
    c->t += c->t < CV_LC_T_MAX;
}
