using System;
using System.Runtime.InteropServices;
using System.Text;
using StealYourVoice.Voicemeeter;

namespace StealYourVoice.Audio;

/// <summary>A few seconds of the mic exactly as it arrives, before the noise network and the effects.</summary>
public sealed class RawTap
{
    public readonly float[] Data; // interleaved stereo
    public readonly int Rate;
    public volatile int Pos;      // frames written so far
    public int Frames => Data.Length / 2;
    public RawTap(int rate, double seconds) { Rate = rate; Data = new float[(int)(rate * seconds) * 2]; }
}

/// <summary>A decoded sound being played into the mic (friends hear it) and into AUX (you hear it).</summary>
public sealed class Clip
{
    public float[] Data = Array.Empty<float>(); // interleaved stereo at Voicemeeter's sample rate
    public int Pos;                             // in frames
    public volatile float ToFriends = 1, ToMe = 0.8f;
    public volatile bool Stop;
    public int Frames => Data.Length / 2;
}

/// <summary>
/// Voice changer inserted straight into Voicemeeter's input strip through the official audio callback:
/// Voicemeeter hands us each block of the mic, we change it in place and it goes on to Discord / recording.
/// Runs on Voicemeeter's audio thread: no allocations, no locks in the hot path.
/// </summary>
public sealed unsafe class VoiceFx : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct AudioInfo { public int SampleRate, Samples; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioBuffer
    {
        public int SampleRate, Samples, Inputs, Outputs;
        public fixed long Read[128];
        public fixed long Write[128];
    }

    public readonly VoiceParams P = new();
    public bool Registered { get; private set; }
    public int SampleRate => _sr;

    /// <summary>Set by the UI thread; the audio thread plays it and clears it when done.</summary>
    public volatile Clip? Clip;
    /// <summary>Set by the UI thread to record the untouched mic; the audio thread fills it and lets it go when full.</summary>
    public volatile RawTap? Tap;
    public bool ClipPlaying => Clip != null;
    public string LastError { get; private set; } = "";

    private readonly VmNative.AudioCallback _cb; // keep the delegate alive while Voicemeeter holds its pointer
    private VoiceChain _chain = new(48000);
    private volatile bool _fresh;      // the stream has just (re)started: whatever the effects remember is stale
    private volatile int _sr = 48000;
    private volatile int _blocks;     // blocks processed so far: the only honest sign that the insert is alive
    private int _seenBlocks, _stalled; // UI thread only, see KeepAlive
    private readonly Denoiser? _dnL, _dnR;

    /// <summary>The noise network can work at Voicemeeter's current rate (all the usual ones).</summary>
    public bool DenoiseRateOk => Denoiser.Supports(_sr);

    public VoiceFx()
    {
        _cb = OnAudio;
        if (Denoiser.Available) { _dnL = new Denoiser(); _dnR = new Denoiser(); }
    }

    public bool Start()
    {
        if (Registered) return true;
        try
        {
            var name = new byte[64];
            Encoding.ASCII.GetBytes("Steal Your Voice").CopyTo(name, 0);
            int r = VmNative.AudioCallbackRegister(VmNative.ModeInputInsert, _cb, IntPtr.Zero, name);
            if (r == 1)
            {
                var other = Encoding.ASCII.GetString(name).TrimEnd('\0');
                LastError = $"Обработку Voicemeeter уже заняла программа «{other}».";
                return false;
            }
            if (r != 0) { LastError = $"Voicemeeter не дал подключить обработку (код {r})."; return false; }
            _fresh = true;
            VmNative.AudioCallbackStart();
            Registered = true;
            _seenBlocks = _blocks;
            _stalled = 0;
            LastError = "";
            return true;
        }
        catch (EntryPointNotFoundException) { LastError = "Эта версия Voicemeeter не умеет подключать обработку — обнови Voicemeeter."; }
        catch (Exception ex) { LastError = ex.Message; }
        return false;
    }

    public void Stop()
    {
        if (!Registered) return;
        try { VmNative.AudioCallbackStop(); } catch { /* ignore */ }
        try { VmNative.AudioCallbackUnregister(); } catch { /* ignore */ }
        Registered = false;
    }

    /// <summary>Registered, but no sound has come through for a couple of KeepAlive calls.</summary>
    public bool Stalled => Registered && _stalled >= 2;

