/* Causal spectro-temporal modulation + structure-tensor cues (Stage 2C families 1 and 2). */
#ifndef CV_L2_STM_H
#define CV_L2_STM_H
#include <stdint.h>

#include "l0/fft.h"
#include "l0/types.h"
#define STM_WIN 400
#define STM_NB 24
#define STM_WSUM 511 /* 447 used; spare for edge rounding */
#define STM_MAXW 40
#define STM_NDCT 16
#define STM_K 28
typedef struct {
    /* tables built by cv_stm_reset: smaller than the code to store them */
    float win[STM_WIN], w[STM_WSUM], dct[STM_NDCT][STM_NB];
    short k0[STM_NB], nk[STM_NB];
    signed char reg[STM_NB];
    /* mutable state */
    int started; /* 0 until the first frame: the window history is primed from it */
    float buf[STM_WIN];
    float mean[STM_NB], L1[STM_NB], L2[STM_NB];
    float z[STM_NDCT][3][2], Er[4][3];
    float J[STM_NB][3], dm, dv;
} cv_stm;
void cv_stm_reset(cv_stm *s);
/* `presence` in [0, 1] (the caller's cv_presence): in quiet the modulation
 * energies relax to their non-speech prior instead of decaying to the floor's. */
void cv_stm_run(cv_stm *s, const cv_fft *fft, const int16_t frame[CV_FRAME], float presence,
                float out[STM_K]);
#endif
