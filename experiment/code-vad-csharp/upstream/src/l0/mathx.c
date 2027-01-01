#include <math.h>

#include "l0/mathx.h"

/* Tunable: chosen with the dev split in Phase 1. */
#define PRESENCE_SLOPE 3.0f
#define PRESENCE_MID 0.5f

float cv_power_db(float power)
{
    return 10.0f * log10f(power + 1e-15f);
}

float cv_logistic(float x)
{
    return 1.0f / (1.0f + expf(-x));
}

float cv_evidence(float llr)
{
    return llr > 0.0f ? logf(1.0f + llr) : 0.0f;
}

float cv_presence(float llr)
{
    float evidence = cv_evidence(llr), none, q;
    if (evidence <= 0.0f)
        return 0.0f;
    none = cv_logistic(-PRESENCE_SLOPE * PRESENCE_MID);
    q = cv_logistic(PRESENCE_SLOPE * (evidence - PRESENCE_MID));
    q = q > none ? (q - none) / (1.0f - none) : 0.0f;
    /* Squared: steady noise reads a few hundredths, which over many seconds is
     * enough to be learned as if it were the sound. */
    return q * q;
}
