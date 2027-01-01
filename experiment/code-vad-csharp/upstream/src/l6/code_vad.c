/* Public C ABI: owns the state and wires L1..L5 together. */
#include <math.h>
#include <stdlib.h>
#include <string.h>

#include "code_vad.h"
#include "l0/mathx.h"
#include "l0/types.h"
#include "l1/frontend.h"
#include "l2/pitch.h"
#include "l2/shape.h"
#include "l2/spectral.h"
#include "l2/stm.h"
#include "l3/activity.h"
#include "l3/context.h"
#include "l3/logit_ctx.h"
#include "l3/noise_floor.h"
#include "l3/texture.h"
#include "l3/views.h"
#include "l4/head.h"
#include "l4/scorer.h"
#include "l5/temporal.h"

/* Fails to compile if the public and internal frame sizes drift apart. */
typedef char cv_frame_size_check[CODE_VAD_FRAME_SAMPLES == CV_FRAME ? 1 : -1];
/* ...and if the model's combiner does not read exactly the logit context. */
typedef char cv_context_size_check[CV_M5_N == CV_LC_N ? 1 : -1];
/* ...or if the views do not see exactly the scorer and STM cues. */
typedef char cv_views_size_check[CV_CUES + STM_K == CV_HD_CUES + 1 ? 1 : -1];

struct code_vad {
    cv_frontend frontend;
    cv_pitch_state pitch;
    cv_shape_state shape;
    cv_spectral_state spectral;
    cv_noise_floor noise;
    cv_activity_state activity;
    cv_context context;
    cv_texture texture;
    cv_temporal temporal;
    cv_stm stm;
    cv_views views;
    cv_logit_ctx ctx;
    float presence; /* this frame's, for STM and the views */
    int active_run; /* U3 onset ramp: active frames, capped; one back per quiet frame */
};

/* C99 has no max_align_t; this union stands in for it. */
typedef union {
    long long ll;
    long double ld;
    void *p;
} cv_max_align;

struct cv_align_probe {
    char c;
    cv_max_align a;
};

size_t code_vad_state_size(void)
{
    return sizeof(code_vad);
}

code_vad *code_vad_init(void *mem, size_t mem_size)
{
    code_vad *vad = mem;
    if (!mem || mem_size < sizeof(*vad) ||
        (uintptr_t)mem % offsetof(struct cv_align_probe, a) != 0)
        return NULL;
    code_vad_reset(vad);
    return vad;
}

code_vad *code_vad_create(void)
{
    void *mem = malloc(sizeof(code_vad));
    return mem ? code_vad_init(mem, sizeof(code_vad)) : NULL;
}

void code_vad_destroy(code_vad *vad)
{
    free(vad);
}

void code_vad_reset(code_vad *vad)
{
    memset(vad, 0, sizeof(*vad)); /* padding too: no byte survives */
    cv_frontend_reset(&vad->frontend);
    cv_pitch_reset(&vad->pitch);
    cv_shape_reset(&vad->shape);
    cv_spectral_reset(&vad->spectral);
    cv_noise_floor_reset(&vad->noise);
    cv_activity_reset(&vad->activity);
    cv_context_reset(&vad->context);
    cv_texture_reset(&vad->texture);
    cv_temporal_reset(&vad->temporal);
    cv_stm_reset(&vad->stm);
    cv_views_reset(&vad->views);
    cv_logit_ctx_reset(&vad->ctx);
}

static float mean_of(const float *x, int n)
{
    float sum = 0.0f;
    int i;
    for (i = 0; i < n; i++)
        sum += x[i];
    return sum / (float)n;
}

/* L1..L3: everything the scorer sees of this frame. tools/dump_cues.c calls it
 * too, so that fits are made on exactly what ships. */
