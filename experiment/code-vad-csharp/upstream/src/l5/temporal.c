#include <string.h>

#include "l0/mathx.h"
#include "l5/temporal.h"

/* Chosen on ava_train and vad-train-ext folds 1-4 only (thread 81): the gate
 * weight is the largest that keeps ava_train AUC >= 0.933. ON sits above the
 * head's start-up transient on a clean tone (+0.34 at -23 dBFS, regression C);
 * OFF is the lowest that ends decisions within 60 ms of speech on folds 1-4
 * (main 6774ddf: 80 ms there, which reads 20 ms longer on dev). */
#ifndef L5_GATE
#define L5_GATE 0.4f      /* log-odds taken off per unit of quiet (active < 0) */
#endif
#ifndef L5_REL_SOUND
#define L5_REL_SOUND 1.0f /* release rate while sounding (1: none) */
#endif
#ifndef L5_ON
#define L5_ON 0.4043f     /* decision hysteresis, on the smoothed log-odds */
#endif
#ifndef L5_OFF
#define L5_OFF -0.575f
#endif

void cv_temporal_reset(cv_temporal *t)
{
    memset(t, 0, sizeof(*t));
}

float cv_temporal_update(cv_temporal *t, float kind, float active, int *decision)
{
    float s = kind + L5_GATE * (active < 0.0f ? active : 0.0f), a = 1.0f;

    if (s < t->score) { /* rises at once; falls slowly only while sounding */
        float now = cv_logistic(active);
        a = L5_REL_SOUND * now + (1.0f - now);
    }
    t->score += a * (s - t->score);
    t->active = t->score >= (t->active ? L5_OFF : L5_ON);
    *decision = t->active;
    return cv_logistic(t->score);
}
