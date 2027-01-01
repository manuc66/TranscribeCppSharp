/* Has the pitch kept moving lately? A recursive share that learns only while
 * there is sound above the noise, and drifts back to a neutral prior in quiet:
 * silence is no evidence either way, so the first word after a pause is not held
 * back. */
#ifndef CV_L3_CONTEXT_H
#define CV_L3_CONTEXT_H

#include "l2/pitch.h"

typedef struct {
    float glide; /* share of frames with a gliding pitch */
} cv_context;

void cv_context_reset(cv_context *c);
void cv_context_update(cv_context *c, float llr, const cv_pitch *pitch);

#endif
