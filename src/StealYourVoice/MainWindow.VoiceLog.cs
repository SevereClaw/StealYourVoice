using System;
using System.Collections.Generic;
using System.Linq;

namespace StealYourVoice;

/// <summary>
/// Кто и когда говорил в голосовом канале Discord — для MidnightClips: в клипе под шкалой видно, где говорил
/// каждый друг, и звук Discord можно приглушить в моменты конкретного человека.
/// Сам звук Discord отдаёт одним потоком на всех, поэтому здесь только время: начало и конец каждой фразы.
/// </summary>
public partial class MainWindow
{
    private sealed record VoiceSpan(string Id, string Name, double Start, double End);

    private readonly List<VoiceSpan> _voiceLog = new();
    private readonly Dictionary<string, (string Name, double Start)> _voiceOpen = new();
    // кто сидел в канале вместе со мной (не только говорил) — для подписи «запись · Вася, Петя» на превью клипа
    private readonly List<VoiceSpan> _presenceLog = new();
    private readonly Dictionary<string, (string Name, double Start)> _presenceOpen = new();
    private const double VoiceKeepSeconds = 4 * 3600;   // дольше записи не бывают — старое не храним

    private static double NowEpoch() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>Каждый кадр таймера: сверить, кто говорит сейчас, с открытыми фразами.</summary>
    private void VoiceLogTick()
    {
        double now = NowEpoch();
        PresenceTick(now);
        foreach (var id in _dcSpeaking)
        {
            if (id == _dcUserId || _voiceOpen.ContainsKey(id)) continue;   // свой голос — это дорожка микрофона
            _voiceOpen[id] = (_dcNames.GetValueOrDefault(id, "Друг"), now);
        }
        if (_voiceOpen.Count == 0) return;
        foreach (var id in _voiceOpen.Keys.Where(id => !_dcSpeaking.Contains(id)).ToList())
        {
            var (name, start) = _voiceOpen[id];
            _voiceOpen.Remove(id);
            _voiceLog.Add(new VoiceSpan(id, name, start, now));
        }
        if (_voiceLog.Count > 20000 || (_voiceLog.Count > 0 && now - _voiceLog[0].End > VoiceKeepSeconds))
            _voiceLog.RemoveAll(v => now - v.End > VoiceKeepSeconds);
    }

    private void PresenceTick(double now)
    {
        bool inChannel = _dcChannelId != null && _dcSelfInChannel;
        if (inChannel)
            foreach (var id in _dcCurrent)
                if (id != _dcUserId && !_presenceOpen.ContainsKey(id))
                    _presenceOpen[id] = (_dcNames.GetValueOrDefault(id, "Друг"), now);
        if (_presenceOpen.Count > 0)
            foreach (var id in _presenceOpen.Keys.Where(id => !inChannel || !_dcCurrent.Contains(id)).ToList())
            {
                var (name, start) = _presenceOpen[id];
                _presenceOpen.Remove(id);
                _presenceLog.Add(new VoiceSpan(id, name, start, now));
            }
        if (_presenceLog.Count > 5000 || (_presenceLog.Count > 0 && now - _presenceLog[0].End > VoiceKeepSeconds))
            _presenceLog.RemoveAll(v => now - v.End > VoiceKeepSeconds);
    }

    /// <summary>Фразы, задевающие промежуток [since, until] (секунды Unix). Идущая сейчас — до текущего момента.</summary>
    private object VoicesBetween(double since, double until)
    {
        double now = NowEpoch();
        var list = _voiceLog.Where(v => v.End >= since && v.Start <= until)
            .Select(v => new { id = v.Id, name = v.Name, s = v.Start, e = v.End })
            .Concat(_voiceOpen.Where(o => o.Value.Start <= until)
                .Select(o => new { id = o.Key, name = o.Value.Name, s = o.Value.Start, e = now }))
            .OrderBy(v => v.s)
            .ToList();
        var members = _presenceLog.Where(v => v.End >= since && v.Start <= until)
            .Select(v => (v.Name, v.Start))
            .Concat(_presenceOpen.Values.Where(o => o.Start <= until).Select(o => (o.Name, o.Start)))
            .OrderBy(v => v.Start)
            .Select(v => v.Name)
            .Distinct()
            .ToList();
        return new { ok = true, connected = _dcAuthed, voices = list, members };
    }
}
