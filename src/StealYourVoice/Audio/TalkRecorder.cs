using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace StealYourVoice.Audio;

/// <summary>
/// Records a whole conversation into one file: your voice exactly as friends get it (bus B1, a recording device)
/// mixed with your friends (what Discord plays into «Voicemeeter AUX Input», caught by loopback).
/// The two streams come from different devices, so they are lined up by the wall clock: whatever doesn't arrive
/// in time (Discord silent, a device hiccup) becomes silence instead of shifting the rest.
/// Written as WAV while recording (crash-safe), turned into MP3 at the end.
/// </summary>
public sealed class TalkRecorder : IDisposable
{
    public const int Rate = 48000;
    private const double SafetySec = 0.35; // mix only what is at least this old: late packets still make it

    private sealed class Track : IDisposable
    {
        public readonly string Name;
        private readonly IWaveIn _cap;
        private readonly WaveFormat _fmt;
        private readonly bool _isFloat;
        private readonly bool _resample;
        private readonly double _step;
        private double _phase;
        private float _lastL, _lastR;
        public readonly List<float> Buf = new(); // stereo frames not mixed yet
        public long Total;                        // frames ever put in (silence padding included)
        public readonly object Gate = new();
        public volatile float Peak;
        public bool Stopped;

        public Track(string name, IWaveIn cap)
        {
            Name = name;
            _cap = cap;
            _fmt = cap.WaveFormat;
            _isFloat = _fmt.Encoding == WaveFormatEncoding.IeeeFloat
                       || (_fmt.Encoding == WaveFormatEncoding.Extensible && _fmt.BitsPerSample == 32);
            _resample = _fmt.SampleRate != Rate;
            _step = (double)_fmt.SampleRate / Rate;
            _cap.DataAvailable += OnData;
            _cap.RecordingStopped += (_, _) => Stopped = true;
        }

        public void Start() => _cap.StartRecording();

        private void OnData(object? s, WaveInEventArgs e)
        {
            int ch = Math.Max(1, _fmt.Channels), bps = _fmt.BitsPerSample / 8;
            if (bps == 0) return;
            int frame = ch * bps;
            float peak = Peak;
            lock (Gate)
            {
                for (int off = 0; off + frame <= e.BytesRecorded; off += frame)
                {
                    float l = Sample(e.Buffer, off, bps, _isFloat);
                    float r = ch > 1 ? Sample(e.Buffer, off + bps, bps, _isFloat) : l;
                    float a = Math.Max(Math.Abs(l), Math.Abs(r));
                    if (a > peak) peak = a;
                    if (!_resample) { Add(l, r); continue; }
                    // streaming linear resampler to 48 kHz
                    while (_phase <= 1.0)
                    {
                        float t = (float)_phase;
                        Add(_lastL + (l - _lastL) * t, _lastR + (r - _lastR) * t);
                        _phase += _step; // input samples per output sample
                    }
                    _phase -= 1.0;
                    _lastL = l;
                    _lastR = r;
                }
            }
            Peak = peak;
        }

        private void Add(float l, float r)
        {
            Buf.Add(l);
            Buf.Add(r);
            Total++;
        }

        /// <summary>Under the lock: fill a gap with silence so this track reaches <paramref name="frame"/>.</summary>
        public void PadTo(long frame)
        {
            for (long i = Total; i < frame; i++) { Buf.Add(0); Buf.Add(0); }
            if (frame > Total) Total = frame;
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

        public void Dispose()
        {
            try { _cap.StopRecording(); } catch { /* ignore */ }
            try { _cap.Dispose(); } catch { /* ignore */ }
        }
    }

    private readonly List<Track> _tracks = new();
    private readonly WaveFileWriter _writer;
    private readonly Stopwatch _clock = new();
    private readonly Timer _timer;
    private readonly object _mixGate = new();
    private long _mixed;          // frames written to the file
    private DateTime _lastFlush = DateTime.Now;
    private bool _finished;

    public string WavPath { get; }
    public string VoiceDevice { get; }
    public string? FriendsDevice { get; }
    public TimeSpan Length => TimeSpan.FromSeconds(Interlocked.Read(ref _mixed) / (double)Rate);
    public float VoicePeak => Take(0);
    public float FriendsPeak => Take(1);
    /// <summary>Set when writing failed (disk full…): the recording stopped by itself.</summary>
    public string? Error { get; private set; }

    private float Take(int i)
    {
        if (i >= _tracks.Count) return 0;
        var p = _tracks[i].Peak;
        _tracks[i].Peak = p * 0.5f;
        return p;
    }

