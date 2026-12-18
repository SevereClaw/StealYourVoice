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

    public Denoiser() { _st = rnnoise_create(IntPtr.Zero); }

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
            float s = x[i];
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
            x[i] = y;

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
        }
    }

    /// <summary>
    /// For CI: does the bundled dll load, and does it take a fan-like rumble down? Returns a one-line report.
    /// (Loud flat white noise is a bad test: RNNoise barely touches it, by design of its model.)
    /// </summary>
    public static string SelfTest()
    {
        if (!Available) return "FAIL: rnnoise.dll не загрузился";
        using var d = new Denoiser();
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
        double db = 10 * Math.Log10(Math.Max(eout, 1e-12) / ein);
        return (db < -10 ? "OK" : "FAIL") + $": шум ослаблен на {-db:0.0} dB";
    }

    /// <summary>Forget the old audio (the engine was stopped, or the sample rate changed).</summary>
    public void Reset()
    {
        Array.Clear(_in); Array.Clear(_out); Array.Clear(_dry);
        _pos = 0; _fade = 0; _wet = false;
    }

    public void Dispose()
    {
        if (_st != IntPtr.Zero) { rnnoise_destroy(_st); _st = IntPtr.Zero; }
    }
}
