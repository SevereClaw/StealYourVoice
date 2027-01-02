using System;
using System.Linq;

namespace StealYourVoice.Audio;

/// <summary>What the voice changer does right now. Written by the UI, read by the audio thread.</summary>
public sealed class VoiceParams
{
    public volatile bool On;
    public volatile bool Denoise;   // RNNoise before the effects
    public volatile float DenoiseMix = 1; // 0..1: share of the cleaned voice
    public volatile float Pitch;    // semitones, -12..+12
    public volatile float Timbre;   // semitones, -12..+12: throat size, apart from the pitch
    public volatile float Whisper;  // 0..1
    public volatile float Robot;    // 0..1
    public volatile float Radio;    // 0..1  (band-limited + drive: radio / phone / megaphone)
    public volatile float Echo;     // 0..1
    public volatile float Cave;     // 0..1  (reverb)
    public volatile int Strip;      // which hardware input is the mic
    public volatile int AuxChannel = -1; // first channel of the "Voicemeeter AUX" input (your headphones path), -1 = none
}

/// <summary>All the voice effects, both channels: pitch and timbre → whisper → robot → radio → echo → cave.</summary>
public sealed unsafe class VoiceChain
{
    private readonly VoiceShifter _shift;
    private readonly Channel _l, _r;
    private readonly float[] _dryL = new float[256], _dryR = new float[256];
    private readonly double _step;
    private double _wet; // 0 = untouched voice, 1 = effects; slides between them so switching doesn't click

    public VoiceChain(int sr)
    {
        _shift = new VoiceShifter(sr);
        _l = new Channel(sr);
        _r = new Channel(sr);
        _step = 1 / (sr * 0.03);
    }

    /// <summary>The sound was interrupted: begin from silence next time.</summary>
    public void Restart() => _wet = 0;

    public void Run(float* l, float* r, int n, VoiceParams p)
    {
        if (l == null || r == null) return;
        bool on = p.On;
        if (_wet == 0)
        {
            if (!on) return;
            _shift.Clear(); _l.Clear(p); _r.Clear(p); // no leftovers of what was said before the effect was switched off
        }
        for (int at = 0; at < n; at += _dryL.Length)
            RunPart(l + at, r + at, Math.Min(_dryL.Length, n - at), p, on ? 1 : 0);
    }

    private void RunPart(float* l, float* r, int n, VoiceParams p, double target)
    {
        bool fading = _wet != target;
        if (fading) for (int i = 0; i < n; i++) { _dryL[i] = l[i]; _dryR[i] = r[i]; }
        _shift.Run(l, r, n, p.Pitch, p.Timbre);
        _l.Run(l, n, p);
        _r.Run(r, n, p);
        if (!fading) return;
        for (int i = 0; i < n; i++)
        {
            _wet = target > _wet ? Math.Min(target, _wet + _step) : Math.Max(target, _wet - _step);
            l[i] = (float)(_dryL[i] * (1 - _wet) + l[i] * _wet);
            r[i] = (float)(_dryR[i] * (1 - _wet) + r[i] * _wet);
        }
    }

    private sealed class Channel
    {
        private readonly int _sr;
        private readonly double _glide;
        private double _robot, _radio, _echo, _cave, _whisper; // what sounds now, sliding towards the sliders

        // whisper: the voice's spectrum (20 bands) painted onto noise
        private const int Bands = 20;
        private readonly Biquad[] _wa = new Biquad[Bands], _wn = new Biquad[Bands];
        private readonly double[] _wEnv = new double[Bands], _wGain = new double[Bands];
        private readonly double _wFollow;
        private uint _seed;

        // robot: ring modulator + short resonant comb
        private double _ringPh;
        private readonly float[] _comb = new float[4096];
        private int _cW;
        private readonly int _combLen;

        // radio: band-pass + drive
        private Biquad _hp, _lp;

        // echo
        private readonly float[] _eBuf;
        private int _eW;

        // reverb (small Freeverb)
        private readonly float[][] _rc;
        private readonly int[] _rcI = new int[4];
        private readonly float[] _rcLp = new float[4];
        private readonly float[][] _ra;
        private readonly int[] _raI = new int[2];

