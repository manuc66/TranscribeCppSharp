/* Front-end: high-pass, causal 32 ms Hann window every 10 ms, power spectrum
 * and a 20-band filterbank. No lookahead: a window ends at its newest sample. */
#ifndef CV_L1_FRONTEND_H
#define CV_L1_FRONTEND_H

#include <stdint.h>

#include "l0/fft.h"
#include "l0/types.h"

/* Bands averaged into the likelihood ratio: about 156-7600 Hz. */
#define CV_LLR_BAND_LO 1
#define CV_LLR_BAND_HI CV_BANDS

/* First bin of each band, then one past the last: narrow where speech is. */
extern const unsigned char cv_band_edge[CV_BANDS + 1];

typedef struct {
    float re[CV_BINS], im[CV_BINS]; /* the transform itself: phase is kept */
    float power[CV_BINS]; /* one-sided, floored; sums to the mean square */
    float band[CV_BANDS]; /* sums of power[] over ~94-7600 Hz */
} cv_spectrum;

typedef struct {
    cv_fft fft;
    float window[CV_WIN];
    float history[CV_WIN]; /* high-passed samples, oldest first */
    float scale;           /* |X|^2 to power */
    float b0, a1, a2;      /* high-pass biquad, b = b0 * {1, -2, 1} */
    float z1, z2;
} cv_frontend;

void cv_frontend_reset(cv_frontend *fe);
void cv_frontend_run(cv_frontend *fe, const int16_t in[CV_FRAME],
                     cv_spectrum *out);

#endif
