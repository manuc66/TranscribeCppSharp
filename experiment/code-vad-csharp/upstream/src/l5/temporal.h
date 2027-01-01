/* Temporal stage. The head's log-odds already carry 1.5 s of context, so all
 * that is left is to take them down in quiet frames, where the level says there
 * is no sound to classify, and to turn them into a decision with hysteresis.
 * No ceiling: the high tail of the head's ranking reaches the output as is. */
#ifndef CV_L5_TEMPORAL_H
#define CV_L5_TEMPORAL_H

typedef struct {
    float score; /* gated, smoothed log-odds of talking */
    int active;
} cv_temporal;

void cv_temporal_reset(cv_temporal *t);
/* `kind` and `active` are log-odds: that the sound is talking, and that there is
 * sound at all. Returns the speech probability and stores the 0/1 decision. */
float cv_temporal_update(cv_temporal *t, float kind, float active, int *decision);

#endif
