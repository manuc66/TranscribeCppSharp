namespace CodeVad;

/// <summary>
/// L6 public ABI: owns the state and wires L1..L5 together, ported from
/// l6/code_vad.c. Feed 160-sample (10 ms) 16 kHz mono PCM16 frames.
/// </summary>
public sealed class CodeVadDetector
{
    internal const int FrameSamples = CvTypes.Frame;

    private readonly CvFrontend _frontend = new();
    private readonly CvPitchState _pitch = new();
    private readonly CvShapeState _shape = new();
    private readonly CvSpectralState _spectral = new();
    private readonly CvNoiseFloor _noise = new();
    private readonly CvActivityState _activity = new();
    private readonly CvContext _context = new();
    private readonly CvTexture _texture = new();
    private readonly CvTemporal _temporal = new();
    private readonly CvStm _stm = new();
    private readonly CvViews _views = new();
    private readonly CvLogitContext _ctx = new();

    private float _presence;
    private int _activeRun;

    public CodeVadDetector()
    {
        Reset();
    }

    public void Reset()
    {
        _frontend.Reset();
        _pitch.Reset();
        _shape.Reset();
        _spectral.Reset();
        _noise.Reset();
        _activity.Reset();
        _context.Reset();
        _texture.Reset();
        _temporal.Reset();
        _stm.Reset();
        _views.Reset();
        _ctx.Reset();
        _presence = 0.0f;
        _activeRun = 0;
    }

    private static readonly byte[] FastUsed = { 0, 1, 2, 3 };
    private static readonly byte[] DevUsed = { 1, 3, 5, 6, 7, 9 };

    private static float MeanOf(ReadOnlySpan<float> x, int start, int n)
    {
        float sum = 0.0f;
        for (int i = 0; i < n; i++)
        {
            sum += x[start + i];
        }

        return sum / n;
    }

    private void Analyse(ReadOnlySpan<short> frame, Span<float> cue)
    {
        var spectrum = new CvSpectrum();
        var pitch = new CvPitch();
        var shape = new CvShape();
        var spectral = new CvSpectral();
        var rise = new CvRise();
        var act = new CvActivity();

        _frontend.Run(frame, spectrum);
        _pitch.Run(_frontend.Fft, spectrum, pitch);
        _shape.Run(spectrum.Power, spectrum.Band, shape);
        _spectral.Run(spectrum.Power, spectral);
        _noise.Update(spectrum.Band, pitch, rise);
        _presence = MathX.Presence(rise.Llr);
        _activity.Update(rise.Llr, rise.Snr, rise.LevelDb, act);
        _context.Update(rise.Llr, pitch);
        _texture.Update(rise.Llr, pitch, shape, spectral);

        cue[0] = act.Active[CvActivity.AcEvidence];
        cue[1] = _context.Glide;
        for (int i = 0; i < CvTexture.TxTracks; i++)
        {
            cue[2 + i] = _texture.Track[i];
        }

        for (int i = 0; i < FastUsed.Length; i++)
        {
            cue[6 + i] = _texture.FastMeans[FastUsed[i]];
        }

        cue[10] = _texture.MeanValues[CvShape.Cep + 1];
        cue[11] = _texture.MeanValues[CvShape.Cep + 2];
        for (int i = 0; i < DevUsed.Length; i++)
        {
            cue[12 + i] = 0.5f * MathF.Log(_texture.VarValues[DevUsed[i]] + 1e-4f);
        }

        cue[18] = act.Depth;
        cue[19] = act.DepthSpread;
        cue[20] = act.Duty;
        cue[21] = MeanOf(rise.Snr, 3, 13);
        cue[22] = MeanOf(rise.Snr, 12, 8);
        cue[23] = shape.Speed;
        cue[24] = pitch.Voicing;
        act.Active.CopyTo(cue[CvScorer.KindCues..]);
    }

    private float KindOf(ReadOnlySpan<short> frame, ReadOnlySpan<float> cue)
    {
        Span<float> all = stackalloc float[Model.CvHdCues + 1];
        Span<float> v = stackalloc float[Model.CvHdFeats];
        Span<float> c = stackalloc float[CvLogitContext.N];
        var o = new CvHead1();

        cue[..CvScorer.Cues].CopyTo(all);
        _stm.Run(_frontend.Fft, frame, _presence, all[CvScorer.Cues..]);
        _views.Update(all, _presence, v);
        CvHead.Stage1(v, o);
        _ctx.Update(o.Logit, c);
        float logit = CvHead.Stage2(c);
        if (_presence > 0.3f || logit > 0.0f)
        {
            if (_activeRun < Model.CvRampT0 + Model.CvRampLen)
            {
                _activeRun++;
            }
        }
        else
        {
            if (_activeRun > 0)
            {
                _activeRun--;
            }
        }

        float g = (float)(_activeRun - Model.CvRampT0) / Model.CvRampLen;
        g = g < 0.0f ? 0.0f : g > 1.0f ? 1.0f : g;
        return logit + (g * o.Penalty);
    }

    /// <summary>
    /// Consume one 160-sample frame; returns the speech probability and the
    /// 0/1 decision, matching code_vad_push_frame.
    /// </summary>
    public float PushFrame(ReadOnlySpan<short> frame, out bool isSpeech)
    {
        if (frame.Length != FrameSamples)
        {
            throw new ArgumentException($"expected {FrameSamples} samples", nameof(frame));
        }

        Span<float> cue = stackalloc float[CvScorer.Cues];
        Analyse(frame, cue);
        float prob = _temporal.Update(KindOf(frame, cue), CvScorer.Active(cue), out int decision);
        isSpeech = decision != 0;
        return prob;
    }
}