        public Channel(int sr)
        {
            _sr = sr;
            _glide = 1 - Math.Exp(-1 / (sr * 0.015));
            _combLen = Math.Max(16, (int)(sr * 0.0075));
            _hp = Biquad.HighPass(sr, 450, 0.8);
            _lp = Biquad.LowPass(sr, 3000, 0.8);
            _eBuf = new float[(int)(sr * 0.29)];
            double k = sr / 44100.0;
            _rc = new[] { 1116, 1188, 1277, 1356 }.Select(l => new float[(int)(l * k)]).ToArray();
            _ra = new[] { 556, 441 }.Select(l => new float[(int)(l * k)]).ToArray();

            _wFollow = 1 - Math.Exp(-1 / (sr * 0.008));
            double lo = 180, hi = Math.Min(9000, sr * 0.42), ratio = Math.Pow(hi / lo, 1.0 / (Bands - 1));
            double q = Math.Sqrt(ratio) / (ratio - 1);
            for (int b = 0; b < Bands; b++)
            {
                double f = lo * Math.Pow(ratio, b);
                _wa[b] = _wn[b] = Biquad.BandPass(sr, f, q);
                // white noise (±1) leaves the band this loud; undo it, and thin out the lows a whisper doesn't have
                double loud = Math.Sqrt(1 / 3.0 * Math.Min(1, f / q * Math.PI / sr));
                _wGain[b] = 0.75 / loud * Math.Sqrt(Math.Clamp(f / 900, 0.05, 2.5));
            }
        }

        /// <summary>Forget all past sound and start right at the given settings.</summary>
        public void Clear(VoiceParams p)
        {
            _robot = p.Robot; _radio = p.Radio; _echo = p.Echo; _cave = p.Cave; _whisper = p.Whisper;
            ClearWhisper(); ClearRobot(); ClearEcho(); ClearCave();
            _hp.Clear(); _lp.Clear();
        }

        private void ClearWhisper()
        {
            _seed = 0x9E3779B9; // the same in both channels: a mono mic stays mono
            Array.Clear(_wEnv);
            for (int b = 0; b < Bands; b++) { _wa[b].Clear(); _wn[b].Clear(); }
        }
        private void ClearRobot() { Array.Clear(_comb); _ringPh = 0; }
        private void ClearEcho() => Array.Clear(_eBuf);
        private void ClearCave()
        {
            foreach (var b in _rc) Array.Clear(b);
            foreach (var b in _ra) Array.Clear(b);
            Array.Clear(_rcLp);
        }

        /// <summary>Slide towards the slider. True — the effect has just faded out completely.</summary>
        private bool Glide(ref double v, double target)
        {
            if (v == target) return false;
            v += (target - v) * _glide;
            if (Math.Abs(v - target) > 0.0005) return false;
            v = target;
            return target == 0;
        }

