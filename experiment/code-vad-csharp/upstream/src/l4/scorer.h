/* Pure frame scorer, two closed-form Gaussian classifiers and no state.
 *
 * Kind: is this sound a voice talking? Linear discriminants of the cues, then
 * one full Gaussian per physical class of sound in that small space; the score
 * is the log-odds of the talking classes against all the others.
 * Active: is it sounding now? One linear discriminant, speech against pauses.
 *
 * Every number in scorer.c is a class mean or covariance worked out by
 * eval/m2/fit.py, not trained by descent. */
#ifndef CV_L4_SCORER_H
#define CV_L4_SCORER_H

#include "l3/activity.h"
#include "l3/context.h"
#include "l3/texture.h"

#define CV_FAST_USED 4
#define CV_DEV_USED 6

enum {
    /* kind */
    CV_CUE_EVIDENCE, /* log likelihood ratio over the noise, compressed */
    CV_CUE_GLIDE,    /* recent pitch keeps moving */
    CV_CUE_TRACK,    /* l3 texture: tracked cues, */
    CV_CUE_FAST = CV_CUE_TRACK + CV_TX_TRACKS, /* fast cepstral means, */
    CV_CUE_MEAN_VOICING = CV_CUE_FAST + CV_FAST_USED, CV_CUE_MEAN_FLUX,
    CV_CUE_DEV,      /* and log deviations */
    CV_CUE_DEPTH = CV_CUE_DEV + CV_DEV_USED, /* l3 activity: level dynamics */
    CV_CUE_DEPTH_SPREAD, CV_CUE_DUTY,
    CV_CUE_SNR, CV_CUE_SNR_HIGH, CV_CUE_SPEED, CV_CUE_VOICING, /* this frame */
    CV_KIND_CUES,
    /* active: cv_activity.active */
    CV_CUE_ACTIVE = CV_KIND_CUES,
    CV_CUES = CV_CUE_ACTIVE + CV_AC_CUES
};

/* Log-odds that it is sounding in this frame. */
float cv_active(const float cue[CV_CUES]);

#endif
