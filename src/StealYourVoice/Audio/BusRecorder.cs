using System;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace StealYourVoice.Audio;

/// <summary>
/// Records a few seconds from a Windows recording device (a Voicemeeter bus such as «Voicemeeter Out B1»)
/// into interleaved stereo float at the requested sample rate — the format <see cref="Clip"/> plays.
/// </summary>
public sealed class BusRecorder : IDisposable
{
    private readonly WasapiCapture _cap;
    private readonly WaveFormat _fmt;
    private readonly float[] _buf;     // stereo frames at the device's own rate
    private int _frames;
    private readonly int _maxFrames;
    private readonly object _gate = new();

    public string DeviceName { get; }
    /// <summary>Peak (linear) since the last read, for a meter.</summary>
    public volatile float Peak;
    public bool Full { get { lock (_gate) return _frames >= _maxFrames; } }

    private BusRecorder(MMDevice dev, string name, double seconds)
    {
        DeviceName = name;
        _cap = new WasapiCapture(dev, true, 30);
        _fmt = _cap.WaveFormat;
        _maxFrames = (int)(seconds * _fmt.SampleRate);
        _buf = new float[_maxFrames * 2];
        _cap.DataAvailable += OnData;
    }

    /// <summary>Open the first active recording device that <paramref name="match"/> accepts. Null if none or it is busy.</summary>
    public static BusRecorder? Open(Func<string, bool> match, double seconds, out string error)
    {
        error = "";
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                string name;
                try { name = dev.FriendlyName; } catch { dev.Dispose(); continue; }
                if (!match(name)) { dev.Dispose(); continue; }
                var r = new BusRecorder(dev, name, seconds);
                r._cap.StartRecording();
                return r;
            }
            error = "не нашёл устройство записи Voicemeeter Out B1";
        }
        catch (Exception ex) { error = ex.Message; }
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
        float peak = Peak;
        lock (_gate)
        {
            for (int off = 0; off + frameBytes <= e.BytesRecorded && _frames < _maxFrames; off += frameBytes)
            {
                float l = Sample(e.Buffer, off, bps, isFloat);
                float r = ch > 1 ? Sample(e.Buffer, off + bps, bps, isFloat) : l;
                _buf[_frames * 2] = l;
                _buf[_frames * 2 + 1] = r;
                _frames++;
                float a = Math.Max(Math.Abs(l), Math.Abs(r));
                if (a > peak) peak = a;
            }
        }
        Peak = peak;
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

    /// <summary>Stop and return what was recorded, resampled to <paramref name="rate"/> (linear, good enough for a check).</summary>
    public float[] Finish(int rate)
    {
        try { _cap.StopRecording(); } catch { /* ignore */ }
        int n;
        lock (_gate) n = _frames;
        int src = _fmt.SampleRate;
        if (n == 0) return Array.Empty<float>();
        if (src == rate || src <= 0)
        {
            var copy = new float[n * 2];
            Array.Copy(_buf, copy, n * 2);
            return copy;
        }
        int outN = (int)((long)n * rate / src);
        var res = new float[outN * 2];
        double step = (double)src / rate;
        for (int i = 0; i < outN; i++)
        {
            double pos = i * step;
            int k = (int)pos;
            float t = (float)(pos - k);
            int k2 = Math.Min(k + 1, n - 1);
            res[i * 2] = _buf[k * 2] + (_buf[k2 * 2] - _buf[k * 2]) * t;
            res[i * 2 + 1] = _buf[k * 2 + 1] + (_buf[k2 * 2 + 1] - _buf[k * 2 + 1]) * t;
        }
        return res;
    }

    public void Dispose()
    {
        try { _cap.StopRecording(); } catch { /* ignore */ }
        try { _cap.Dispose(); } catch { /* ignore */ }
    }
}
