#ifndef CV_L0_TYPES_H
#define CV_L0_TYPES_H

#define CV_SAMPLE_RATE 16000
#define CV_FRAME 160 /* 10 ms hop */
#define CV_WIN 512   /* 32 ms analysis window and FFT size */
#define CV_BINS (CV_WIN / 2 + 1)
#define CV_BANDS 20

/* Nearest FFT bin of a frequency in Hz (31.25 Hz spacing). */
#define CV_BIN(hz) (((hz) * CV_WIN + CV_SAMPLE_RATE / 2) / CV_SAMPLE_RATE)

#endif
