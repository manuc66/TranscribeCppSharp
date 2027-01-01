#include <math.h>
#include <string.h>

#include "l1/frontend.h"

#define HP_HZ 75.0
/* Fixed: a relative floor, FLOOR_REL times the frame's mean bin (40 dB below
 * it), is added to every bin. Without it, bins with no signal hold only int16
 * rounding residue, whose size does not follow the signal level, and whitening
 * and log spectra weigh that like content: results on clean audio then depend
 * on the input level. */
#define FLOOR_REL 1e-4f

/* Fails to compile if the analysis window and the FFT size drift apart. */
typedef char cv_fft_size_check[CV_WIN == CV_FFT_SIZE ? 1 : -1];

const unsigned char cv_band_edge[CV_BANDS + 1] = {
    3, 5, 7, 9, 12, 15, 18, 22, 26, 31, 37,
    44, 52, 62, 74, 88, 105, 125, 154, 192, 243,
};

void cv_frontend_reset(cv_frontend *fe)
{
    const double pi = 3.14159265358979323846;
    double w0 = 2.0 * pi * HP_HZ / CV_SAMPLE_RATE;
    double alpha = sin(w0) * sqrt(0.5); /* Butterworth: Q = 1/sqrt(2) */
    double a0 = 1.0 + alpha, energy = 0.0;
    int i;

    memset(fe, 0, sizeof(*fe));
    cv_fft_init(&fe->fft);
    for (i = 0; i < CV_WIN; i++) {
        double w = 0.5 - 0.5 * cos(2.0 * pi * i / CV_WIN);
        fe->window[i] = (float)w;
        energy += w * w;
    }
    fe->scale = (float)(2.0 / (CV_WIN * energy));
    fe->b0 = (float)((1.0 + cos(w0)) / (2.0 * a0));
    fe->a1 = (float)(-2.0 * cos(w0) / a0);
    fe->a2 = (float)((1.0 - alpha) / a0);
}

void cv_frontend_run(cv_frontend *fe, const int16_t in[CV_FRAME],
                     cv_spectrum *out)
{
    float buf[CV_WIN];
    const float *re = out->re, *im = out->im;
    float *newest = fe->history + CV_WIN - CV_FRAME;
    float floor = 0.0f;
    int i, b;

    memmove(fe->history, fe->history + CV_FRAME,
            (CV_WIN - CV_FRAME) * sizeof(*fe->history));
    for (i = 0; i < CV_FRAME; i++) {
        float x = (float)in[i] / 32768.0f;
        float y = fe->b0 * x + fe->z1;
        fe->z1 = -2.0f * fe->b0 * x - fe->a1 * y + fe->z2;
        fe->z2 = fe->b0 * x - fe->a2 * y;
        newest[i] = y;
    }
    /* In digital silence the filter would decay into slow denormals. */
    if (fabsf(fe->z1) + fabsf(fe->z2) < 1e-20f)
        fe->z1 = fe->z2 = 0.0f;

    for (i = 0; i < CV_WIN; i++)
        buf[i] = fe->history[i] * fe->window[i];
    cv_fft_real(&fe->fft, buf, out->re, out->im);
    for (i = 0; i < CV_BINS; i++) {
        out->power[i] = fe->scale * (re[i] * re[i] + im[i] * im[i]);
        floor += out->power[i];
    }
    floor *= FLOOR_REL / CV_BINS;
    for (i = 0; i < CV_BINS; i++)
        out->power[i] += floor;

    for (b = 0; b < CV_BANDS; b++) {
        float sum = 0.0f;
        for (i = cv_band_edge[b]; i < cv_band_edge[b + 1]; i++)
            sum += out->power[i];
        out->band[b] = sum;
    }
}
