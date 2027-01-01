#include <math.h>
#include <string.h>

#include "l0/mathx.h"
#include "l3/activity.h"

#define PEAK_FALL 0.15f
#define SLOW_FALL 0.05f
#define DROP_MAX 40.0f
#define DEPTH_MAX 35.0f
#define SLOW 0.01f
#define NEAR_FADE 0.98f
/* Neutral, as in texture.c. */
#define PRIOR_DEPTH 11.0f
#define PRIOR_DEPTH_VAR 50.0f
#define PRIOR_DUTY 0.6f

void cv_activity_reset(cv_activity_state *s)
{
    memset(s, 0, sizeof(*s));
    s->depth = PRIOR_DEPTH;
    s->depth_var = PRIOR_DEPTH_VAR;
    s->duty = PRIOR_DUTY;
}

/* Bands lo..hi-1. */
static float mean_snr(const float snr[CV_BANDS], int lo, int hi)
{
    float sum = 0.0f;
    int b;
    for (b = lo; b < hi; b++)
        sum += snr[b];
    return sum / (float)(hi - lo);
}

static float larger(float a, float b)
{
    return a > b ? a : b;
}

void cv_activity_update(cv_activity_state *s, float llr,
                        const float snr[CV_BANDS], float level_db,
                        cv_activity *out)
{
    float *a = out->active, d, q, rate, relax, lowest = level_db;
    int i;

    if (!s->started) {
        s->started = 1;
        s->peak = s->slow_peak = level_db;
        for (i = 0; i < CV_AC_PAST; i++)
            s->level[i] = level_db;
    }
    s->peak = larger(level_db, s->peak - PEAK_FALL);
    s->slow_peak = larger(level_db, s->slow_peak - SLOW_FALL);
    s->head = (s->head + 1) % CV_AC_PAST;
    s->level[s->head] = level_db;
    s->evidence[s->head] = a[CV_AC_EVIDENCE] = cv_evidence(llr);

    a[CV_AC_LOW] = mean_snr(snr, 1, 5);
    a[CV_AC_MIDDLE] = mean_snr(snr, 10, 15);
    a[CV_AC_TOP60] = a[CV_AC_MEAN120] = 0.0f;
    for (i = 0; i < 12; i++) {
        float v = s->evidence[(s->head + CV_AC_PAST - i) % CV_AC_PAST];
        a[CV_AC_MEAN120] += v / 12.0f;
        if (i < 6)
            a[CV_AC_TOP60] = larger(a[CV_AC_TOP60], v);
    }
    a[CV_AC_DROP] = larger(level_db - s->peak, -DROP_MAX);
    for (i = 0; i < CV_AC_PAST; i++)
        lowest = s->level[i] < lowest ? s->level[i] : lowest;
    a[CV_AC_RISE] = level_db - lowest;

    /* The dynamics are those of the sound and of the pauses next to it; long
     * steady noise is not a lack of dynamics. A pause far under the peak is
     * silence and counts less. */
    q = cv_presence(llr);
    s->near = larger(q, s->near * NEAR_FADE);
    d = s->slow_peak - level_db;
    rate = SLOW * s->near * (d < DEPTH_MAX ? 1.0f : 0.2f);
    relax = SLOW * (1.0f - s->near);
    d = d < DEPTH_MAX ? d : DEPTH_MAX;
    s->depth += rate * (d - s->depth) + relax * (PRIOR_DEPTH - s->depth);
    s->depth_var += rate * ((d - s->depth) * (d - s->depth) - s->depth_var) +
                    relax * (PRIOR_DEPTH_VAR - s->depth_var);
    s->duty += SLOW * s->near * (q - s->duty) + relax * (PRIOR_DUTY - s->duty);
    out->depth = s->depth;
    out->depth_spread = 0.5f * logf(s->depth_var + 1.0f);
    out->duty = s->duty;
}
