#include <string.h>

#include "l0/mathx.h"
#include "l2/spectral.h"

void cv_spectral_reset(cv_spectral_state *s)
{
    memset(s, 0, sizeof(*s));
}

void cv_spectral_run(cv_spectral_state *s, const float power[CV_BINS],
                     cv_spectral *out)
{
    float flux = 0.0f;
    int i;

    for (i = 0; i < CV_SP_N; i++) {
        float db = cv_power_db(power[CV_SP_LO + i]);
        flux += s->seen && db > s->db[i] ? db - s->db[i] : 0.0f;
        s->db[i] = db;
    }
    s->seen = 1;
    out->flux_db = flux / CV_SP_N;
}