    /// <summary>
    /// Call about once a second. Voicemeeter stops our stream whenever its audio engine restarts (a mic or headphones
    /// switched, a program took or released a device) and expects us to start it again; until then the mic goes
    /// through untouched. No new blocks since the last call → start the stream; still nothing → register from scratch.
    /// </summary>
    /// <returns>false — the insert is lost and could not be taken back (see LastError)</returns>
    public bool KeepAlive()
    {
        if (!Registered) return false;
        int now = _blocks;
        if (now != _seenBlocks)
        {
            if (_stalled > 0) Log.Info("обработка микрофона снова работает");
            _seenBlocks = now;
            _stalled = 0;
            return true;
        }
        _stalled++;
        if (_stalled == 1)
        {
            Log.Info("Voicemeeter остановил обработку микрофона — запускаю снова");
            try { VmNative.AudioCallbackStart(); } catch { /* registered again below */ }
        }
        else if (_stalled % 4 == 0) // the engine may simply have no device right now, so don't hammer it
        {
            int stalled = _stalled;
            Stop();
            if (!Start()) return false;
            _stalled = stalled; // Start() begins a new count, but no sound has come through yet
        }
        return true;
    }

    public void Dispose()
    {
        Stop();
        _dnL?.Dispose();
        _dnR?.Dispose();
    }

    private int OnAudio(IntPtr user, int command, IntPtr data, int nnn)
    {
        try
        {
            switch (command)
            {
                case VmNative.CbStarting:
                    _dnL?.Reset(); _dnR?.Reset();
                    _fresh = true;
                    goto case VmNative.CbChange;
                case VmNative.CbChange:
                    var info = (AudioInfo*)data;
                    if (info != null && info->SampleRate > 0 && info->SampleRate != _sr) Reset(info->SampleRate);
                    break;

                case VmNative.CbBufferIn:
                    Process((AudioBuffer*)data);
                    break;
            }
        }
        catch { /* never take Voicemeeter's audio thread down */ }
        return 0;
    }

    private void Reset(int sr)
    {
        _sr = sr;
        _chain = new VoiceChain(sr);
        _dnL?.SetRate(sr); _dnR?.SetRate(sr);
    }

    private void Process(AudioBuffer* b)
    {
        if (b == null) return;
        _blocks++;
        int n = b->Samples, ins = Math.Min(b->Inputs, 128), outs = Math.Min(b->Outputs, 128);
        if (b->SampleRate > 0 && b->SampleRate != _sr) Reset(b->SampleRate);

        // insert mode: every channel must be passed through, or it goes silent
        for (int i = 0; i < ins && i < outs; i++)
        {
            float* src = (float*)b->Read[i], dst = (float*)b->Write[i];
            if (src == null || dst == null || src == dst) continue;
            Buffer.MemoryCopy(src, dst, n * 4L, n * 4L);
        }

        int ch = P.Strip * 2; // hardware strips are stereo: L, R
        if (ch + 1 >= outs) return;
        var tap = Tap;
        if (tap != null)
        {
            float* tl = (float*)b->Write[ch], tr = (float*)b->Write[ch + 1];
            int at = tap.Pos, m = tap.Rate == _sr ? Math.Min(n, tap.Frames - at) : 0;
            for (int i = 0; i < m; i++) { tap.Data[(at + i) * 2] = tl[i]; tap.Data[(at + i) * 2 + 1] = tr[i]; }
            tap.Pos = at + m;
            if (m == 0 || tap.Pos >= tap.Frames) Tap = null;
        }
        // noise first: the effects shouldn't be "cleaned", and the fans shouldn't become a demon's breath
        if (_dnL != null && _dnR != null)
        {
            bool dn = P.Denoise && DenoiseRateOk;
            float mix = Math.Clamp(P.DenoiseMix, 0f, 1f);
            _dnL.Run((float*)b->Write[ch], n, dn, mix);
            _dnR.Run((float*)b->Write[ch + 1], n, dn, mix);
        }
        if (_fresh) { _fresh = false; _chain.Restart(); }
        _chain.Run((float*)b->Write[ch], (float*)b->Write[ch + 1], n, P);

        // soundboard: after the effects, so the sound itself isn't turned into a demon
        var clip = Clip;
        if (clip == null) return;
        int aux = P.AuxChannel;
        float* ml = (float*)b->Write[ch], mr = (float*)b->Write[ch + 1];
        float* al = aux >= 0 && aux + 1 < outs ? (float*)b->Write[aux] : null;
        float* ar = aux >= 0 && aux + 1 < outs ? (float*)b->Write[aux + 1] : null;
        float vf = clip.ToFriends, vm = clip.ToMe;
        var d = clip.Data;
        int frames = clip.Frames, pos = clip.Pos;
        bool stop = clip.Stop;
        for (int i = 0; i < n && pos < frames; i++, pos++)
        {
            float fade = stop ? 1f - (float)i / n : 1f; // stopping fades out over one block instead of clicking
            float l = d[pos * 2] * fade, r = d[pos * 2 + 1] * fade;
            ml[i] += l * vf;
            mr[i] += r * vf;
            if (al != null) { al[i] += l * vm; ar[i] += r * vm; }
        }
        clip.Pos = pos;
        if (stop || pos >= frames) Clip = null;
    }
}
