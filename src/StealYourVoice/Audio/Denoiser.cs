using System;
using System.Runtime.InteropServices;

namespace StealYourVoice.Audio;

/// <summary>
/// RNNoise (Xiph, BSD) — a small neural network that keeps the voice and removes keyboard, fans, hum.
/// rnnoise.dll is built from the original sources by CI and travels inside the exe.
/// Works on 480-sample frames at 48 kHz, so the voice gets 10 ms later. One instance per channel.
/// Runs on Voicemeeter's audio thread: no allocations after construction.
/// </summary>
public sealed unsafe class Denoiser : IDisposable
{
    private const string Dll = "rnnoise";
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr rnnoise_create(IntPtr model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void rnnoise_destroy(IntPtr st);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int rnnoise_init(IntPtr st, IntPtr model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float rnnoise_process_frame(IntPtr st, float* outp, float* inp);

    public const int Frame = 480;
    private const float Scale = 32768f; // RNNoise expects 16-bit sample values

    private static bool? _available;

    /// <summary>Whether rnnoise.dll loads on this machine (checked once).</summary>
    public static bool Available
    {
        get
        {
            if (_available is bool b) return b;
            try
            {
                var st = rnnoise_create(IntPtr.Zero);
                if (st != IntPtr.Zero) rnnoise_destroy(st);
                _available = st != IntPtr.Zero;
            }
            catch (Exception e)
            {
                Log.Warn("ИИ-шумодав: не загрузился rnnoise.dll: " + e.Message);
                _available = false;
            }
            return _available.Value;
        }
    }

    private IntPtr _st;
    private readonly float[] _in = new float[Frame], _out = new float[Frame], _dry = new float[Frame];
    private int _pos;
    private int _fade;   // samples left in a fade between dry and denoised voice
    private bool _wet;   // denoised voice is what goes out (or is fading in)

    // the network only knows 48 kHz: at any other rate the voice goes there and back
    private StreamResampler? _up, _down;
    private readonly float[] _ring = new float[64];
    private int _ringR, _ringW, _prefill;

    public Denoiser() { _st = rnnoise_create(IntPtr.Zero); }

    public static bool Supports(int rate) =>
        rate == 48000 || (rate is >= 8000 and <= 192000 && StreamResampler.Phases(rate, 48000) <= 1000 && StreamResampler.Phases(48000, rate) <= 1000);

    /// <summary>The rate of what <see cref="Run"/> gets. Allocates, so only when the rate really changes.</summary>
    public void SetRate(int rate)
    {
        bool convert = rate != 48000 && Supports(rate);
        _up = convert ? new StreamResampler(rate, 48000) : null;
        _down = convert ? new StreamResampler(48000, rate) : null;
        _prefill = 2 + 2 * ((rate + 47999) / 48000); // the converters give samples in uneven portions
        Reset();
    }

    /// <summary>
    /// Denoise in place. With on = false the delay line keeps running dry (no network), so turning it
    /// on and off never shifts the voice in time or clicks: it only crossfades over one frame.
    /// </summary>
    /// <param name="mix">0..1: how much of the cleaned voice replaces the original (1 = all of it).</param>
    public void Run(float* x, int n, bool on, float mix = 1f)
    {
        if (x == null || _st == IntPtr.Zero) return;
        if (on != _wet)
        {
            _wet = on;
            _fade = Frame;
            if (on) rnnoise_init(_st, IntPtr.Zero); // fresh start, no leftovers from minutes ago
        }

        for (int i = 0; i < n; i++)
        {
            if (_up == null || _down == null) { x[i] = Step(x[i], mix); continue; }
            _up.Push(x[i]);
            while (_up.Next(out float s48))
            {
                _down.Push(Step(s48, mix));
                while (_down.Next(out float o)) _ring[_ringW++ & 63] = o;
            }
            x[i] = _ringR != _ringW ? _ring[_ringR++ & 63] : 0f;
        }
    }

    /// <summary>One sample at 48 kHz.</summary>
    private float Step(float s, float mix)
    {
        // what left the frame a whole frame ago: denoised and dry copies of the same moment
        float dry = _dry[_pos];
        float wet = dry + (_out[_pos] / Scale - dry) * mix;
        float y;
        if (_fade > 0)
        {
            float k = (float)_fade / Frame; _fade--;
            y = _wet ? wet * (1 - k) + dry * k : dry * (1 - k) + wet * k;
        }
        else y = _wet ? wet : dry;
        _in[_pos] = s * Scale;
        if (++_pos == Frame)
        {
            _pos = 0;
            fixed (float* pi = _in, po = _out, pd = _dry)
            {
                for (int j = 0; j < Frame; j++) pd[j] = pi[j] / Scale;
                if (_wet || _fade > 0) rnnoise_process_frame(_st, po, pi);
                else Buffer.MemoryCopy(pi, po, Frame * 4L, Frame * 4L);
            }
        }
        return y;
    }

    /// <summary>
    /// A finished stereo recording with the noise removal at this strength (mix &lt; 0 = untouched), for comparing by ear.
    /// The first second is run twice, so the network already knows the noise when the recording starts.
    /// </summary>
    public static float[] Render(float[] stereo, int rate, float mix)
    {
        var res = (float[])stereo.Clone();
        if (mix < 0 || !Available || !Supports(rate)) return res;
        int n = stereo.Length / 2, warm = Math.Min(n, rate);
        var ch = new float[warm + n];
        for (int c = 0; c < 2; c++)
        {
            for (int i = 0; i < warm; i++) ch[i] = stereo[i * 2 + c];
            for (int i = 0; i < n; i++) ch[warm + i] = stereo[i * 2 + c];
            using var d = new Denoiser();
            d.SetRate(rate);
            fixed (float* p = ch) d.Run(p, ch.Length, true, mix);
            for (int i = 0; i < n; i++) res[i * 2 + c] = ch[warm + i];
        }
        return res;
    }

    /// <summary>
    /// For CI: does the bundled dll load, and does it take a fan-like rumble down? Returns a one-line report.
    /// (Loud flat white noise is a bad test: RNNoise barely touches it, by design of its model.)
    /// </summary>
    public static string SelfTest()
    {
        if (!Available) return "FAIL: rnnoise.dll не загрузился";
        var report = "";
        bool ok = true;
        foreach (int rate in new[] { 48000, 44100, 96000 })
        {
            double noise = RumbleDrop(rate), tone = ToneError(rate);
            ok &= noise < -10 && tone < -50;
            report += $"; {rate} Гц: шум {noise:0.0} dB, искажение без шумодава {tone:0} dB";
        }
        return (ok ? "OK" : "FAIL") + report;
    }

    /// <summary>With the network off a tone must come out as it went in (only later): catches gaps and drift of the converters.</summary>
    private static double ToneError(int rate)
    {
        using var d = new Denoiser();
        d.SetRate(rate);
        var buf = new float[512];
        double w = 2 * Math.PI * 1000 / rate, ss = 0, cc = 0, all = 0;
        int t = 0, count = 0;
        for (int block = 0; block < 600; block++)
        {
            for (int i = 0; i < buf.Length; i++) buf[i] = (float)(0.5 * Math.Sin(w * (t + i)));
            fixed (float* p = buf) d.Run(p, buf.Length, false);
            for (int i = 0; i < buf.Length; i++, t++)
            {
                if (block < 100) continue;
                ss += buf[i] * Math.Sin(w * t); cc += buf[i] * Math.Cos(w * t); all += buf[i] * buf[i]; count++;
            }
        }
        // what's left after taking the tone itself out; a wrong level counts as an error too
        double amp = 2 * Math.Sqrt(ss * ss + cc * cc) / count;
        double rest = Math.Max(0, all / count - amp * amp / 2) + (amp - 0.5) * (amp - 0.5) / 2;
        return 10 * Math.Log10(Math.Max(rest, 1e-12) / 0.125);
    }

    private static double RumbleDrop(int rate)
    {
        using var d = new Denoiser();
        d.SetRate(rate);
        var rnd = new Random(1);
        var buf = new float[512];
        double ein = 0, eout = 0, lp = 0;
        for (int block = 0; block < 300; block++) // ~3.2 s of rumble in Voicemeeter-sized blocks
        {
            for (int i = 0; i < buf.Length; i++)
            {
                lp = 0.95 * lp + 0.05 * (rnd.NextDouble() - 0.5); // low-passed noise, like a fan or a PC hum
                buf[i] = (float)(lp * 6 * 0.05);
            }
            double bi = 0; foreach (var v in buf) bi += v * v;
            fixed (float* p = buf) d.Run(p, buf.Length, true, 1f);
            if (block < 100) continue; // let the network settle
            ein += bi;
            foreach (var v in buf) eout += v * v;
        }
        return 10 * Math.Log10(Math.Max(eout, 1e-12) / ein);
    }

    /// <summary>Forget the old audio (the engine was stopped, or the sample rate changed).</summary>
    public void Reset()
    {
        Array.Clear(_in); Array.Clear(_out); Array.Clear(_dry);
        _pos = 0; _fade = 0; _wet = false;
        _up?.Reset(); _down?.Reset();
        Array.Clear(_ring);
        _ringR = 0; _ringW = _up == null ? 0 : _prefill;
    }

    public void Dispose()
    {
        if (_st != IntPtr.Zero) { rnnoise_destroy(_st); _st = IntPtr.Zero; }
    }
}
