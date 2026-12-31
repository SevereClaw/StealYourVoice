using System;

namespace StealYourVoice.Audio;

/// <summary>
/// Sample-by-sample rate converter for the audio thread (windowed sinc, exact integer ratio, so it never drifts).
/// All memory is taken in the constructor.
/// </summary>
public sealed class StreamResampler
{
    private readonly int _l, _m, _taps;
    private readonly float[] _h;    // _l phases of _taps coefficients
    private readonly float[] _x;    // last _taps inputs, stored twice so a window is always contiguous
    private int _w, _phase;

    public StreamResampler(int from, int to)
    {
        int g = Gcd(from, to);
        _l = to / g;
        _m = from / g;
        double cut = 0.92 * Math.Min(1.0, (double)to / from); // of the input's Nyquist
        _taps = (int)Math.Ceiling(48 / Math.Min(1.0, (double)to / from));
        _h = new float[_l * _taps];
        _x = new float[_taps * 2];
        double mid = _taps / 2.0;
        var row = new double[_taps];
        for (int p = 0; p < _l; p++)
        {
            double sum = 0;
            for (int k = 0; k < _taps; k++)
            {
                double t = k + (double)p / _l - mid;
                double sinc = Math.Abs(t) < 1e-9 ? cut : Math.Sin(Math.PI * cut * t) / (Math.PI * t);
                double u = Math.Clamp(t / mid, -1, 1);
                sum += row[k] = sinc * (0.42 + 0.5 * Math.Cos(Math.PI * u) + 0.08 * Math.Cos(2 * Math.PI * u));
            }
            for (int k = 0; k < _taps; k++) _h[p * _taps + k] = (float)(row[k] / sum);
        }
    }

    /// <summary>How many phases a ratio needs; odd rates would need a huge table.</summary>
    public static int Phases(int from, int to) => to / Gcd(from, to);

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }

    /// <summary>Feed one sample, then call <see cref="Next"/> until it returns false.</summary>
    public void Push(float s)
    {
        if (--_w < 0) _w = _taps - 1;
        _x[_w] = _x[_w + _taps] = s; // newest first
    }

    public bool Next(out float y)
    {
        y = 0;
        if (_phase >= _l) { _phase -= _l; return false; }
        int h = _phase * _taps;
        for (int k = 0; k < _taps; k++) y += _h[h + k] * _x[_w + k];
        _phase += _m;
        return true;
    }

    public void Reset() { Array.Clear(_x); _w = 0; _phase = 0; }
}
