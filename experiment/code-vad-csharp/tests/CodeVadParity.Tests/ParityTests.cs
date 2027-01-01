using CodeVad;
using Xunit;

namespace CodeVadParity.Tests;

public sealed unsafe class ParityTests
{
    [Fact]
    public void MathX_MatchesC_Smoke()
    {
        float[] inputs = { -40f, -5f, -0.5f, 0f, 0.5f, 1f, 5f, 40f, 1000f };
        foreach (float x in inputs)
        {
            Check.BitsEqual(NativeRef.cvp_power_db(MathF.Abs(x) + 1e-6f), MathX.PowerDb(MathF.Abs(x) + 1e-6f), $"power_db({x})");
            Check.BitsEqual(NativeRef.cvp_logistic(x), MathX.Logistic(x), $"logistic({x})");
            Check.BitsEqual(NativeRef.cvp_evidence(x), MathX.Evidence(x), $"evidence({x})");
            Check.BitsEqual(NativeRef.cvp_presence(x), MathX.Presence(x), $"presence({x})");
        }
    }

    [Fact]
    public void Pipeline_MatchesC()
    {
        short[][] frames = Signal.Frames(360);
        using var feBuf = new NativeBuffer(NativeRef.cvp_sizeof_frontend());
        using var fftBuf = new NativeBuffer(NativeRef.cvp_sizeof_fft());
        using var pitchBuf = new NativeBuffer(NativeRef.cvp_sizeof_pitch_state());
        using var shapeBuf = new NativeBuffer(NativeRef.cvp_sizeof_shape_state());
        using var spectralBuf = new NativeBuffer(NativeRef.cvp_sizeof_spectral_state());
        using var noiseBuf = new NativeBuffer(NativeRef.cvp_sizeof_noise_floor());
        using var activityBuf = new NativeBuffer(NativeRef.cvp_sizeof_activity_state());
        using var contextBuf = new NativeBuffer(NativeRef.cvp_sizeof_context());
        using var textureBuf = new NativeBuffer(NativeRef.cvp_sizeof_texture());
        using var temporalBuf = new NativeBuffer(NativeRef.cvp_sizeof_temporal());
        using var stmBuf = new NativeBuffer(NativeRef.cvp_sizeof_stm());
        using var viewsBuf = new NativeBuffer(NativeRef.cvp_sizeof_views());
        using var logitBuf = new NativeBuffer(NativeRef.cvp_sizeof_logit_ctx());

        NativeRef.cvp_frontend_reset(feBuf.Pointer);
        NativeRef.cvp_fft_init(fftBuf.Pointer);
        NativeRef.cvp_pitch_reset(pitchBuf.Pointer);
        NativeRef.cvp_shape_reset(shapeBuf.Pointer);
        NativeRef.cvp_spectral_reset(spectralBuf.Pointer);
        NativeRef.cvp_noise_floor_reset(noiseBuf.Pointer);
        NativeRef.cvp_activity_reset(activityBuf.Pointer);
        NativeRef.cvp_context_reset(contextBuf.Pointer);
        NativeRef.cvp_texture_reset(textureBuf.Pointer);
        NativeRef.cvp_temporal_reset(temporalBuf.Pointer);
        NativeRef.cvp_stm_reset(stmBuf.Pointer);
        NativeRef.cvp_views_reset(viewsBuf.Pointer);
        NativeRef.cvp_logit_ctx_reset(logitBuf.Pointer);

        var fe = new CvFrontend();
        var mFft = new CvFft();
        var pitchState = new CvPitchState();
        var shapeState = new CvShapeState();
        var spectralState = new CvSpectralState();
        var noiseState = new CvNoiseFloor();
        var activityState = new CvActivityState();
        var contextState = new CvContext();
        var textureState = new CvTexture();
        var temporalState = new CvTemporal();
        var stmState = new CvStm();
        var viewsState = new CvViews();
        var logitState = new CvLogitContext();
        fe.Reset();
        mFft.Init();
        pitchState.Reset();
        shapeState.Reset();
        spectralState.Reset();
        noiseState.Reset();
        activityState.Reset();
        contextState.Reset();
        textureState.Reset();
        temporalState.Reset();
        stmState.Reset();
        viewsState.Reset();
        logitState.Reset();

        for (int fi = 0; fi < frames.Length; fi++)
        {
            short[] frame = frames[fi];
            var mSpectrum = new CvSpectrum();
            fe.Run(frame, mSpectrum);

            var cRe = new float[257];
            var cIm = new float[257];
            var cPower = new float[257];
            var cBand = new float[20];
            fixed (short* pf = frame)
            fixed (float* pre = cRe, pim = cIm, ppow = cPower, pband = cBand)
            {
                NativeRef.cvp_frontend_run(feBuf.Pointer, pf, pre, pim, ppow, pband);
            }

            Check.ArrayBitsEqual(cRe, mSpectrum.Re, $"frontend[{fi}].re");
            Check.ArrayBitsEqual(cIm, mSpectrum.Im, $"frontend[{fi}].im");
            Check.ArrayBitsEqual(cPower, mSpectrum.Power, $"frontend[{fi}].power");
            Check.ArrayBitsEqual(cBand, mSpectrum.Band, $"frontend[{fi}].band");

            var mPitch = new CvPitch();
            pitchState.Run(mFft, mSpectrum, mPitch);
            float cVoicing, cMisfit, cMisfitIn, cFit;
            int cGlide, cHeld, cVoiced;
            fixed (float* pre = cRe, pim = cIm, ppow = cPower, pband = cBand)
            {
                NativeRef.cvp_pitch_run(
                    pitchBuf.Pointer, fftBuf.Pointer, pre, pim, ppow, pband,
                    &cVoicing, &cGlide, &cHeld, &cVoiced, &cMisfit, &cMisfitIn, &cFit);
            }

            Check.BitsEqual(cVoicing, mPitch.Voicing, $"pitch[{fi}].voicing");
            Assert.Equal(cGlide, mPitch.Glide);
            Assert.Equal(cHeld, mPitch.Held);
            Assert.Equal(cVoiced, mPitch.Voiced);
            Check.BitsEqual(cMisfit, mPitch.Misfit, $"pitch[{fi}].misfit");
            Check.BitsEqual(cMisfitIn, mPitch.MisfitIn, $"pitch[{fi}].misfit_in");
            Check.BitsEqual(cFit, mPitch.Fit, $"pitch[{fi}].fit");

            var mShape = new CvShape();
            shapeState.Run(cPower, cBand, mShape);
            var cCep = new float[7];
            float cCentroid, cSpeed;
            fixed (float* ppow = cPower, pband = cBand, pcep = cCep)
            {
                NativeRef.cvp_shape_run(shapeBuf.Pointer, ppow, pband, pcep, &cCentroid, &cSpeed);
            }

            Check.ArrayBitsEqual(cCep, mShape.CepValues, $"shape[{fi}].cep");
            Check.BitsEqual(cCentroid, mShape.Centroid, $"shape[{fi}].centroid");
            Check.BitsEqual(cSpeed, mShape.Speed, $"shape[{fi}].speed");

            var mSpectral = new CvSpectral();
            spectralState.Run(cPower, mSpectral);
            float cFlux;
            fixed (float* ppow = cPower)
            {
                NativeRef.cvp_spectral_run(spectralBuf.Pointer, ppow, &cFlux);
            }

            Check.BitsEqual(cFlux, mSpectral.FluxDb, $"spectral[{fi}].flux_db");

            var mRise = new CvRise();
            noiseState.Update(cBand, mPitch, mRise);
            var cSnr = new float[20];
            float cLlr, cLevelDb, cGap;
            fixed (float* pband = cBand, psnr = cSnr)
            {
                NativeRef.cvp_noise_floor_update(
                    noiseBuf.Pointer, pband, cVoicing, cGlide, cHeld, &cLlr, psnr, &cLevelDb, &cGap);
            }

            Check.BitsEqual(cLlr, mRise.Llr, $"noise_floor[{fi}].llr");
            Check.ArrayBitsEqual(cSnr, mRise.Snr, $"noise_floor[{fi}].snr");
            Check.BitsEqual(cLevelDb, mRise.LevelDb, $"noise_floor[{fi}].level_db");
            Check.BitsEqual(cGap, mRise.Gap, $"noise_floor[{fi}].gap");

            var mAct = new CvActivity();
            activityState.Update(mRise.Llr, mRise.Snr, mRise.LevelDb, mAct);
            var cActive = new float[7];
            float cDepth, cDepthSpread, cDuty;
            fixed (float* psnr = cSnr, pactive = cActive)
            {
                NativeRef.cvp_activity_update(
                    activityBuf.Pointer, cLlr, psnr, cLevelDb, pactive, &cDepth, &cDepthSpread, &cDuty);
            }

            Check.ArrayBitsEqual(cActive, mAct.Active, $"activity[{fi}].active");
            Check.BitsEqual(cDepth, mAct.Depth, $"activity[{fi}].depth");
            Check.BitsEqual(cDepthSpread, mAct.DepthSpread, $"activity[{fi}].depth_spread");
            Check.BitsEqual(cDuty, mAct.Duty, $"activity[{fi}].duty");

            contextState.Update(mRise.Llr, mPitch);
            float cGlideOut;
            NativeRef.cvp_context_update(contextBuf.Pointer, cLlr, cGlide, &cGlideOut);
            Check.BitsEqual(cGlideOut, contextState.Glide, $"context[{fi}].glide");

            textureState.Update(mRise.Llr, mPitch, mShape, mSpectral);
            var cTrack = new float[4];
            var cFast = new float[7];
            var cMean = new float[10];
            var cVar = new float[10];
            fixed (float* pcep = cCep, ptrack = cTrack, pfast = cFast, pmean = cMean, pvar = cVar)
            {
                NativeRef.cvp_texture_update(
                    textureBuf.Pointer, cLlr, cVoicing, cVoiced, cMisfit, cMisfitIn, cFit,
                    pcep, cCentroid, cSpeed, cFlux, ptrack, pfast, pmean, pvar);
            }

            Check.ArrayBitsEqual(cTrack, textureState.Track, $"texture[{fi}].track");
            Check.ArrayBitsEqual(cFast, textureState.FastMeans, $"texture[{fi}].fast");
            Check.ArrayBitsEqual(cMean, textureState.MeanValues, $"texture[{fi}].mean");
            Check.ArrayBitsEqual(cVar, textureState.VarValues, $"texture[{fi}].var");

            // Cue vector as l6 builds it, from the managed values (same as C:
            // every layer above was just asserted equal).
            var cue = new float[32];
            cue[0] = mAct.Active[CvActivity.AcEvidence];
            cue[1] = contextState.Glide;
            Array.Copy(textureState.Track, 0, cue, 2, 4);
            cue[6] = textureState.FastMeans[0];
            cue[7] = textureState.FastMeans[1];
            cue[8] = textureState.FastMeans[2];
            cue[9] = textureState.FastMeans[3];
            cue[10] = textureState.MeanValues[CvShape.Cep + 1];
            cue[11] = textureState.MeanValues[CvShape.Cep + 2];
            byte[] devUsed = { 1, 3, 5, 6, 7, 9 };
            for (int i = 0; i < devUsed.Length; i++)
            {
                cue[12 + i] = 0.5f * MathF.Log(textureState.VarValues[devUsed[i]] + 1e-4f);
            }

            cue[18] = mAct.Depth;
            cue[19] = mAct.DepthSpread;
            cue[20] = mAct.Duty;
            cue[21] = MeanOf(mRise.Snr, 3, 13);
            cue[22] = MeanOf(mRise.Snr, 12, 8);
            cue[23] = mShape.Speed;
            cue[24] = mPitch.Voicing;
            Array.Copy(mAct.Active, 0, cue, 25, 7);

            float presence = MathX.Presence(mRise.Llr);
            var allCue = new float[60];
            Array.Copy(cue, allCue, 32);
            var cStm = new float[28];
            fixed (short* pf = frame)
            fixed (float* pall = allCue, pout = cStm)
            {
                NativeRef.cvp_stm_run(stmBuf.Pointer, fftBuf.Pointer, pf, presence, pout);
            }

            var managedAll = new float[60];
            Array.Copy(cue, managedAll, 32);
            stmState.Run(mFft, frame, presence, managedAll.AsSpan(32, 28));
            Check.ArrayBitsEqual(cStm, managedAll.AsSpan(32, 28), $"stm[{fi}]");

            Array.Copy(cStm, 0, allCue, 32, 28);
            var cViews = new float[295];
            var mViews = new float[295];
            fixed (float* pcue = allCue, pviews = cViews)
            {
                NativeRef.cvp_views_update(viewsBuf.Pointer, pcue, presence, pviews);
            }

            viewsState.Update(allCue, presence, mViews);
            Check.ArrayBitsEqual(cViews, mViews, $"views[{fi}]");

            float cLogit, cPenalty;
            fixed (float* pviews = cViews)
            {
                NativeRef.cvp_head_stage1(pviews, &cLogit, &cPenalty);
            }

            var head = new CvHead1();
            CvHead.Stage1(mViews, head);
            Check.BitsEqual(cLogit, head.Logit, $"head[{fi}].logit");
            Check.BitsEqual(cPenalty, head.Penalty, $"head[{fi}].penalty");

            var cLogitCtx = new float[9];
            fixed (float* pctx = cLogitCtx)
            {
                NativeRef.cvp_logit_ctx_update(logitBuf.Pointer, cLogit, pctx);
            }

            var mLogitCtx = new float[9];
            logitState.Update(head.Logit, mLogitCtx);
            Check.ArrayBitsEqual(cLogitCtx, mLogitCtx, $"logit_ctx[{fi}]");

            float cStage2;
            fixed (float* pctx = cLogitCtx)
            {
                cStage2 = NativeRef.cvp_head_stage2(pctx);
            }

            float mStage2 = CvHead.Stage2(mLogitCtx);
            Check.BitsEqual(cStage2, mStage2, $"head2[{fi}]");

            float cActiveLogit;
            fixed (float* pcue = cue)
            {
                cActiveLogit = NativeRef.cvp_active(pcue);
            }

            float mActiveLogit = CvScorer.Active(cue);
            Check.BitsEqual(cActiveLogit, mActiveLogit, $"scorer[{fi}]");

            int cDecision;
            float cProb = NativeRef.cvp_temporal_update(temporalBuf.Pointer, cStage2, cActiveLogit, &cDecision);
            float mProb = temporalState.Update(mStage2, mActiveLogit, out int mDecision);
            Check.BitsEqual(cProb, mProb, $"temporal[{fi}].prob");
            Assert.Equal(cDecision, mDecision);
        }
    }

