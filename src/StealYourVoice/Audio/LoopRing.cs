using System;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace StealYourVoice.Audio;

/// <summary>
/// Keeps the last few seconds of what programs play into one output device (WASAPI loopback) in memory —
/// for «Voicemeeter AUX Input» that is Discord, i.e. your friends. Nothing is written to disk until <see cref="Save"/>.
/// </summary>
public sealed class LoopRing : IDisposable
{
    private readonly WasapiLoopbackCapture _cap;
    private readonly WaveFormat _fmt;
    private readonly float[] _ring; // stereo frames
    private readonly int _capFrames;
    private int _write;             // next frame to write
    private long _total;            // frames ever written
    private readonly object _gate = new();

    public string DeviceName { get; }
    public int SampleRate => _fmt.SampleRate;
    public bool Stopped { get; private set; }

    private LoopRing(MMDevice dev, string name, double seconds)
    {
        DeviceName = name;
        _cap = new WasapiLoopbackCapture(dev);
        _fmt = _cap.WaveFormat;
        _capFrames = Math.Max(1, (int)(seconds * _fmt.SampleRate));
        _ring = new float[_capFrames * 2];
        _cap.DataAvailable += OnData;
        _cap.RecordingStopped += (_, _) => Stopped = true;
    }

    /// <summary>Start on the first active output device <paramref name="match"/> accepts. Null if there is none.</summary>
    public static LoopRing? Open(Func<string, bool> match, double seconds)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                string name;
                try { name = dev.FriendlyName; } catch { dev.Dispose(); continue; }
                if (!match(name)) { dev.Dispose(); continue; }
                var r = new LoopRing(dev, name, seconds);
                r._cap.StartRecording();
                return r;
            }
        }
        catch (Exception ex) { Log.Warn("запись друзей: не удалось подключиться — " + ex.Message); }
        return null;
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        int ch = Math.Max(1, _fmt.Channels);
        int bps = _fmt.BitsPerSample / 8;
        if (bps == 0) return;
        bool isFloat = _fmt.Encoding == WaveFormatEncoding.IeeeFloat
                       || (_fmt.Encoding == WaveFormatEncoding.Extensible && _fmt.BitsPerSample == 32);
        int frameBytes = ch * bps;
        lock (_gate)
        {
            for (int off = 0; off + frameBytes <= e.BytesRecorded; off += frameBytes)
            {
                float l = Sample(e.Buffer, off, bps, isFloat);
                float r = ch > 1 ? Sample(e.Buffer, off + bps, bps, isFloat) : l;
                _ring[_write * 2] = l;
                _ring[_write * 2 + 1] = r;
                _write = (_write + 1) % _capFrames;
                _total++;
            }
        }
    }

    private static float Sample(byte[] b, int i, int bps, bool isFloat)
    {
        if (isFloat && bps == 4) return BitConverter.ToSingle(b, i);
        return bps switch
        {
            2 => BitConverter.ToInt16(b, i) / 32768f,
            3 => ((b[i] << 8 | b[i + 1] << 16 | b[i + 2] << 24) >> 8) / 8388608f,
            4 => BitConverter.ToInt32(b, i) / 2147483648f,
            _ => 0f
        };
    }

    /// <summary>The buffered seconds, oldest first, with silence trimmed off both ends. Empty if it was all quiet.</summary>
    public float[] Snapshot()
    {
        float[] all;
        lock (_gate)
        {
            int n = (int)Math.Min(_total, _capFrames);
            all = new float[n * 2];
            int start = (_write - n + _capFrames) % _capFrames;
            for (int i = 0; i < n; i++)
            {
                int k = (start + i) % _capFrames;
                all[i * 2] = _ring[k * 2];
                all[i * 2 + 1] = _ring[k * 2 + 1];
            }
        }

        const float quiet = 0.003f; // about −50 dB
        int frames = all.Length / 2, first = -1, last = -1;
        for (int i = 0; i < frames; i++)
            if (Math.Abs(all[i * 2]) > quiet || Math.Abs(all[i * 2 + 1]) > quiet) { if (first < 0) first = i; last = i; }
        if (first < 0) return Array.Empty<float>();
        int pad = _fmt.SampleRate / 10; // keep 0.1 s around the sound so it doesn't start abruptly
        first = Math.Max(0, first - pad);
        last = Math.Min(frames - 1, last + pad);
        var cut = new float[(last - first + 1) * 2];
        Array.Copy(all, first * 2, cut, 0, cut.Length);
        return cut;
    }

    /// <summary>Write stereo float frames as a 16-bit WAV.</summary>
    public static void Save(string path, float[] stereo, int sampleRate)
    {
        using var w = new WaveFileWriter(path, new WaveFormat(sampleRate, 16, 2));
        var buf = new byte[stereo.Length * 2];
        for (int i = 0; i < stereo.Length; i++)
        {
            short s = (short)Math.Clamp((int)Math.Round(stereo[i] * 32767f), short.MinValue, short.MaxValue);
            buf[i * 2] = (byte)s;
            buf[i * 2 + 1] = (byte)(s >> 8);
        }
        w.Write(buf, 0, buf.Length);
    }

    public void Dispose()
    {
        try { _cap.StopRecording(); } catch { /* ignore */ }
        try { _cap.Dispose(); } catch { /* ignore */ }
    }
}