    private TalkRecorder(string wavPath, Track voice, Track? friends)
    {
        WavPath = wavPath;
        VoiceDevice = voice.Name;
        FriendsDevice = friends?.Name;
        _tracks.Add(voice);
        if (friends != null) _tracks.Add(friends);
        _writer = new WaveFileWriter(wavPath, new WaveFormat(Rate, 16, 2));
        _clock.Start();
        foreach (var t in _tracks) t.Start();
        _timer = new Timer(_ => Mix(false), null, 250, 250);
    }

    /// <summary>
    /// Start recording. <paramref name="voice"/> picks the recording device with your voice (B1),
    /// <paramref name="friends"/> the output device Discord plays into (may find none: then it's your voice only).
    /// </summary>
    public static TalkRecorder? Start(string wavPath, Func<string, bool> voice, Func<string, bool> friends, out string error)
    {
        error = "";
        Track? v = null, f = null;
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                string name;
                try { name = dev.FriendlyName; } catch { dev.Dispose(); continue; }
                if (v == null && voice(name)) v = new Track(name, new WasapiCapture(dev, true, 50));
                else dev.Dispose();
            }
            if (v == null) { error = "не нашёл устройство записи «Voicemeeter Out B1»"; return null; }

            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                string name;
                try { name = dev.FriendlyName; } catch { dev.Dispose(); continue; }
                if (f == null && friends(name)) f = new Track(name, new WasapiLoopbackCapture(dev));
                else dev.Dispose();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(wavPath)!);
            return new TalkRecorder(wavPath, v, f);
        }
        catch (Exception ex)
        {
            v?.Dispose();
            f?.Dispose();
            error = ex.Message;
            return null;
        }
    }

    private void Mix(bool final)
    {
        lock (_mixGate)
        {
            if (_finished) return;
            try
            {
                long target;
                if (final)
                {
                    target = _mixed;
                    foreach (var t in _tracks) lock (t.Gate) target = Math.Max(target, t.Total);
                }
                else target = (long)((_clock.Elapsed.TotalSeconds - SafetySec) * Rate);
                long n = target - _mixed;
                if (n <= 0) return;

                var outBuf = new float[n * 2];
                foreach (var t in _tracks)
                {
                    lock (t.Gate)
                    {
                        t.PadTo(target); // anything that didn't come in time is silence
                        int take = (int)Math.Min(n * 2, t.Buf.Count);
                        for (int i = 0; i < take; i++) outBuf[i] += t.Buf[i];
                        t.Buf.RemoveRange(0, take);
                        // a device whose clock runs fast slowly piles up: keep at most 2 s ahead
                        int max = Rate * 2 * 2;
                        if (t.Buf.Count > max) t.Buf.RemoveRange(0, t.Buf.Count - max);
                    }
                }

                var bytes = new byte[outBuf.Length * 2];
                for (int i = 0; i < outBuf.Length; i++)
                {
                    short s = (short)Math.Clamp((int)Math.Round(outBuf[i] * 32767f), short.MinValue, short.MaxValue);
                    bytes[i * 2] = (byte)s;
                    bytes[i * 2 + 1] = (byte)(s >> 8);
                }
                _writer.Write(bytes, 0, bytes.Length);
                Interlocked.Exchange(ref _mixed, target);

                if ((DateTime.Now - _lastFlush).TotalSeconds >= 5)
                {
                    _writer.Flush(); // keeps the WAV header valid: a crash still leaves a playable file
                    _lastFlush = DateTime.Now;
                }
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                Log.Error("запись разговора: не удалось записать", ex);
                _finished = true;
                try { _timer.Dispose(); } catch { /* ignore */ }
                foreach (var t in _tracks) t.Dispose();
                try { _writer.Dispose(); } catch { /* ignore */ }
            }
        }
    }

    /// <summary>Stop capturing and close the WAV. Safe to call twice.</summary>
    public void Finish()
    {
        try { _timer.Dispose(); } catch { /* ignore */ }
        foreach (var t in _tracks) t.Dispose();
        Mix(true);
        lock (_mixGate)
        {
            if (_finished) return;
            _finished = true;
            try { _writer.Dispose(); } catch { /* ignore */ }
        }
    }

    public void Dispose() => Finish();

    /// <summary>WAV → MP3 with the Windows encoder. Returns the MP3 path, or null (the WAV is then kept).</summary>
    public static string? ToMp3(string wavPath, int bitrate = 160000)
    {
        var mp3 = Path.ChangeExtension(wavPath, ".mp3");
        try
        {
            MediaFoundationApi.Startup();
            using (var reader = new WaveFileReader(wavPath))
                MediaFoundationEncoder.EncodeToMp3(reader, mp3, bitrate);
            File.Delete(wavPath);
            return mp3;
        }
        catch (Exception ex)
        {
            Log.Error("запись разговора: MP3 не получился, оставляю WAV", ex);
            try { if (File.Exists(mp3)) File.Delete(mp3); } catch { /* ignore */ }
            return null;
        }
    }
}
