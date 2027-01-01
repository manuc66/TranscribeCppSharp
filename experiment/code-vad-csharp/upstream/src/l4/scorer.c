#include <math.h>

#include "l4/scorer.h"

#define CLIP 4.0f /* standard deviations */

/* fit.py: begin */
static const float mean[CV_CUES - CV_KIND_CUES] = {2.29023f, 2.0243f, 1.26372f, 1.56055f, 1.32615f, -11.946f, 9.41634f};
static const float per_sd[CV_CUES - CV_KIND_CUES] = {0.386504f, 0.430763f, 0.859855f, 0.872222f, 0.952042f, 0.0814398f, 0.0619403f};
static const float active[CV_CUES - CV_KIND_CUES] = {0.385795f, -0.835005f, 1.03847f, 0.884341f, 0.782666f, 0.391727f, 0.417223f};
#define ACTIVE_BIAS 0.470627f
/* fit.py: end */

static float standard(const float cue[CV_CUES], int i)
{
    float z = (cue[i] - mean[i - CV_KIND_CUES]) * per_sd[i - CV_KIND_CUES];
    return z > CLIP ? CLIP : z < -CLIP ? -CLIP : z;
}

float cv_active(const float cue[CV_CUES])
{
    float sum = ACTIVE_BIAS;
    int i;
    for (i = CV_KIND_CUES; i < CV_CUES; i++)
        sum += active[i - CV_KIND_CUES] * standard(cue, i);
    return sum;
}
