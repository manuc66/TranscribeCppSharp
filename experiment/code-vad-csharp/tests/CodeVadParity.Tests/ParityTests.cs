using CodeVad;
using Xunit;

namespace CodeVadParity.Tests;

public sealed unsafe class ParityTests
{
    [Fact]
    public void MathX_MatchesC()
    {
        float[] powers = { 0f, 1e-30f, 1e-15f, 1e-10f, 1e-5f, 0.1f, 1f, 10f, 1e6f };
        foreach (float p in powers)
        {
            Check.BitsEqual(NativeRef.cvp_power_db(p), MathX.PowerDb(p), $"power_db({p})");
        }

        float[] randomPowers = Signal.RandomFloats(2000, 1e-12f, 1e4f);
        foreach (float p in randomPowers)
        {
            Check.BitsEqual(NativeRef.cvp_power_db(p), MathX.PowerDb(p), $"power_db({p})");
        }

        float[] inputs = Signal.RandomFloats(4000, -40f, 40f);
        float[] extra = { 0f, 1e-7f, -1e-7f, 0.5f, -0.5f, 100f, -100f };
        foreach (float x in inputs.Concat(extra))
        {
            Check.BitsEqual(NativeRef.cvp_logistic(x), MathX.Logistic(x), $"logistic({x})");
            Check.BitsEqual(NativeRef.cvp_evidence(x), MathX.Evidence(x), $"evidence({x})");
            Check.BitsEqual(NativeRef.cvp_presence(x), MathX.Presence(x), $"presence({x})");
        }
    }

    [Fact]
    public void Fft_MatchesC()
    {
        using var refFft = new NativeBuffer(NativeRef.cvp_sizeof_fft());
        NativeRef.cvp_fft_init(refFft.Pointer);
        var managed = new CvFft();
        managed.Init();

        var cCos = new float[256];
        var cSin = new float[256];
        fixed (float* pCos = cCos, pSin = cSin)
        {
            NativeRef.cvp_fft_tables(refFft.Pointer, pCos, pSin);
        }

        Check.ArrayBitsEqual(cCos, managed.CosT, "fft.cos");
        Check.ArrayBitsEqual(cSin, managed.SinT, "fft.sin");

        for (int trial = 0; trial < 20; trial++)
        {
            float[] x = Signal.RandomFloats(512, -2f, 2f, 100u + (uint)trial);
            var cRe = new float[257];
            var cIm = new float[257];
            var mRe = new float[257];
            var mIm = new float[257];
            fixed (float* px = x, pRe = cRe, pIm = cIm)
            {
                NativeRef.cvp_fft_real(refFft.Pointer, px, pRe, pIm);
            }

            managed.Real(x, mRe, mIm);
            Check.ArrayBitsEqual(cRe, mRe, $"fft[{trial}].re");
            Check.ArrayBitsEqual(cIm, mIm, $"fft[{trial}].im");
        }
    }

    [Fact]
    public void Frontend_MatchesC()
    {
        short[][] frames = Signal.Frames(200);
        using var feBuf = new NativeBuffer(NativeRef.cvp_sizeof_frontend());
        NativeRef.cvp_frontend_reset(feBuf.Pointer);
        var managed = new CvFrontend();
        managed.Reset();

        for (int fi = 0; fi < frames.Length; fi++)
        {
            short[] frame = frames[fi];
            var m = new CvSpectrum();
            managed.Run(frame, m);
            var cRe = new float[257];
            var cIm = new float[257];
            var cPower = new float[257];
            var cBand = new float[20];
            fixed (short* pf = frame)
            fixed (float* pre = cRe, pim = cIm, ppow = cPower, pband = cBand)
            {
                NativeRef.cvp_frontend_run(feBuf.Pointer, pf, pre, pim, ppow, pband);
            }

            Check.ArrayBitsEqual(cRe, m.Re, $"frontend[{fi}].re");
            Check.ArrayBitsEqual(cIm, m.Im, $"frontend[{fi}].im");
            Check.ArrayBitsEqual(cPower, m.Power, $"frontend[{fi}].power");
            Check.ArrayBitsEqual(cBand, m.Band, $"frontend[{fi}].band");
        }
    }

