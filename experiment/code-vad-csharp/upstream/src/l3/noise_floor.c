#include <math.h>
#include <string.h>

#include "l0/mathx.h"
#include "l3/noise_floor.h"

/* Fixed design constants: set by the signal format or on synthetic signals,
 * never on the dev split. */
#define WARMUP 2           /* frames while the analysis window is mostly empty */
#define NOISE_MIN 1e-12f   /* about -120 dBFS per band: int16 rounding noise */
#define SILENT 1e-11f      /* frame power of digital silence: 0.1 LSB RMS */
#define VOICED 0.4f        /* pure noise exceeds it one frame in a hundred */
#define VOICED_HEADROOM 10.0f /* a voiced start is taken as 10 dB above noise */
#define START_SPREAD 2.0f  /* median mean/minimum of 200 ms of noise is 1.85 */
#define EVEN_FRAMES 20     /* 200 ms */
#define EVEN_GAP 0.20f     /* noise after a step, white to brown: p99 0.14, max 0.18 */
#define EVEN_LOG 0.6931f   /* a rise of at least 3 dB */
#define EVEN_LIFT 10.0f    /* follow at most 10 dB at once */
/* Tunable: chosen with the dev split in Phase 1. */
#define BOOTSTRAP 20       /* unvoiced frames that settle the first estimate */
#define SMOOTHING 0.5f     /* of band power, before the minimum search */
#define NOISE_KEEP 0.98f   /* noise recursion when speech is absent */
#define MIN_BIAS 1.5f      /* mean / minimum of the smoothed noise power */
#define DD_KEEP 0.85f      /* decision-directed weight on the last frame; Phase 2 */
#define XI_MIN 0.03f
#define GAMMA_MAX 1000.0f
#define LLR_MAX 20.0f
#define SNR_MAX 1e4f
#define PRESENT_LLR 0.5f   /* a band this likely to hold speech stops adapting */

void cv_noise_floor_reset(cv_noise_floor *nf)
{
    memset(nf, 0, sizeof(*nf));
}

/* Lowest smoothed power of band b over the last 1.28 s. */
static float window_minimum(const cv_noise_floor *nf, int b)
{
    float m = nf->current[b];
    int i;
    for (i = 0; i < nf->filled; i++)
        m = nf->minimum[i][b] < m ? nf->minimum[i][b] : m;
    return m;
}

/* The startup estimate for band b: the mean of the unvoiced frames, held near
 * the quietest frame so far; before any unvoiced frame, well below it. */
static float first_estimate(const cv_noise_floor *nf, int b)
{
    float quietest = window_minimum(nf, b), most;
    if (!nf->unvoiced)
        return quietest / VOICED_HEADROOM;
    most = START_SPREAD * quietest;
    return nf->mean[b] < most ? nf->mean[b] : most;
}

/* One band: its log likelihood ratio, then the noise update. `starting` is set
 * until the first estimate has settled; `learn` if this frame goes into it;
 * `gliding` if its pitch moves as a talking voice does. */
static float update_band(cv_noise_floor *nf, int b, float p, int starting,
                         int learn, int gliding)
{
    float gamma, xi, gain, llr, keep, low;

    nf->smooth[b] = SMOOTHING * nf->smooth[b] + (1.0f - SMOOTHING) * p;
    if (nf->smooth[b] < nf->current[b])
        nf->current[b] = nf->smooth[b];
    if (learn)
        nf->mean[b] += (p - nf->mean[b]) / (float)nf->unvoiced;
    if (starting)
        nf->noise[b] = first_estimate(nf, b);
    if (nf->noise[b] < NOISE_MIN)
        nf->noise[b] = NOISE_MIN;

    gamma = p / nf->noise[b];
    gamma = gamma > GAMMA_MAX ? GAMMA_MAX : gamma;
    xi = DD_KEEP * nf->clean[b] +
         (1.0f - DD_KEEP) * (gamma > 1.0f ? gamma - 1.0f : 0.0f);
    xi = xi < XI_MIN ? XI_MIN : xi;
    gain = xi / (1.0f + xi);
    llr = gamma * gain - logf(1.0f + xi);
    llr = llr > LLR_MAX ? LLR_MAX : llr;
    nf->clean[b] = gamma * gain * gain;

    if (!starting) {
        /* Adapt where speech is improbable. */
        keep = NOISE_KEEP + (1.0f - NOISE_KEEP) *
                                cv_logistic(2.0f * (llr - PRESENT_LLR));
        /* A voice's power is mostly speech: do not rise towards it, or the
         * weaker frames that follow drown. A held note is not frozen. */
        if (gliding && p > nf->noise[b])
            keep = 1.0f;
        nf->noise[b] = keep * nf->noise[b] + (1.0f - keep) * p;
        /* The floor cannot sit below what the last 1.28 s never went under:
         * that means the noise itself rose. */
        if (nf->filled == CV_MIN_SUBWINDOWS) {
            low = window_minimum(nf, b) * MIN_BIAS;
            if (nf->noise[b] < low)
                nf->noise[b] = low;
        }
    }
    return llr;
}

