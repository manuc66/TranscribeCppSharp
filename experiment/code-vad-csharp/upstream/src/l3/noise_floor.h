/* Per-band noise tracking and the Gaussian likelihood ratio test against it.
 * The first estimate comes from unvoiced frames only, so a stream that starts
 * inside speech is not learned as noise. Afterwards it follows frames judged
 * speech-free, never rising on a gliding pitch, and a sliding minimum lifts
 * it when the noise itself rises. A rise by the same factor in every band is
 * the noise getting louder, not a voice: it is followed within 200 ms.
 * A priori SNR is decision-directed (Ephraim-Malah); the likelihood ratio is
 * Sohn-Kim-Sung's. */
#ifndef CV_L3_NOISE_FLOOR_H
#define CV_L3_NOISE_FLOOR_H

#include "l0/types.h"
#include "l1/frontend.h"
#include "l2/pitch.h"

#define CV_MIN_SUBWINDOWS 8
#define CV_MIN_SUBFRAMES 16 /* 8 x 16 frames = 1.28 s */

typedef struct {
    float smooth[CV_BANDS]; /* recursively smoothed band power */
    float noise[CV_BANDS];
    float clean[CV_BANDS];  /* last frame's estimated speech power / noise */
    float minimum[CV_MIN_SUBWINDOWS][CV_BANDS];
    float current[CV_BANDS]; /* minimum of the open sub-window */
    float mean[CV_BANDS];    /* of the unvoiced startup frames */
    int unvoiced;  /* how many of those, saturating */
    int frames;    /* since the first sound, saturating after the warm-up */
    int phase;     /* frames into the open sub-window */
    int slot, filled;
    int even;       /* frames in a row that rose evenly over the bands */
    float even_log; /* their summed log rise */
} cv_noise_floor;

typedef struct {
    float llr;      /* mean log likelihood ratio, bands CV_LLR_BAND_LO and up */
    float snr[CV_BANDS]; /* log(1 + power / noise) per band; 0 until there is a floor */
    float level_db; /* 280-3280 Hz */
    float gap;      /* how unevenly the bands rise over the noise; 0 if evenly */
} cv_rise;

void cv_noise_floor_reset(cv_noise_floor *nf);
/* `pitch` is the frame's: voiced frames stay out of the first estimate, and a
 * gliding one stops the noise rising. */
void cv_noise_floor_update(cv_noise_floor *nf, const float band[CV_BANDS],
                           const cv_pitch *pitch, cv_rise *out);

#endif