    [Fact]
    public void Pitch_MatchesC()
    {
        short[][] frames = Signal.Frames(200);
        using var feBuf = new NativeBuffer(NativeRef.cvp_sizeof_frontend());
        NativeRef.cvp_frontend_reset(feBuf.Pointer);
        using var fftBuf = new NativeBuffer(NativeRef.cvp_sizeof_fft());
        NativeRef.cvp_fft_init(fftBuf.Pointer);
        using var pitchBuf = new NativeBuffer(NativeRef.cvp_sizeof_pitch_state());
        NativeRef.cvp_pitch_reset(pitchBuf.Pointer);

        var mFft = new CvFft();
        mFft.Init();
        var mPitch = new CvPitchState();
        mPitch.Reset();

        for (int fi = 0; fi < frames.Length; fi++)
        {
            short[] frame = frames[fi];
            var cRe = new float[257];
            var cIm = new float[257];
            var cPower = new float[257];
            var cBand = new float[20];
            fixed (short* pf = frame)
            fixed (float* pre = cRe, pim = cIm, ppow = cPower, pband = cBand)
            {
                NativeRef.cvp_frontend_run(feBuf.Pointer, pf, pre, pim, ppow, pband);
            }

            var sp = new CvSpectrum();
            Array.Copy(cRe, sp.Re, 257);
            Array.Copy(cIm, sp.Im, 257);
            Array.Copy(cPower, sp.Power, 257);
            Array.Copy(cBand, sp.Band, 20);
            var mp = new CvPitch();
            mPitch.Run(mFft, sp, mp);

            float cVoicing, cMisfit, cMisfitIn, cFit;
            int cGlide, cHeld, cVoiced;
            fixed (float* pre = cRe, pim = cIm, ppow = cPower, pband = cBand)
            {
                NativeRef.cvp_pitch_run(
                    pitchBuf.Pointer, fftBuf.Pointer, pre, pim, ppow, pband,
                    &cVoicing, &cGlide, &cHeld, &cVoiced, &cMisfit, &cMisfitIn, &cFit);
            }

            Check.BitsEqual(cVoicing, mp.Voicing, $"pitch[{fi}].voicing");
            Assert.Equal(cGlide, mp.Glide);
            Assert.Equal(cHeld, mp.Held);
            Assert.Equal(cVoiced, mp.Voiced);
            Check.BitsEqual(cMisfit, mp.Misfit, $"pitch[{fi}].misfit");
            Check.BitsEqual(cMisfitIn, mp.MisfitIn, $"pitch[{fi}].misfit_in");
            Check.BitsEqual(cFit, mp.Fit, $"pitch[{fi}].fit");
        }
    }