/* What a rise of the power to g times the noise is worth as evidence: the log
 * likelihood ratio at the best-fitting speech power. */
static float rise_evidence(float g)
{
    return g > 1.0f ? g - 1.0f - logf(g) : 0.0f;
}

/* Jensen gap of rise_evidence over the FFT bins: exactly 0 when every band
 * rises by the same factor, whatever the factor. Works on unclamped ratios, or a
 * loud even step would look uneven. Also the mean log ratio. */
static float unevenness(const cv_noise_floor *nf, const float band[CV_BANDS],
                        float *mean_log)
{
    float each = 0.0f, mean = 0.0f;
    int b;

    *mean_log = 0.0f;
    for (b = 0; b < CV_BANDS; b++) {
        float w = (float)(cv_band_edge[b + 1] - cv_band_edge[b]) /
                  (float)(cv_band_edge[CV_BANDS] - cv_band_edge[0]);
        float g = band[b] / nf->noise[b];
        each += w * rise_evidence(g);
        mean += w * g;
        *mean_log += w * logf(g + 1e-20f);
    }
    each -= rise_evidence(mean);
    return each > 0.0f ? each : 0.0f;
}

/* All bands up by one factor for 200 ms: scale the noise by it, and let the
 * open sub-window forget the quieter past. */
static void follow_even_rise(cv_noise_floor *nf, float gap, float mean_log)
{
    float lift;
    int b;

    if (gap >= EVEN_GAP || mean_log <= EVEN_LOG) {
        nf->even = 0;
        nf->even_log = 0.0f;
        return;
    }
    nf->even_log += mean_log;
    if (++nf->even < EVEN_FRAMES)
        return;
    lift = expf(nf->even_log / EVEN_FRAMES);
    lift = lift > EVEN_LIFT ? EVEN_LIFT : lift;
    for (b = 0; b < CV_BANDS; b++)
        nf->noise[b] *= lift;
    memcpy(nf->current, nf->smooth, sizeof(nf->current));
    nf->even = 0;
    nf->even_log = 0.0f;
}

void cv_noise_floor_update(cv_noise_floor *nf, const float band[CV_BANDS],
                           const cv_pitch *pitch, cv_rise *out)
{
    float total = 0.0f, mean_log = 0.0f, level = 0.0f;
    int b, starting, learn;

    memset(out, 0, sizeof(*out));
    for (b = 0; b < CV_BANDS; b++) {
        total += band[b];
        level += b >= 3 && b < 16 ? band[b] : 0.0f;
    }
    out->level_db = cv_power_db(level);
    starting = nf->unvoiced < BOOTSTRAP && nf->filled < CV_MIN_SUBWINDOWS;
    /* Digital silence says nothing about the noise. Before the first estimate
     * has settled, it means the stream has not really begun: start over. */
    if (starting && total < SILENT) {
        cv_noise_floor_reset(nf);
        return;
    }
    if (nf->frames < WARMUP) {
        nf->frames++;
        return;
    }
    if (nf->frames == WARMUP) { /* first frame with a usable window */
        nf->frames++;
        memcpy(nf->smooth, band, sizeof(nf->smooth));
        memcpy(nf->current, band, sizeof(nf->current));
    }

    /* Voiced: more harmonic than noise gets, or continuing a pitch. */
    learn = starting && pitch->voicing < VOICED && !pitch->glide && !pitch->held;
    nf->unvoiced += learn;

    if (!starting)
        out->gap = unevenness(nf, band, &mean_log);
    for (b = 0; b < CV_BANDS; b++) {
        float llr =
            update_band(nf, b, band[b], starting, learn, pitch->glide);
        if (b >= CV_LLR_BAND_LO && b < CV_LLR_BAND_HI)
            out->llr += llr;
        out->snr[b] = band[b] / nf->noise[b];
        out->snr[b] = logf(1.0f + (out->snr[b] < SNR_MAX ? out->snr[b] : SNR_MAX));
    }
    out->llr /= CV_LLR_BAND_HI - CV_LLR_BAND_LO;
    if (!starting)
        follow_even_rise(nf, out->gap, mean_log);

    if (++nf->phase == CV_MIN_SUBFRAMES) {
        nf->phase = 0;
        memcpy(nf->minimum[nf->slot], nf->current, sizeof(nf->current));
        memcpy(nf->current, nf->smooth, sizeof(nf->current));
        nf->slot = (nf->slot + 1) % CV_MIN_SUBWINDOWS;
        if (nf->filled < CV_MIN_SUBWINDOWS)
            nf->filled++;
    }
}
