/* How fast the speech-band spectrum rises: speech changes shape quickly. */
#ifndef CV_L2_SPECTRAL_H
#define CV_L2_SPECTRAL_H

#include "l0/types.h"

#define CV_SP_LO CV_BIN(250)
#define CV_SP_HI CV_BIN(3500) /* exclusive */
#define CV_SP_N (CV_SP_HI - CV_SP_LO)

typedef struct {
    float db[CV_SP_N]; /* last log spectrum */
    int seen;
} cv_spectral_state;

typedef struct {
    float flux_db; /* mean rise per bin over 10 ms, dB */
} cv_spectral;

void cv_spectral_reset(cv_spectral_state *s);
void cv_spectral_run(cv_spectral_state *s, const float power[CV_BINS],
                     cv_spectral *out);

#endif
