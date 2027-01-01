/* Parity shim: exports the upstream C functions with flat signatures so the
 * .NET test project can call them over P/Invoke. The implementation of every
 * function is the original code in upstream/src; this file only copies structs
 * in and out. */
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#include "code_vad.h"
#include "l0/fft.h"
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

size_t cvp_sizeof_fft(void) { return sizeof(cv_fft); }
size_t cvp_sizeof_frontend(void) { return sizeof(cv_frontend); }
size_t cvp_sizeof_pitch_state(void) { return sizeof(cv_pitch_state); }
size_t cvp_sizeof_shape_state(void) { return sizeof(cv_shape_state); }
size_t cvp_sizeof_spectral_state(void) { return sizeof(cv_spectral_state); }
size_t cvp_sizeof_stm(void) { return sizeof(cv_stm); }
size_t cvp_sizeof_noise_floor(void) { return sizeof(cv_noise_floor); }
size_t cvp_sizeof_context(void) { return sizeof(cv_context); }
size_t cvp_sizeof_texture(void) { return sizeof(cv_texture); }
size_t cvp_sizeof_views(void) { return sizeof(cv_views); }
size_t cvp_sizeof_activity_state(void) { return sizeof(cv_activity_state); }
size_t cvp_sizeof_logit_ctx(void) { return sizeof(cv_logit_ctx); }
size_t cvp_sizeof_temporal(void) { return sizeof(cv_temporal); }

float cvp_power_db(float power) { return cv_power_db(power); }
float cvp_logistic(float x) { return cv_logistic(x); }
float cvp_evidence(float llr) { return cv_evidence(llr); }
float cvp_presence(float llr) { return cv_presence(llr); }

void cvp_fft_init(void *f) { cv_fft_init((cv_fft *)f); }
void cvp_fft_real(const void *f, const float *x, float *re, float *im)
{
    cv_fft_real((const cv_fft *)f, x, re, im);
}
void cvp_fft_tables(const void *f, float *cos_t, float *sin_t)
{
    const cv_fft *fft = (const cv_fft *)f;
    memcpy(cos_t, fft->cos_t, sizeof(fft->cos_t));
    memcpy(sin_t, fft->sin_t, sizeof(fft->sin_t));
}

void cvp_frontend_reset(void *fe) { cv_frontend_reset((cv_frontend *)fe); }
void cvp_frontend_run(void *fe, const int16_t *in, float *re, float *im,
                      float *power, float *band)
{
    cv_spectrum sp;
    cv_frontend_run((cv_frontend *)fe, in, &sp);
    memcpy(re, sp.re, sizeof(sp.re));
    memcpy(im, sp.im, sizeof(sp.im));
    memcpy(power, sp.power, sizeof(sp.power));
    memcpy(band, sp.band, sizeof(sp.band));
}

void cvp_pitch_reset(void *s) { cv_pitch_reset((cv_pitch_state *)s); }
void cvp_pitch_run(void *s, const void *fft, const float *sp_re, const float *sp_im,
                   const float *sp_power, const float *sp_band,
                   float *voicing, int *glide, int *held, int *voiced,
                   float *misfit, float *misfit_in, float *fit)
{
    cv_spectrum sp;
    cv_pitch out;
    memcpy(sp.re, sp_re, sizeof(sp.re));
    memcpy(sp.im, sp_im, sizeof(sp.im));
    memcpy(sp.power, sp_power, sizeof(sp.power));
    memcpy(sp.band, sp_band, sizeof(sp.band));
    cv_pitch_run((cv_pitch_state *)s, (const cv_fft *)fft, &sp, &out);
    *voicing = out.voicing;
    *glide = out.glide;
    *held = out.held;
    *voiced = out.voiced;
    *misfit = out.misfit;
    *misfit_in = out.misfit_in;
    *fit = out.fit;
}

void cvp_shape_reset(void *s) { cv_shape_reset((cv_shape_state *)s); }
void cvp_shape_run(void *s, const float *power, const float *band,
                   float *cep, float *centroid, float *speed)
{
    cv_shape out;
    cv_shape_run((cv_shape_state *)s, power, band, &out);
    memcpy(cep, out.cep, sizeof(out.cep));
    *centroid = out.centroid;
    *speed = out.speed;
}

void cvp_spectral_reset(void *s) { cv_spectral_reset((cv_spectral_state *)s); }
void cvp_spectral_run(void *s, const float *power, float *flux_db)
{
    cv_spectral out;
    cv_spectral_run((cv_spectral_state *)s, power, &out);
    *flux_db = out.flux_db;
}

void cvp_stm_reset(void *s) { cv_stm_reset((cv_stm *)s); }
void cvp_stm_run(void *s, const void *fft, const int16_t *frame, float presence, float *out)
{
    cv_stm_run((cv_stm *)s, (const cv_fft *)fft, frame, presence, out);
}

