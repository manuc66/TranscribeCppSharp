#include <math.h>

#include "l0/fft.h"

#define HALF (CV_FFT_SIZE / 2)

void cv_fft_init(cv_fft *f)
{
    int k;
    for (k = 0; k < HALF; k++) {
        double a = -2.0 * 3.14159265358979323846 * k / CV_FFT_SIZE;
        f->cos_t[k] = (float)cos(a);
        f->sin_t[k] = (float)sin(a);
    }
}

void cv_fft_real(const cv_fft *f, const float x[CV_FFT_SIZE],
                 float re[CV_FFT_BINS], float im[CV_FFT_BINS])
{
    float zr[HALF], zi[HALF];
    int i, j = 0, k, len;

    /* Pack even/odd samples as one complex signal, in bit-reversed order. */
    for (i = 0; i < HALF; i++) {
        int bit = HALF >> 1;
        zr[j] = x[2 * i];
        zi[j] = x[2 * i + 1];
        while (j & bit) {
            j ^= bit;
            bit >>= 1;
        }
        j |= bit;
    }

    for (len = 2; len <= HALF; len <<= 1) {
        int step = CV_FFT_SIZE / len;
        for (i = 0; i < HALF; i += len) {
            for (k = 0; k < len / 2; k++) {
                float wr = f->cos_t[k * step], wi = f->sin_t[k * step];
                int a = i + k, b = a + len / 2;
                float tr = zr[b] * wr - zi[b] * wi;
                float ti = zr[b] * wi + zi[b] * wr;
                zr[b] = zr[a] - tr;
                zi[b] = zi[a] - ti;
                zr[a] += tr;
                zi[a] += ti;
            }
        }
    }

    /* Split the packed transform into the spectrum of the real signal. */
    re[0] = zr[0] + zi[0];
    im[0] = 0.0f;
    re[HALF] = zr[0] - zi[0];
    im[HALF] = 0.0f;
    for (k = 1; k < HALF; k++) {
        float er = 0.5f * (zr[k] + zr[HALF - k]);
        float ei = 0.5f * (zi[k] - zi[HALF - k]);
        float orr = 0.5f * (zi[k] + zi[HALF - k]);
        float oi = -0.5f * (zr[k] - zr[HALF - k]);
        re[k] = er + orr * f->cos_t[k] - oi * f->sin_t[k];
        im[k] = ei + orr * f->sin_t[k] + oi * f->cos_t[k];
    }
}