    [Fact]
    public void ShapeAndSpectral_MatchC()
    {
        short[][] frames = Signal.Frames(200);
        using var feBuf = new NativeBuffer(NativeRef.cvp_sizeof_frontend());
        NativeRef.cvp_frontend_reset(feBuf.Pointer);
        using var shapeBuf = new NativeBuffer(NativeRef.cvp_sizeof_shape_state());
        NativeRef.cvp_shape_reset(shapeBuf.Pointer);
        using var spectralBuf = new NativeBuffer(NativeRef.cvp_sizeof_spectral_state());
        NativeRef.cvp_spectral_reset(spectralBuf.Pointer);
        var mShape = new CvShapeState();
        mShape.Reset();
        var mSpectral = new CvSpectralState();
        mSpectral.Reset();

        for (int fi = 0; fi < frames.Length; fi++)
        {
            short[] frame = frames[fi];
            var cRe = new float[257];
            var cIm = new float[257];
            var cPower = new float[257];
            var cBand = new float[20];
            fixed (short* pf = frame)
            fixed (float* pre = cRe, pim = cIm, ppow = cPower, pband = cBand)
            {
                NativeRef.cvp_frontend_run(feBuf.Pointer, pf, pre, pim, ppow, pband);
            }

            var ms = new CvShape();
            mShape.Run(cPower, cBand, ms);
            var cCep = new float[7];
            float cCentroid, cSpeed;
            fixed (float* ppow = cPower, pband = cBand, pcep = cCep)
            {
                NativeRef.cvp_shape_run(shapeBuf.Pointer, ppow, pband, pcep, &cCentroid, &cSpeed);
            }

            Check.ArrayBitsEqual(cCep, ms.CepValues, $"shape[{fi}].cep");
            Check.BitsEqual(cCentroid, ms.Centroid, $"shape[{fi}].centroid");
            Check.BitsEqual(cSpeed, ms.Speed, $"shape[{fi}].speed");

            var msp = new CvSpectral();
            mSpectral.Run(cPower, msp);
            float cFlux;
            fixed (float* ppow = cPower)
            {
                NativeRef.cvp_spectral_run(spectralBuf.Pointer, ppow, &cFlux);
            }

            Check.BitsEqual(cFlux, msp.FluxDb, $"spectral[{fi}].flux_db");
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
    public void Views_MatchesC_Random()
    {
        using var buf = new NativeBuffer(NativeRef.cvp_sizeof_views());
        NativeRef.cvp_views_reset(buf.Pointer);
        var managed = new CvViews();
        managed.Reset();
        for (int trial = 0; trial < 300; trial++)
        {
            float[] cue = Signal.RandomFloats(60, -20f, 20f, 700u + (uint)trial);
            float presence = (trial % 7) / 6.0f;
            var cOut = new float[295];
            var mOut = new float[295];
            fixed (float* pcue = cue, pout = cOut)
            {
                NativeRef.cvp_views_update(buf.Pointer, pcue, presence, pout);
            }

            managed.Update(cue, presence, mOut);
            Check.ArrayBitsEqual(cOut, mOut, $"views_random[{trial}]");
        }
    }

    [Fact]
    public void Head_MatchesC_Random()
    {
        for (int trial = 0; trial < 30; trial++)
        {
            float[] v = Signal.RandomFloats(295, -15f, 15f, 900u + (uint)trial);
            float cLogit, cPenalty;
            fixed (float* pv = v)
            {
                NativeRef.cvp_head_stage1(pv, &cLogit, &cPenalty);
            }

            var managed = new CvHead1();
            CvHead.Stage1(v, managed);
            Check.BitsEqual(cLogit, managed.Logit, $"head1[{trial}].logit");
            Check.BitsEqual(cPenalty, managed.Penalty, $"head1[{trial}].penalty");

            float[] ctx = Signal.RandomFloats(9, -10f, 10f, 1900u + (uint)trial);
            float c2;
            fixed (float* pctx = ctx)
            {
                c2 = NativeRef.cvp_head_stage2(pctx);
            }

            Check.BitsEqual(c2, CvHead.Stage2(ctx), $"head2[{trial}]");
        }
    }

    [Fact]
    public void Scorer_MatchesC_Random()
    {
        for (int trial = 0; trial < 100; trial++)
        {
            float[] cue = Signal.RandomFloats(32, -30f, 30f, 2100u + (uint)trial);
            float c;
            fixed (float* pcue = cue)
            {
                c = NativeRef.cvp_active(pcue);
            }

            Check.BitsEqual(c, CvScorer.Active(cue), $"scorer_random[{trial}]");
        }
    }

    [Fact]
    public void LogitCtx_MatchesC_Random()
    {
        using var buf = new NativeBuffer(NativeRef.cvp_sizeof_logit_ctx());
        NativeRef.cvp_logit_ctx_reset(buf.Pointer);
        var managed = new CvLogitContext();
        managed.Reset();
        float[] values = Signal.RandomFloats(250, -15f, 15f, 3100u)
            .Concat(new[] { 0f, -100f, 100f, 1e-6f, -1e-6f }).ToArray();
        for (int i = 0; i < values.Length; i++)
        {
            var cOut = new float[9];
            var mOut = new float[9];
            fixed (float* pout = cOut)
            {
                NativeRef.cvp_logit_ctx_update(buf.Pointer, values[i], pout);
            }

            managed.Update(values[i], mOut);
            Check.ArrayBitsEqual(cOut, mOut, $"logit_ctx_random[{i}]");
        }
    }

    [Fact]
    public void Temporal_MatchesC_Random()
    {
        using var buf = new NativeBuffer(NativeRef.cvp_sizeof_temporal());
        NativeRef.cvp_temporal_reset(buf.Pointer);
        var managed = new CvTemporal();
        managed.Reset();
        float[] kinds = Signal.RandomFloats(400, -8f, 8f, 4100u);
        float[] actives = Signal.RandomFloats(400, -8f, 4f, 4200u);
        for (int i = 0; i < kinds.Length; i++)
        {
            int cDecision;
            float cProb = NativeRef.cvp_temporal_update(buf.Pointer, kinds[i], actives[i], &cDecision);
            float mProb = managed.Update(kinds[i], actives[i], out int mDecision);
            Check.BitsEqual(cProb, mProb, $"temporal_random[{i}].prob");
            Assert.Equal(cDecision, mDecision);
        }
    }

    [Fact]
    public void EndToEnd_MatchesC()
    {
        short[][] frames = Signal.Frames(460);
        nint native = (nint)NativeRef.cvp_code_vad_create();
        Assert.NotEqual(0, native);
        try
        {
            var managed = new CodeVadDetector();
            foreach (short[] frame in frames)
            {
                int cDecision;
                float cProb;
                fixed (short* pf = frame)
                {
                    cProb = NativeRef.cvp_code_vad_push_frame((void*)native, pf, &cDecision);
                }

                float mProb = managed.PushFrame(frame, out bool mDecision);
                Check.BitsEqual(cProb, mProb, "code_vad.prob");
                Assert.Equal(cDecision != 0, mDecision);
            }

            NativeRef.cvp_code_vad_reset((void*)native);
            managed.Reset();
            foreach (short[] frame in frames.Take(80))
            {
                int cDecision;
                float cProb;
                fixed (short* pf = frame)
                {
                    cProb = NativeRef.cvp_code_vad_push_frame((void*)native, pf, &cDecision);
                }

                float mProb = managed.PushFrame(frame, out bool mDecision);
                Check.BitsEqual(cProb, mProb, "code_vad_after_reset.prob");
                Assert.Equal(cDecision != 0, mDecision);
            }
        }
        finally
        {
            NativeRef.cvp_code_vad_destroy((void*)native);
        }
    }

    [Fact]
    public void Stm_MatchesC_PresenceSweep()
    {
        short[][] frames = Signal.Frames(200);
        using var fftBuf = new NativeBuffer(NativeRef.cvp_sizeof_fft());
        NativeRef.cvp_fft_init(fftBuf.Pointer);
        using var stmBuf = new NativeBuffer(NativeRef.cvp_sizeof_stm());
        NativeRef.cvp_stm_reset(stmBuf.Pointer);
        var mFft = new CvFft();
        mFft.Init();
        var managed = new CvStm();
        managed.Reset();
        float[] presences = { 0.0f, 0.25f, 0.5f, 0.75f, 1.0f };
        for (int fi = 0; fi < frames.Length; fi++)
        {
            float presence = presences[fi % presences.Length];
            var cOut = new float[28];
            var mOut = new float[28];
            fixed (short* pf = frames[fi])
            fixed (float* pout = cOut)
            {
                NativeRef.cvp_stm_run(stmBuf.Pointer, fftBuf.Pointer, pf, presence, pout);
            }

            managed.Run(mFft, frames[fi], presence, mOut);
            Check.ArrayBitsEqual(cOut, mOut, $"stm_sweep[{fi}]");
        }
    }

    [Fact]
    public void NoiseFloor_MatchesC_Random()
    {
        using var buf = new NativeBuffer(NativeRef.cvp_sizeof_noise_floor());
        NativeRef.cvp_noise_floor_reset(buf.Pointer);
        var managed = new CvNoiseFloor();
        managed.Reset();
        float[][] bands = new float[300][];
        for (int i = 0; i < bands.Length; i++)
        {
            if (i < 30)
            {
                bands[i] = new float[20];
            }
            else
            {
                float[] r = Signal.RandomFloats(20, -0.3f, 0.3f, 5100u + (uint)i);
                for (int b = 0; b < 20; b++)
                {
                    r[b] = MathF.Exp(r[b]);
                }

                bands[i] = r;
            }
        }

        float[] voicings = Signal.RandomFloats(bands.Length, 0f, 1f, 5200u);
        for (int i = 0; i < bands.Length; i++)
        {
            int glide = i % 5 == 0 ? 1 : 0;
            int held = i % 7 == 0 ? 1 : 0;
            var mRise = new CvRise();
            var pitch = new CvPitch { Voicing = voicings[i], Glide = glide, Held = held };
            managed.Update(bands[i], pitch, mRise);
            var cSnr = new float[20];
            float cLlr, cLevelDb, cGap;
            fixed (float* pband = bands[i], psnr = cSnr)
            {
                NativeRef.cvp_noise_floor_update(
                    buf.Pointer, pband, voicings[i], glide, held, &cLlr, psnr, &cLevelDb, &cGap);
            }

            Check.BitsEqual(cLlr, mRise.Llr, $"noise_random[{i}].llr");
            Check.ArrayBitsEqual(cSnr, mRise.Snr, $"noise_random[{i}].snr");
            Check.BitsEqual(cLevelDb, mRise.LevelDb, $"noise_random[{i}].level_db");
            Check.BitsEqual(cGap, mRise.Gap, $"noise_random[{i}].gap");
        }
    }

    [Fact]
    public void Context_MatchesC_Random()
    {
        using var buf = new NativeBuffer(NativeRef.cvp_sizeof_context());
        NativeRef.cvp_context_reset(buf.Pointer);
        var managed = new CvContext();
        managed.Reset();
        float[] llrs = Signal.RandomFloats(300, -2f, 5f, 5300u);
        for (int i = 0; i < llrs.Length; i++)
        {
            int glide = i % 3 == 0 ? 1 : 0;
            managed.Update(llrs[i], new CvPitch { Glide = glide });
            float cGlide;
            NativeRef.cvp_context_update(buf.Pointer, llrs[i], glide, &cGlide);
            Check.BitsEqual(cGlide, managed.Glide, $"context_random[{i}]");
        }
    }

    [Fact]
    public void Activity_MatchesC_Random()
    {
        using var buf = new NativeBuffer(NativeRef.cvp_sizeof_activity_state());
        NativeRef.cvp_activity_reset(buf.Pointer);
        var managed = new CvActivityState();
        managed.Reset();
        float[] llrs = Signal.RandomFloats(300, -2f, 5f, 5400u);
        float[] levels = Signal.RandomFloats(300, 20f, 80f, 5500u);
        for (int i = 0; i < llrs.Length; i++)
        {
            float[] snr = Signal.RandomFloats(20, 0f, 8f, 5600u + (uint)i);
            var mAct = new CvActivity();
            managed.Update(llrs[i], snr, levels[i], mAct);
            var cActive = new float[7];
            float cDepth, cSpread, cDuty;
            fixed (float* psnr = snr, pactive = cActive)
            {
                NativeRef.cvp_activity_update(
                    buf.Pointer, llrs[i], psnr, levels[i], pactive, &cDepth, &cSpread, &cDuty);
            }

            Check.ArrayBitsEqual(cActive, mAct.Active, $"activity_random[{i}].active");
            Check.BitsEqual(cDepth, mAct.Depth, $"activity_random[{i}].depth");
            Check.BitsEqual(cSpread, mAct.DepthSpread, $"activity_random[{i}].spread");
            Check.BitsEqual(cDuty, mAct.Duty, $"activity_random[{i}].duty");
        }
    }

    [Fact]
    public void Texture_MatchesC_Random()
    {
        using var buf = new NativeBuffer(NativeRef.cvp_sizeof_texture());
        NativeRef.cvp_texture_reset(buf.Pointer);
        var managed = new CvTexture();
        managed.Reset();
        float[] llrs = Signal.RandomFloats(300, -2f, 5f, 5700u);
        for (int i = 0; i < llrs.Length; i++)
        {
            float voicing = Signal.RandomFloats(1, 0f, 1f, 5800u + (uint)i)[0];
            int voiced = i % 2;
            float misfit = Signal.RandomFloats(1, 0f, 80f, 5900u + (uint)i)[0];
            float misfitIn = Signal.RandomFloats(1, 0f, 40f, 6000u + (uint)i)[0];
            float fit = Signal.RandomFloats(1, 0f, 1f, 6100u + (uint)i)[0];
            float[] cep = Signal.RandomFloats(7, -2f, 2f, 6200u + (uint)i);
            float centroid = Signal.RandomFloats(1, 3f, 8f, 6300u + (uint)i)[0];
            float speed = Signal.RandomFloats(1, 0f, 4f, 6400u + (uint)i)[0];
            float flux = Signal.RandomFloats(1, 0f, 6f, 6500u + (uint)i)[0];

            var pitch = new CvPitch
            {
                Voicing = voicing,
                Voiced = voiced,
                Misfit = misfit,
                MisfitIn = misfitIn,
                Fit = fit,
            };
            var shape = new CvShape { Centroid = centroid, Speed = speed };
            Array.Copy(cep, shape.CepValues, 7);
            var spectral = new CvSpectral { FluxDb = flux };
            managed.Update(llrs[i], pitch, shape, spectral);

            var cTrack = new float[4];
            var cFast = new float[7];
            var cMean = new float[10];
            var cVar = new float[10];
            fixed (float* pcep = cep, ptrack = cTrack, pfast = cFast, pmean = cMean, pvar = cVar)
            {
                NativeRef.cvp_texture_update(
                    buf.Pointer, llrs[i], voicing, voiced, misfit, misfitIn, fit,
                    pcep, centroid, speed, flux, ptrack, pfast, pmean, pvar);
            }

            Check.ArrayBitsEqual(cTrack, managed.Track, $"texture_random[{i}].track");
            Check.ArrayBitsEqual(cFast, managed.FastMeans, $"texture_random[{i}].fast");
            Check.ArrayBitsEqual(cMean, managed.MeanValues, $"texture_random[{i}].mean");
            Check.ArrayBitsEqual(cVar, managed.VarValues, $"texture_random[{i}].var");
        }
    }

    [Fact]
    public void EndToEnd_MatchesC_OnJfkAudio()
    {
        string? path = RepoPaths.FindTestAudio("jfk.wav");
        if (path is null)
        {
            return;
        }

        short[][] frames = Signal.ReadWavFrames(path);
        Assert.NotEmpty(frames);
        nint native = (nint)NativeRef.cvp_code_vad_create();
        Assert.NotEqual(0, native);
        try
        {
            var managed = new CodeVadDetector();
            int cSpeechFrames = 0;
            for (int fi = 0; fi < frames.Length; fi++)
            {
                short[] frame = frames[fi];
                int cDecision;
                float cProb;
                fixed (short* pf = frame)
                {
                    cProb = NativeRef.cvp_code_vad_push_frame((void*)native, pf, &cDecision);
                }

                float mProb = managed.PushFrame(frame, out bool mDecision);
                Check.BitsEqual(cProb, mProb, $"jfk[{fi}].prob");
                Assert.Equal(cDecision != 0, mDecision);
                if (cDecision != 0)
                {
                    cSpeechFrames++;
                }
            }

            Assert.True(cSpeechFrames > 0, "jfk.wav should contain detected speech frames");
        }
        finally
        {
            NativeRef.cvp_code_vad_destroy((void*)native);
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
