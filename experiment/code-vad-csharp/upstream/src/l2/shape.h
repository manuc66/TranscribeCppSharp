/* The outline of the spectrum, free of level: cepstrum of the bands, centroid
 * and how fast the outline moves. */
#ifndef CV_L2_SHAPE_H
#define CV_L2_SHAPE_H

#include "l0/types.h"

#define CV_CEP 7      /* coefficients 1..7; 0 is the level and is left out */
#define CV_CEP_LAG 3  /* frames */

typedef struct {
    /* Filled in by cv_shape_reset: cosines, and log frequency of each bin. */
    float basis[CV_CEP][CV_BANDS], log_hz[CV_BINS];
    float past[CV_CEP_LAG][CV_CEP]; /* a ring */
    int head, seen;
} cv_shape_state;

typedef struct {
    float cep[CV_CEP];
    float centroid; /* power-weighted mean log frequency */
    float speed;    /* RMS cepstral change over 30 ms */
} cv_shape;

void cv_shape_reset(cv_shape_state *s);
void cv_shape_run(cv_shape_state *s, const float power[CV_BINS],
                  const float band[CV_BANDS], cv_shape *out);

#endif
