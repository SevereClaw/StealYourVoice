using System;

namespace StealYourVoice.Audio;

/// <summary>
/// Pitch and timbre, each on its own (pitch-synchronous overlap-add). The voice is cut into grains two vocal-cord
/// periods long, each centred on a pulse. How often the grains are played is the new pitch; how fast each one is
/// read is the size of the throat. Cutting by the real period is what keeps the sound from warbling.
/// Consonants have no period, so they are only re-timbred, never re-pitched.
/// Both channels share one set of grains: cut separately they would drift apart and hollow out when summed to mono.
/// </summary>
internal sealed unsafe class VoiceShifter
{
    private const double MinHz = 70, MaxHz = 500;
    private const int MaxGrains = 16, CorrWindow = 160, PitchHop = 32; // the last two are in ~8 kHz samples

    private struct Grain
    {
        public bool On;
        public double Pos;      // where it reads, in input samples
        public double Step;     // read speed = timbre ratio
        public double Phase, PhaseStep; // 0..1 through the window
        public float Gain;
    }

    private readonly int _sr, _mask, _dec;
    private readonly float[] _l, _r, _a;    // input, and the filtered mono the analysis looks at
    private long _w;                        // samples written so far
    private Biquad _hp, _lp1, _lp2;

    private readonly float[] _d = new float[1024]; // the same mono at ~8 kHz, for the pitch detector
    private int _dW, _decI, _hopI;
    private readonly double[] _ncc;
    private readonly int _lagMin, _lagMax;
    private bool _voiced;
    private double _period, _jump;          // in input samples; _jump = a sudden new period waiting to be confirmed

    private readonly double _noisePeriod;
    private double _epoch, _epochPeriod;    // the latest pulse found
    private bool _epochVoiced;

    private readonly Grain[] _g = new Grain[MaxGrains];
    private double _next;                   // samples until the next grain
    private double _p = 1, _f = 1, _mix;

    public VoiceShifter(int sr)
    {
        _sr = sr;
        int size = 1024;
        while (size < sr * 0.16) size *= 2;
        _mask = size - 1;
        _l = new float[size]; _r = new float[size]; _a = new float[size];
        _dec = Math.Max(1, (int)Math.Round(sr / 8000.0));
        double dr = (double)sr / _dec;
        _lagMin = (int)(dr / MaxHz);
        _lagMax = (int)Math.Ceiling(dr / MinHz);
        _ncc = new double[_lagMax + 2];
        _noisePeriod = sr * 0.005;
        Clear();
    }

    public void Clear()
    {
        Array.Clear(_l); Array.Clear(_r); Array.Clear(_a); Array.Clear(_d); Array.Clear(_g);
        _hp = Biquad.HighPass(_sr, 60, 0.7);
        _lp1 = Biquad.LowPass(_sr, 1400, 0.6);
        _lp2 = Biquad.LowPass(_sr, 1400, 0.9);
        _w = _mask + 1;
        _dW = _decI = _hopI = 0;
        _voiced = _epochVoiced = false;
        _period = _jump = 0;
        _epochPeriod = _noisePeriod;
        _epoch = _w - _noisePeriod;
        _next = 0;
        _mix = 0;
    }

