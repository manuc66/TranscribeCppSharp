/* Causal temporal views of the base and STM cues: raw, 0.1/0.5/1.5 s means,
 * jitter. Like context and texture, the 1.5 s means of the STM cues relax to
 * their train prior in proportion to quiet (1 - presence), so a long quiet
 * spell does not leave them on the floor's values (regression B). Learning
 * itself is not gated. */
#ifndef CV_L3_VIEWS_H
#define CV_L3_VIEWS_H
#include "l0/model.h"

/* Past this many frames the warm-up rate 1 / (t + 1 + CV_K0) is far below every
 * EMA rate, so counting stops: no wrap to 0 and 1 / 0 after 497 days. */
#define CV_T_MAX 1000000u

typedef struct {
    float e1[CV_HD_CUES], e5[CV_HD_CUES], e15[CV_HD_CUES], jit[CV_HD_CUES];
    unsigned t; /* frames seen, saturating at CV_T_MAX */
} cv_views;

void cv_views_reset(cv_views *s);
/* `cue`: the 32 scorer cues then the 28 STM cues. `presence` in [0, 1]:
 * cv_presence of the frame's likelihood ratio. */
void cv_views_update(cv_views *s, const float cue[CV_HD_CUES + 1], float presence,
                     float v[CV_HD_FEATS]);
#endif
