/* 512-point FFT of a real signal (radix-2, 256-point complex core). */
#ifndef CV_L0_FFT_H
#define CV_L0_FFT_H

#define CV_FFT_SIZE 512
#define CV_FFT_BINS (CV_FFT_SIZE / 2 + 1)

/* Twiddle factors exp(-2 pi i k / CV_FFT_SIZE), filled in by cv_fft_init. */
typedef struct {
    float cos_t[CV_FFT_SIZE / 2], sin_t[CV_FFT_SIZE / 2];
} cv_fft;

void cv_fft_init(cv_fft *f);
/* Bins 0..CV_FFT_SIZE/2 of the DFT of x. No heap; re, im and x must not
 * overlap. */
void cv_fft_real(const cv_fft *f, const float x[CV_FFT_SIZE],
                 float re[CV_FFT_BINS], float im[CV_FFT_BINS]);

#endif