    /// <param name="pitch">semitones</param>
    /// <param name="timbre">semitones: below zero — a bigger throat, above — a smaller one</param>
    public void Run(float* l, float* r, int n, double pitch, double timbre)
    {
        double pT = Math.Pow(2, Math.Clamp(pitch, -12, 12) / 12), fT = Math.Pow(2, Math.Clamp(timbre, -12, 12) / 12);
        double mixT = Math.Abs(pitch) > 0.01 || Math.Abs(timbre) > 0.01 ? 1 : 0, mixStep = 1 / (_sr * 0.012);
        if (mixT > 0 && _mix == 0) { _p = pT; _f = fT; }

        for (int i = 0; i < n; i++)
        {
            int at = (int)(_w & _mask);
            _l[at] = l[i]; _r[at] = r[i];
            // not an exact half-sum: a mic wired in antiphase must not cancel itself out
            double a = _lp2.Run(_lp1.Run(_hp.Run(l[i] * 0.55 + r[i] * 0.45 + 1e-20)));
            _a[at] = (float)a;
            _w++;
            if (++_decI >= _dec)
            {
                _decI = 0;
                _d[_dW & 1023] = (float)a;
                _dW++;
                if (++_hopI >= PitchHop) { _hopI = 0; DetectPitch(); }
            }

            if (_mix != mixT) _mix = mixT > _mix ? Math.Min(1, _mix + mixStep) : Math.Max(0, _mix - mixStep);
            if (_mix == 0) continue;

            FindEpoch();
            _next -= 1;
            if (_next <= 0)
            {
                _p += (pT - _p) * 0.25; // glide when a slider moves
                _f += (fT - _f) * 0.25;
                _next += Spawn();
            }

            double yl = 0, yr = 0;
            for (int k = 0; k < MaxGrains; k++)
            {
                ref var g = ref _g[k];
                if (!g.On) continue;
                double win = (0.5 - 0.5 * Math.Cos(2 * Math.PI * g.Phase)) * g.Gain;
                long i0 = (long)g.Pos;
                float t = (float)(g.Pos - i0);
                yl += Read(_l, i0, t) * win;
                yr += Read(_r, i0, t) * win;
                g.Pos += g.Step;
                g.Phase += g.PhaseStep;
                if (g.Phase >= 1) g.On = false;
            }
            l[i] = (float)(l[i] * (1 - _mix) + yl * _mix);
            r[i] = (float)(r[i] * (1 - _mix) + yr * _mix);
        }
    }

    /// <summary>Start a grain at the latest pulse. Returns samples until the next one.</summary>
    private double Spawn()
    {
        double period = _epochPeriod;
        double spacing = _epochVoiced ? period / _p : period;
        // noise grains must overlap at any timbre, or the gaps would buzz
        double half = _epochVoiced ? period : period * Math.Max(1, _f);
        double outHalf = half / _f, centre = _epoch;
        while (centre + half + 4 > _w + 2 * outHalf) centre -= period; // never read what hasn't arrived yet

        for (int k = 0; k < MaxGrains; k++)
        {
            if (_g[k].On) continue;
            _g[k] = new Grain
            {
                On = true, Pos = centre - half, Step = _f, PhaseStep = 1 / (2 * outHalf),
                Gain = (float)Math.Clamp(Math.Sqrt(spacing / outHalf), 0.5, 1.4), // same loudness however dense they are
            };
            break;
        }
        return spacing;
    }

    /// <summary>Move on to the next vocal-cord pulse as soon as enough of it is here.</summary>
    private void FindEpoch()
    {
        if (!_voiced)
        {
            if (_w - 4 < _epoch + _noisePeriod) return;
            _epoch += _noisePeriod;
            _epochPeriod = _noisePeriod;
            _epochVoiced = false;
            return;
        }

        double T = _period;
        if (!_epochVoiced || _w - _epoch > 3 * T)
        {
            // the voice has just started: the biggest swing of the last period is the pulse
            long from = _w - (long)(1.3 * T), to = _w - (long)(0.3 * T);
            long best = from;
            float top = -1;
            for (long j = from; j < to; j++)
            {
                float v = Math.Abs(_a[j & _mask]);
                if (v > top) { top = v; best = j; }
            }
            _epoch = best;
            _epochPeriod = T;
            _epochVoiced = true;
            return;
        }

        if (_w < _epoch + 1.5 * T + 2) return;
        // the next pulse is about a period later: take the spot that looks most like the last one
        long e = (long)_epoch;
        int reach = (int)(0.18 * T), back = (int)(0.6 * T), fwd = (int)(0.3 * T), stride = Math.Max(1, _dec / 2);
        float peak = 1e-9f;
        for (int o = -reach; o <= reach; o += 2) peak = Math.Max(peak, Math.Abs(_a[(e + (long)T + o) & _mask]));
        double bestScore = double.MinValue;
        long bestAt = e + (long)T;
        for (int o = -reach; o <= reach; o += 2)
        {
            long c = e + (long)T + o;
            double xy = 0, yy = 1e-12, xx = 1e-12;
            for (int j = -back; j <= fwd; j += stride)
            {
                double x = _a[(e + j) & _mask], y = _a[(c + j) & _mask];
                xy += x * y; yy += y * y; xx += x * x;
            }
            // a slight pull towards the peak, so the marks don't creep off the pulse over a long vowel
            double score = xy / Math.Sqrt(xx * yy) + 0.08 * Math.Abs(_a[c & _mask]) / peak;
            if (score > bestScore) { bestScore = score; bestAt = c; }
        }
        _epoch = bestAt;
        _epochPeriod = T;
    }