void cvp_noise_floor_reset(void *nf) { cv_noise_floor_reset((cv_noise_floor *)nf); }
void cvp_noise_floor_update(void *nf, const float *band, float voicing,
                            int glide, int held, float *llr, float *snr,
                            float *level_db, float *gap)
{
    cv_pitch pitch;
    cv_rise out;
    memset(&pitch, 0, sizeof(pitch));
    pitch.voicing = voicing;
    pitch.glide = glide;
    pitch.held = held;
    cv_noise_floor_update((cv_noise_floor *)nf, band, &pitch, &out);
    *llr = out.llr;
    memcpy(snr, out.snr, sizeof(out.snr));
    *level_db = out.level_db;
    *gap = out.gap;
}

void cvp_context_reset(void *c) { cv_context_reset((cv_context *)c); }
void cvp_context_update(void *c, float llr, int glide, float *glide_out)
{
    cv_pitch pitch;
    memset(&pitch, 0, sizeof(pitch));
    pitch.glide = glide;
    cv_context_update((cv_context *)c, llr, &pitch);
    *glide_out = ((cv_context *)c)->glide;
}

void cvp_texture_reset(void *t) { cv_texture_reset((cv_texture *)t); }
void cvp_texture_update(void *t, float llr, float voicing, int voiced,
                        float misfit, float misfit_in, float fit,
                        const float *cep, float centroid, float speed, float flux_db,
                        float *track, float *fast, float *mean, float *var)
{
    cv_pitch pitch;
    cv_shape shape;
    cv_spectral spectral;
    cv_texture *tx = (cv_texture *)t;
    memset(&pitch, 0, sizeof(pitch));
    memset(&shape, 0, sizeof(shape));
    memset(&spectral, 0, sizeof(spectral));
    pitch.voicing = voicing;
    pitch.voiced = voiced;
    pitch.misfit = misfit;
    pitch.misfit_in = misfit_in;
    pitch.fit = fit;
    memcpy(shape.cep, cep, sizeof(shape.cep));
    shape.centroid = centroid;
    shape.speed = speed;
    spectral.flux_db = flux_db;
    cv_texture_update(tx, llr, &pitch, &shape, &spectral);
    memcpy(track, tx->track, sizeof(tx->track));
    memcpy(fast, tx->fast, sizeof(tx->fast));
    memcpy(mean, tx->mean, sizeof(tx->mean));
    memcpy(var, tx->var, sizeof(tx->var));
}

void cvp_views_reset(void *s) { cv_views_reset((cv_views *)s); }
void cvp_views_update(void *s, const float *cue, float presence, float *v)
{
    cv_views_update((cv_views *)s, cue, presence, v);
}

void cvp_activity_reset(void *s) { cv_activity_reset((cv_activity_state *)s); }
void cvp_activity_update(void *s, float llr, const float *snr, float level_db,
                         float *active, float *depth, float *depth_spread, float *duty)
{
    cv_activity out;
    cv_activity_update((cv_activity_state *)s, llr, snr, level_db, &out);
    memcpy(active, out.active, sizeof(out.active));
    *depth = out.depth;
    *depth_spread = out.depth_spread;
    *duty = out.duty;
}

void cvp_logit_ctx_reset(void *c) { cv_logit_ctx_reset((cv_logit_ctx *)c); }
void cvp_logit_ctx_update(void *c, float l, float *out)
{
    cv_logit_ctx_update((cv_logit_ctx *)c, l, out);
}

void cvp_head_stage1(const float *v, float *logit, float *penalty)
{
    cv_head1 out;
    cv_head_stage1(v, &out);
    *logit = out.logit;
    *penalty = out.penalty;
}
float cvp_head_stage2(const float *ctx) { return cv_head_stage2(ctx); }
float cvp_active(const float *cue) { return cv_active(cue); }

void cvp_temporal_reset(void *t) { cv_temporal_reset((cv_temporal *)t); }
float cvp_temporal_update(void *t, float kind, float active, int *decision)
{
    return cv_temporal_update((cv_temporal *)t, kind, active, decision);
}

size_t cvp_code_vad_size(void) { return code_vad_state_size(); }
void *cvp_code_vad_init(void *mem) { return code_vad_init(mem, code_vad_state_size()); }
void *cvp_code_vad_create(void) { return code_vad_create(); }
void cvp_code_vad_destroy(void *v) { code_vad_destroy((code_vad *)v); }
void cvp_code_vad_reset(void *v) { code_vad_reset((code_vad *)v); }
float cvp_code_vad_push_frame(void *v, const int16_t *frame, int *is_speech)
{
    return code_vad_push_frame((code_vad *)v, frame, is_speech);
}
