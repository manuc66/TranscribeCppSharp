#include <string.h>

#include "l0/mathx.h"
#include "l3/texture.h"

#define FAST 0.05f    /* per frame at full presence */
#define SLOW 0.012f
#define RELAX 0.005f  /* tracks, back to the prior in quiet: 2 s */
#define FORGET 0.003f /* means and variances: 3 s */
#define FLUX_MAX 6.0f
#define PRIOR_FAST 5.0f  /* frames the priors count for: the statistics start as a */
#define PRIOR_SLOW 20.0f /* running average, then settle at FAST and SLOW */
#define HEARD_MAX 1000.0f

/* Every prior in this file is the average of talking and other sounds in the
 * training set, rounded: before anything has been heard the statistics must
 * argue neither way, or the first word of a stream starts with a handicap. */
static const struct {
    float prior, max;
} track[CV_TX_TRACKS] = {
    [CV_TX_MISFIT] = {28.0f, 80.0f},
    [CV_TX_MISFIT_IN] = {17.0f, 40.0f},
    [CV_TX_FIT] = {0.88f, 1.0f},
    [CV_TX_SPEED] = {1.4f, 4.0f},
};
static const float mean_prior[CV_TX_SIGNALS] = {
    2.8f, -0.3f, 0.2f, -0.8f, -0.4f, -0.3f, 0.0f, 6.6f, 0.45f, 2.6f};
static const float var_prior[CV_TX_SIGNALS] = {
    8.5f, 4.5f, 2.0f, 2.0f, 1.4f, 1.1f, 1.1f, 0.3f, 0.04f, 1.2f};

void cv_texture_reset(cv_texture *t)
{
    int i;
    t->heard = 0.0f;
    for (i = 0; i < CV_TX_TRACKS; i++)
        t->track[i] = track[i].prior;
    memcpy(t->fast, mean_prior, sizeof(t->fast));
    memcpy(t->mean, mean_prior, sizeof(t->mean));
    memcpy(t->var, var_prior, sizeof(t->var));
}

void cv_texture_update(cv_texture *t, float llr, const cv_pitch *pitch,
                       const cv_shape *shape, const cv_spectral *spectral)
{
    const float q = cv_presence(llr), quiet = 1.0f - q;
    float now[CV_TX_TRACKS], x[CV_TX_SIGNALS];
    float fast = 1.0f / (t->heard + PRIOR_FAST), slow = 1.0f / (t->heard + PRIOR_SLOW);
    int i;

    fast = fast > FAST ? fast : FAST;
    slow = slow > SLOW ? slow : SLOW;
    t->heard += q - RELAX * quiet * t->heard;
    t->heard = t->heard < HEARD_MAX ? t->heard : HEARD_MAX;

    now[CV_TX_MISFIT] = pitch->misfit;
    now[CV_TX_MISFIT_IN] = pitch->misfit_in;
    now[CV_TX_FIT] = pitch->fit;
    now[CV_TX_SPEED] = shape->speed;
    for (i = 0; i < CV_TX_TRACKS; i++) {
        /* The pitch cues are measured on voiced frames only. */
        float on = i == CV_TX_SPEED || pitch->voiced ? fast * q : 0.0f;
        float v = now[i] < track[i].max ? now[i] : track[i].max;
        t->track[i] += on * (v - t->track[i]) +
                       RELAX * quiet * (track[i].prior - t->track[i]);
    }

    memcpy(x, shape->cep, sizeof(shape->cep));
    x[CV_CEP] = shape->centroid;
    x[CV_CEP + 1] = pitch->voicing;
    x[CV_CEP + 2] = spectral->flux_db < FLUX_MAX ? spectral->flux_db : FLUX_MAX;
    for (i = 0; i < CV_CEP; i++)
        t->fast[i] += fast * q * (x[i] - t->fast[i]) +
                      FORGET * quiet * (mean_prior[i] - t->fast[i]);
    for (i = 0; i < CV_TX_SIGNALS; i++) {
        float d = x[i] - t->mean[i];
        t->mean[i] += slow * q * d + FORGET * quiet * (mean_prior[i] - t->mean[i]);
        t->var[i] += slow * q * (d * d - t->var[i]) +
                     FORGET * quiet * (var_prior[i] - t->var[i]);
    }
}
