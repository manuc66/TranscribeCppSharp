/* How the sound of the last seconds has varied: running means and spreads,
 * learned only while there is sound above the noise. Talking keeps every one
 * of them moving; machines, notes and applause do not. */
#ifndef CV_L3_TEXTURE_H
#define CV_L3_TEXTURE_H

#include "l0/types.h"
#include "l2/pitch.h"
#include "l2/shape.h"
#include "l2/spectral.h"

enum { /* tracked cues; rates and priors in texture.c */
    CV_TX_MISFIT, CV_TX_MISFIT_IN, CV_TX_FIT, CV_TX_SPEED, CV_TX_TRACKS
};
/* Signals with a mean and a variance: cepstrum, centroid, voicing, flux. */
#define CV_TX_SIGNALS (CV_CEP + 3)

typedef struct {
    float heard; /* frames of sound the statistics rest on, forgotten in quiet */
    float track[CV_TX_TRACKS];
    float fast[CV_CEP];                          /* means over 0.2 s */
    float mean[CV_TX_SIGNALS], var[CV_TX_SIGNALS]; /* over 0.8 s */
} cv_texture;

void cv_texture_reset(cv_texture *t);
/* `llr` is the noise floor's, handed over by l6. */
void cv_texture_update(cv_texture *t, float llr, const cv_pitch *pitch,
                       const cv_shape *shape, const cv_spectral *spectral);

#endif
