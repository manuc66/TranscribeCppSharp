#include <math.h>
#include <string.h>

#include "l2/shape.h"

#define CEP_FLOOR 1e-3f  /* of the mean band: 30 dB down */
#define SPEED_MAX 4.0f

void cv_shape_reset(cv_shape_state *s)
{
    int b, k;

    memset(s, 0, sizeof(*s));
    for (k = 0; k < CV_CEP; k++)
        for (b = 0; b < CV_BANDS; b++) /* sqrt(2 / CV_BANDS) * cos(...) */
            s->basis[k][b] = 0.31622777f * cosf(3.14159265f * (float)(k + 1) *
                                                ((float)b + 0.5f) / CV_BANDS);
    for (k = 1; k < CV_BINS; k++)
        s->log_hz[k] = logf((float)k * CV_SAMPLE_RATE / CV_WIN);
}

void cv_shape_run(cv_shape_state *s, const float power[CV_BINS],
                  const float band[CV_BANDS], cv_shape *out)
{
    float logs[CV_BANDS], floor = 1e-17f, all = 1e-17f, sum = 0.0f, d = 0.0f;
    float *past = s->past[s->head];
    int b, k;

    for (b = 0; b < CV_BANDS; b++)
        floor += CEP_FLOOR / CV_BANDS * band[b];
    for (b = 0; b < CV_BANDS; b++)
        logs[b] = logf(band[b] + floor);
    for (k = 0; k < CV_CEP; k++) {
        float c = 0.0f;
        for (b = 0; b < CV_BANDS; b++)
            c += logs[b] * s->basis[k][b];
        out->cep[k] = c;
        d += (out->cep[k] - past[k]) * (out->cep[k] - past[k]);
    }
    d = s->seen < CV_CEP_LAG ? 0.0f : sqrtf(d / CV_CEP);
    out->speed = d < SPEED_MAX ? d : SPEED_MAX;
    memcpy(past, out->cep, sizeof(out->cep));
    s->head = (s->head + 1) % CV_CEP_LAG;
    s->seen += s->seen < CV_CEP_LAG;

    for (k = CV_BIN(94); k < CV_BIN(7600); k++) {
        all += power[k];
        sum += power[k] * s->log_hz[k];
    }
    out->centroid = sum / all;
}