    [Fact]
    public void EndToEnd_MatchesC()
    {
        short[][] frames = Signal.Frames(460);
        string? jfk = RepoPaths.FindTestAudio("jfk.wav");
        short[][] jfkFrames = jfk is null ? Array.Empty<short[]>() : Signal.ReadWavFrames(jfk);
        string? disfluent = RepoPaths.Find(Path.Combine("tests", "TranscribeCppSharp.Interop.Tests", "Assets", "disfluent.wav"));
        short[][] disfluentFrames = disfluent is null ? Array.Empty<short[]>() : Signal.ReadWavFrames(disfluent);
        nint native = (nint)NativeRef.cvp_code_vad_create();
        Assert.NotEqual(0, native);
        try
        {
            var managed = new CodeVadDetector();
            CompareStream(native, managed, frames, "synth");
            NativeRef.cvp_code_vad_reset((void*)native);
            managed.Reset();
            CompareStream(native, managed, frames.Take(80), "synth_reset");
            if (jfkFrames.Length > 0)
            {
                NativeRef.cvp_code_vad_reset((void*)native);
                managed.Reset();
                CompareStream(native, managed, jfkFrames, "jfk");
            }

            if (disfluentFrames.Length > 0)
            {
                NativeRef.cvp_code_vad_reset((void*)native);
                managed.Reset();
                CompareStream(native, managed, disfluentFrames, "disfluent");
            }
        }
        finally
        {
            NativeRef.cvp_code_vad_destroy((void*)native);
        }
    }

    private static void CompareStream(nint native, CodeVadDetector managed, IEnumerable<short[]> frames, string label)
    {
        int counter = 0;
        int speech = 0;
        foreach (short[] frame in frames)
        {
            int cDecision;
            float cProb;
            fixed (short* pf = frame)
            {
                cProb = NativeRef.cvp_code_vad_push_frame((void*)native, pf, &cDecision);
            }

            float mProb = managed.PushFrame(frame, out bool mDecision);
            Check.BitsEqual(cProb, mProb, $"{label}[{counter}].prob");
            Assert.Equal(cDecision != 0, mDecision);
            if (cDecision != 0)
            {
                speech++;
            }

            counter++;
        }

        if (label == "jfk")
        {
            Assert.True(speech > 0, "jfk.wav should contain detected speech frames");
        }
    }

    private static float MeanOf(ReadOnlySpan<float> x, int start, int n)
    {
        float sum = 0f;
        for (int i = 0; i < n; i++)
        {
            sum += x[start + i];
        }

        return sum / n;
    }
}