    /// <summary>Normalised autocorrelation of the last ~20 ms.</summary>
    private void DetectPitch()
    {
        double e0 = 0;
        for (int j = 1; j <= CorrWindow; j++) { double v = _d[(_dW - j) & 1023]; e0 += v * v; }
        if (e0 < CorrWindow * 1e-8) { Unvoiced(); return; }

        double max = 0;
        for (int k = _lagMin - 1; k <= _lagMax + 1; k++)
        {
            double xy = 0, yy = 1e-12;
            for (int j = 1; j <= CorrWindow; j++)
            {
                double y = _d[(_dW - j - k) & 1023];
                xy += _d[(_dW - j) & 1023] * y; yy += y * y;
            }
            _ncc[k] = xy / Math.Sqrt(e0 * yy);
            if (k >= _lagMin && k <= _lagMax && _ncc[k] > max) max = _ncc[k];
        }
        if (max < (_voiced ? 0.45 : 0.6)) { Unvoiced(); return; }

        // two periods match as well as one, so take the shortest good lag — not the best
        int lag = -1;
        for (int k = _lagMin; k <= _lagMax; k++)
        {
            if (_ncc[k] < _ncc[k - 1] || _ncc[k] < _ncc[k + 1]) continue;
            bool near = _voiced && Math.Abs(k * _dec / _period - 1) < 0.15;
            if (_ncc[k] >= max * (near ? 0.8 : 0.88)) { lag = k; break; }
        }
        if (lag < 0) { Unvoiced(); return; }

        double a = _ncc[lag - 1], b = _ncc[lag], c = _ncc[lag + 1], den = a - 2 * b + c;
        double period = (lag + (Math.Abs(den) > 1e-9 ? Math.Clamp(0.5 * (a - c) / den, -0.5, 0.5) : 0)) * _dec;

        if (!_voiced) { _period = period; _voiced = true; _jump = 0; return; }
        if (Math.Abs(period / _period - 1) < 0.2) { _period += (period - _period) * 0.6; _jump = 0; return; }
        // an octave leap is usually the detector's slip: believe it only if the next look agrees
        if (_jump > 0 && Math.Abs(period / _jump - 1) < 0.1) { _period = period; _jump = 0; }
        else _jump = period;
    }

    private void Unvoiced() { _voiced = false; _jump = 0; }

    /// <summary>Cubic read between samples.</summary>
    private float Read(float[] b, long i, float t)
    {
        float y0 = b[(i - 1) & _mask], y1 = b[i & _mask], y2 = b[(i + 1) & _mask], y3 = b[(i + 2) & _mask];
        float c1 = 0.5f * (y2 - y0), c2 = y0 - 2.5f * y1 + 2 * y2 - 0.5f * y3, c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);
        return ((c3 * t + c2) * t + c1) * t + y1;
    }
}