        public void Run(float* x, int n, VoiceParams p)
        {
            double robotT = p.Robot, radioT = p.Radio, echoT = p.Echo, caveT = p.Cave, whisperT = p.Whisper;
            double ringStep = 2 * Math.PI * 72 / _sr;

            for (int i = 0; i < n; i++)
            {
                double s = x[i];
                // an effect that is off stands still, so it must be emptied or it would replay old words later
                if (Glide(ref _whisper, whisperT)) ClearWhisper();
                if (Glide(ref _robot, robotT)) ClearRobot();
                if (Glide(ref _radio, radioT)) { _hp.Clear(); _lp.Clear(); }
                if (Glide(ref _echo, echoT)) ClearEcho();
                if (Glide(ref _cave, caveT)) ClearCave();

                // ── whisper ──
                if (_whisper > 0)
                {
                    _seed ^= _seed << 13; _seed ^= _seed >> 17; _seed ^= _seed << 5;
                    double noise = (int)_seed / 2147483648.0, sum = 0;
                    for (int b = 0; b < Bands; b++)
                    {
                        _wEnv[b] += (Math.Abs(_wa[b].Run(s + 1e-20)) - _wEnv[b]) * _wFollow;
                        sum += _wn[b].Run(noise) * _wEnv[b] * _wGain[b];
                    }
                    s = s * (1 - _whisper) + sum * _whisper;
                }

                // ── robot ──
                if (_robot > 0)
                {
                    _ringPh += ringStep; if (_ringPh > 2 * Math.PI) _ringPh -= 2 * Math.PI;
                    double ring = s * Math.Sin(_ringPh) * 1.6;
                    int rd = _cW - _combLen; if (rd < 0) rd += _comb.Length;
                    double comb = ring + _comb[rd] * 0.62;
                    _comb[_cW] = (float)comb;
                    _cW = (_cW + 1) % _comb.Length;
                    s = s * (1 - _robot) + comb * 0.7 * _robot;
                }

                // ── radio / megaphone ──
                if (_radio > 0)
                {
                    double drive = 1 + _radio * 7;
                    double band = _lp.Run(_hp.Run(s));
                    double dirty = Math.Tanh(band * drive) / Math.Tanh(drive) * 0.8;
                    s = s * (1 - _radio) + dirty * _radio;
                }

                // ── echo ──
                if (_echo > 0)
                {
                    double d = _eBuf[_eW];
                    _eBuf[_eW] = (float)(s + d * (0.25 + 0.3 * _echo) + 1e-20);
                    _eW = (_eW + 1) % _eBuf.Length;
                    s += d * 0.55 * _echo;
                }

                // ── cave (reverb) ──
                if (_cave > 0)
                {
                    double input = s * 0.25, wet = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        var buf = _rc[k];
                        double o = buf[_rcI[k]];
                        _rcLp[k] = (float)(o * 0.75 + _rcLp[k] * 0.25);
                        buf[_rcI[k]] = (float)(input + _rcLp[k] * (0.78 + 0.08 * _cave) + 1e-20);
                        if (++_rcI[k] >= buf.Length) _rcI[k] = 0;
                        wet += o;
                    }
                    for (int k = 0; k < 2; k++)
                    {
                        var buf = _ra[k];
                        double o = buf[_raI[k]];
                        buf[_raI[k]] = (float)(wet + o * 0.5);
                        wet = o - wet * 0.5;
                        if (++_raI[k] >= buf.Length) _raI[k] = 0;
                    }
                    s = s * (1 - 0.35 * _cave) + wet * 0.9 * _cave;
                }

                // soft safety limiter, so effects never clip harshly
                double m = Math.Abs(s);
                if (m > 0.7) s = Math.Sign(s) * (0.7 + 0.3 * Math.Tanh((m - 0.7) / 0.3));
                x[i] = (float)s;
            }
        }
    }
}

internal struct Biquad
{
    private double b0, b1, b2, a1, a2, z1, z2;

    public double Run(double x)
    {
        double y = b0 * x + z1;
        z1 = b1 * x - a1 * y + z2;
        z2 = b2 * x - a2 * y;
        return y;
    }

    public void Clear() => z1 = z2 = 0;

    private static Biquad Make(double b0, double b1, double b2, double a0, double a1, double a2) =>
        new() { b0 = b0 / a0, b1 = b1 / a0, b2 = b2 / a0, a1 = a1 / a0, a2 = a2 / a0 };

    public static Biquad LowPass(int sr, double f, double q)
    {
        double w = 2 * Math.PI * f / sr, c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
        return Make((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + al, -2 * c, 1 - al);
    }

    public static Biquad HighPass(int sr, double f, double q)
    {
        double w = 2 * Math.PI * f / sr, c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
        return Make((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + al, -2 * c, 1 - al);
    }

    /// <summary>Peak gain 1 at f.</summary>
    public static Biquad BandPass(int sr, double f, double q)
    {
        double w = 2 * Math.PI * f / sr, c = Math.Cos(w), al = Math.Sin(w) / (2 * q);
        return Make(al, 0, -al, 1 + al, -2 * c, 1 - al);
    }
}
