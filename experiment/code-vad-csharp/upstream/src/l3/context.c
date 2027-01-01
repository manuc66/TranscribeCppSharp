#include "l0/mathx.h"
#include "l3/context.h"

/* Per-frame rates at full presence; chosen with the dev split in Phase 1. */
#define RISE 0.12f   /* react fast to speech */
#define FALL 0.02f   /* remember it across pauses */
#define RELAX 0.005f /* rate towards the prior at zero presence */
#define PRIOR_GLIDE 0.45f /* neutral, for the reason given in texture.c */

void cv_context_reset(cv_context *c)
{
    c->glide = PRIOR_GLIDE;
}

void cv_context_update(cv_context *c, float llr, const cv_pitch *pitch)
{
    float q = cv_presence(llr);
    float glide = pitch->glide ? 1.0f : 0.0f;

    c->glide += (glide > c->glide ? RISE : FALL) * q * (glide - c->glide) +
                RELAX * (1.0f - q) * (PRIOR_GLIDE - c->glide);
}