static void analyse(code_vad *vad, const int16_t frame[CV_FRAME],
                    float cue[CV_CUES])
{
    /* The coefficients, and signals, that earned their place: eval/m2/loo.py. */
    static const unsigned char fast_used[CV_FAST_USED] = {0, 1, 2, 3};
    static const unsigned char dev_used[CV_DEV_USED] = {
        1, 3, 5, 6, CV_CEP, CV_CEP + 2};
    const cv_texture *tx = &vad->texture;
    cv_spectrum spectrum;
    cv_pitch pitch;
    cv_shape shape;
    cv_spectral spectral;
    cv_rise rise;
    cv_activity act;
    int i;

    cv_frontend_run(&vad->frontend, frame, &spectrum);
    cv_pitch_run(&vad->pitch, &vad->frontend.fft, &spectrum, &pitch);
    cv_shape_run(&vad->shape, spectrum.power, spectrum.band, &shape);
    cv_spectral_run(&vad->spectral, spectrum.power, &spectral);
    cv_noise_floor_update(&vad->noise, spectrum.band, &pitch, &rise);
    vad->presence = cv_presence(rise.llr);
    cv_activity_update(&vad->activity, rise.llr, rise.snr, rise.level_db, &act);
    cv_context_update(&vad->context, rise.llr, &pitch);
    cv_texture_update(&vad->texture, rise.llr, &pitch, &shape, &spectral);

    cue[CV_CUE_EVIDENCE] = act.active[CV_AC_EVIDENCE];
    cue[CV_CUE_GLIDE] = vad->context.glide;
    memcpy(cue + CV_CUE_TRACK, tx->track, sizeof(tx->track));
    for (i = 0; i < CV_FAST_USED; i++)
        cue[CV_CUE_FAST + i] = tx->fast[fast_used[i]];
    cue[CV_CUE_MEAN_VOICING] = tx->mean[CV_CEP + 1];
    cue[CV_CUE_MEAN_FLUX] = tx->mean[CV_CEP + 2];
    for (i = 0; i < CV_DEV_USED; i++)
        cue[CV_CUE_DEV + i] = 0.5f * logf(tx->var[dev_used[i]] + 1e-4f);
    cue[CV_CUE_DEPTH] = act.depth;
    cue[CV_CUE_DEPTH_SPREAD] = act.depth_spread;
    cue[CV_CUE_DUTY] = act.duty;
    cue[CV_CUE_SNR] = mean_of(rise.snr + 3, 13);
    cue[CV_CUE_SNR_HIGH] = mean_of(rise.snr + 12, 8);
    cue[CV_CUE_SPEED] = shape.speed;
    cue[CV_CUE_VOICING] = pitch.voicing;

    memcpy(cue + CV_CUE_ACTIVE, act.active, sizeof(act.active));
}

/* L2..L4 of the AVA head: log-odds that the sound is talking, whatever its
 * level. Call after analyse() on the same frame. The U3 (singing, laughter)
 * veto is off for the first CV_RAMP_T0 active frames after a start, reset or
 * quiet spell, and full CV_RAMP_LEN frames later: singing and laughter are
 * sustained, onsets are not. */
static float kind_of(code_vad *vad, const int16_t frame[CV_FRAME], const float cue[CV_CUES])
{
    float all[CV_HD_CUES + 1], v[CV_HD_FEATS], c[CV_LC_N], logit, g;
    cv_head1 o;

    memcpy(all, cue, CV_CUES * sizeof(float));
    cv_stm_run(&vad->stm, &vad->frontend.fft, frame, vad->presence, all + CV_CUES);
    cv_views_update(&vad->views, all, vad->presence, v);
    cv_head_stage1(v, &o);
    cv_logit_ctx_update(&vad->ctx, o.logit, c);
    logit = cv_head_stage2(c);
    if (vad->presence > 0.3f || logit > 0.0f)
        vad->active_run += vad->active_run < CV_RAMP_T0 + CV_RAMP_LEN;
    else
        vad->active_run -= vad->active_run > 0;
    g = (float)(vad->active_run - CV_RAMP_T0) / CV_RAMP_LEN;
    g = g < 0.0f ? 0.0f : g > 1.0f ? 1.0f : g;
    return logit + g * o.penalty;
}

float code_vad_push_frame(code_vad *vad,
                          const int16_t frame[CODE_VAD_FRAME_SAMPLES],
                          int *is_speech)
{
    float cue[CV_CUES], prob;
    int decision;

    analyse(vad, frame, cue);
    prob = cv_temporal_update(&vad->temporal, kind_of(vad, frame, cue), cv_active(cue),
                              &decision);
    if (is_speech)
        *is_speech = decision;
    return prob;
}
