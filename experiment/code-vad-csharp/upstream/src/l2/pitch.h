/* Voicing from the normalised autocorrelation of the whitened power spectrum,
 * searched over 75-420 Hz. Whitening divides out the spectral envelope, so the
 * peak measures harmonic structure rather than colour or level.
 *
 * The integer lag is only good to 4-20 cents, less than a singer's vibrato. The
 * phase advance of the first eight harmonics over one hop refines it to about
 * one cent, and how well they agree on one fundamental tells a single voice
 * from a chord or a crowd. */
#ifndef CV_L2_PITCH_H
#define CV_L2_PITCH_H

#include "l0/fft.h"
#include "l0/types.h"
#include "l1/frontend.h"

#define CV_LAG_MIN 38  /* 421 Hz */
#define CV_LAG_MAX 213 /* 75 Hz */
#define CV_PHASE_BINS (CV_BIN(4000) + 2)

typedef struct {
    int prev_lag;
    float re[CV_PHASE_BINS], im[CV_PHASE_BINS]; /* last frame's spectrum */
} cv_pitch_state;

typedef struct {
    float voicing;  /* peak normalised autocorrelation, 0..1 */
    int glide;      /* voiced, and the pitch moved by a few percent */
    int held;       /* clearly voiced on the same pitch */
    int voiced;     /* the fields below are measured, not defaults */
    float misfit;   /* spread of the harmonics about one pitch, cents */
    float misfit_in; /* the same over the harmonics that fit */
    float fit;      /* share of the harmonics that fit */
} cv_pitch;

void cv_pitch_reset(cv_pitch_state *s);
void cv_pitch_run(cv_pitch_state *s, const cv_fft *fft, const cv_spectrum *sp,
                  cv_pitch *out);

#endif
