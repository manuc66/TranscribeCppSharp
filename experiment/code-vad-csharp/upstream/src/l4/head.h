/* Pure AVA frame head, no state: M2 subclass log-sum-exp logit, U3 veto
 * penalty, and the M5 combiner over the logit's context (l3/logit_ctx). */
#ifndef CV_L4_HEAD_H
#define CV_L4_HEAD_H
#include "l0/model.h"

typedef struct {
    float logit;   /* M2: speech against everything else */
    float penalty; /* U3: <= 0, added in full once the onset ramp is over */
} cv_head1;

/* `v`: the views of l3/views.c. */
void cv_head_stage1(const float v[CV_HD_FEATS], cv_head1 *o);
/* `ctx`: l3/logit_ctx's context of the stage-1 logit. */
float cv_head_stage2(const float ctx[CV_M5_N]);
#endif
