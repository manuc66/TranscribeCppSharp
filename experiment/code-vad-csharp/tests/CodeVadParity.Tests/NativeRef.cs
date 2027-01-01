using System.Runtime.InteropServices;

namespace CodeVadParity.Tests;

/// <summary>P/Invoke surface of the C reference shim (native/parity.c).</summary>
internal static unsafe class NativeRef
{
    private const string Lib = "code_vad_parity";

    [DllImport(Lib)] internal static extern nuint cvp_sizeof_fft();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_frontend();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_pitch_state();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_shape_state();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_spectral_state();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_stm();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_noise_floor();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_context();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_texture();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_views();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_activity_state();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_logit_ctx();
    [DllImport(Lib)] internal static extern nuint cvp_sizeof_temporal();

    [DllImport(Lib)] internal static extern float cvp_power_db(float power);
    [DllImport(Lib)] internal static extern float cvp_logistic(float x);
    [DllImport(Lib)] internal static extern float cvp_evidence(float llr);
    [DllImport(Lib)] internal static extern float cvp_presence(float llr);

    [DllImport(Lib)] internal static extern void cvp_fft_init(void* f);
    [DllImport(Lib)] internal static extern void cvp_fft_real(void* f, float* x, float* re, float* im);
    [DllImport(Lib)] internal static extern void cvp_fft_tables(void* f, float* cosT, float* sinT);

    [DllImport(Lib)] internal static extern void cvp_frontend_reset(void* fe);
    [DllImport(Lib)] internal static extern void cvp_frontend_run(
        void* fe, short* input, float* re, float* im, float* power, float* band);

    [DllImport(Lib)] internal static extern void cvp_pitch_reset(void* s);
    [DllImport(Lib)] internal static extern void cvp_pitch_run(
        void* s, void* fft, float* spRe, float* spIm, float* spPower, float* spBand,
        float* voicing, int* glide, int* held, int* voiced, float* misfit, float* misfitIn, float* fit);

    [DllImport(Lib)] internal static extern void cvp_shape_reset(void* s);
    [DllImport(Lib)] internal static extern void cvp_shape_run(
        void* s, float* power, float* band, float* cep, float* centroid, float* speed);

    [DllImport(Lib)] internal static extern void cvp_spectral_reset(void* s);
    [DllImport(Lib)] internal static extern void cvp_spectral_run(void* s, float* power, float* fluxDb);

    [DllImport(Lib)] internal static extern void cvp_stm_reset(void* s);
    [DllImport(Lib)] internal static extern void cvp_stm_run(
        void* s, void* fft, short* frame, float presence, float* output);

    [DllImport(Lib)] internal static extern void cvp_noise_floor_reset(void* nf);
    [DllImport(Lib)] internal static extern void cvp_noise_floor_update(
        void* nf, float* band, float voicing, int glide, int held,
        float* llr, float* snr, float* levelDb, float* gap);

    [DllImport(Lib)] internal static extern void cvp_context_reset(void* c);
    [DllImport(Lib)] internal static extern void cvp_context_update(
        void* c, float llr, int glide, float* glideOut);

    [DllImport(Lib)] internal static extern void cvp_texture_reset(void* t);
    [DllImport(Lib)] internal static extern void cvp_texture_update(
        void* t, float llr, float voicing, int voiced, float misfit, float misfitIn, float fit,
        float* cep, float centroid, float speed, float fluxDb,
        float* track, float* fast, float* mean, float* var);

    [DllImport(Lib)] internal static extern void cvp_views_reset(void* s);
    [DllImport(Lib)] internal static extern void cvp_views_update(
        void* s, float* cue, float presence, float* v);

    [DllImport(Lib)] internal static extern void cvp_activity_reset(void* s);
    [DllImport(Lib)] internal static extern void cvp_activity_update(
        void* s, float llr, float* snr, float levelDb,
        float* active, float* depth, float* depthSpread, float* duty);

    [DllImport(Lib)] internal static extern void cvp_logit_ctx_reset(void* c);
    [DllImport(Lib)] internal static extern void cvp_logit_ctx_update(void* c, float l, float* output);

    [DllImport(Lib)] internal static extern void cvp_head_stage1(float* v, float* logit, float* penalty);
    [DllImport(Lib)] internal static extern float cvp_head_stage2(float* ctx);
    [DllImport(Lib)] internal static extern float cvp_active(float* cue);

    [DllImport(Lib)] internal static extern void cvp_temporal_reset(void* t);
    [DllImport(Lib)] internal static extern float cvp_temporal_update(
        void* t, float kind, float active, int* decision);

    [DllImport(Lib)] internal static extern nuint cvp_code_vad_size();
    [DllImport(Lib)] internal static extern void* cvp_code_vad_init(void* mem);
    [DllImport(Lib)] internal static extern void* cvp_code_vad_create();
    [DllImport(Lib)] internal static extern void cvp_code_vad_destroy(void* v);
    [DllImport(Lib)] internal static extern void cvp_code_vad_reset(void* v);
    [DllImport(Lib)] internal static extern float cvp_code_vad_push_frame(void* v, short* frame, int* isSpeech);
}

internal sealed unsafe class NativeBuffer : IDisposable
{
    internal readonly void* Pointer;

    internal NativeBuffer(nuint size)
    {
        Pointer = (void*)Marshal.AllocHGlobal((nint)Math.Max((nuint)1, size));
        new Span<byte>(Pointer, (int)size).Clear();
    }

    public void Dispose()
    {
        Marshal.FreeHGlobal((nint)Pointer);
    }
}
