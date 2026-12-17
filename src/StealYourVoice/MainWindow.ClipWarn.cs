using System;

namespace StealYourVoice;

/// <summary>
/// Warns over the game when the voice is overloaded: either the sound card itself clips (raw input at full scale —
/// only the GAIN knob fixes that), or the panel's own gain pushes B1 past 0 dB (Discord and recording hear it crackle).
/// One banner, then quiet for a few minutes.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan ClipWindow = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ClipCooldown = TimeSpan.FromMinutes(3);
    private const int ClipHitsToWarn = 3;

    private readonly System.Collections.Generic.Queue<DateTime> _clipHitsIn = new(), _clipHitsOut = new();
    private DateTime _clipWarned = DateTime.MinValue;
    private DateTime _clipLastHit = DateTime.MinValue;

    private void InitClipWarn()
    {
        ClipWarnT.IsChecked = _settings.ClipWarn;
        ClipWarnT.Click += t => { _settings.ClipWarn = t.IsChecked; _settings.Save(); };
    }

    private void ClipWarnTick()
    {
        if (!_settings.ClipWarn || _toolMode is ToolMode.Calib or ToolMode.Diag) return;

        var (l, r) = _vm.StripChannels(_strip, 0);     // raw input: 1.0 = the converter's ceiling
        bool inClip = Math.Max(l, r) >= 0.98f;
        bool outClip = !_fx.ClipPlaying && _vm.BusLevel(_vm.B1Index) >= 1.0f;  // what Discord / recording get (a loud soundboard clip isn't the voice)
        if (!inClip && !outClip) return;

        var now = DateTime.Now;
        // a held peak shows on several ticks in a row: count it once
        if (now - _clipLastHit < TimeSpan.FromMilliseconds(250)) return;
        _clipLastHit = now;
        if (_vm.Get(S("Mute")) >= 0.5f) return; // nobody hears it anyway

        bool warnIn = inClip && Hit(_clipHitsIn, now);
        bool warnOut = !inClip && outClip && Hit(_clipHitsOut, now);
        if (!warnIn && !warnOut) return;
        if (now - _clipWarned < ClipCooldown) return;
        _clipWarned = now;
        _clipHitsIn.Clear();
        _clipHitsOut.Clear();

        string title = warnIn ? "ПЕРЕГРУЗ МИКРОФОНА" : "ГОЛОС ХРИПИТ В DISCORD";
        string sub = warnIn ? "УБАВЬ GAIN НА ЗВУКОВОЙ КАРТЕ" : "УБАВЬ ГРОМКОСТЬ МИКРОФОНА В ПАНЕЛИ";
        _warnToast ??= new BannerToast(200);
        _warnToast.Pop(title, sub, null, false, false);
        Audio.Sfx.Play("cancel");
        StatusText.Text = warnIn
            ? "ПЕРЕГРУЗ НА ВХОДЕ: ЗВУК ХРИПИТ, ПРОГРАММНО НЕ ПОЧИНИТЬ — УБАВЬ GAIN И ЗАПУСТИ АВТОНАСТРОЙКУ"
            : "ПЕРЕГРУЗ НА ВЫХОДЕ B1: УБАВЬ ГРОМКОСТЬ МИКРОФОНА ИЛИ ВКЛЮЧИ КОМПРЕССОР";
        Log.Info("предупреждение: " + (warnIn ? "перегруз на входе микрофона" : "перегруз на выходе B1"));
    }

    private static bool Hit(System.Collections.Generic.Queue<DateTime> hits, DateTime now)
    {
        hits.Enqueue(now);
        while (hits.Count > 0 && now - hits.Peek() > ClipWindow) hits.Dequeue();
        return hits.Count >= ClipHitsToWarn;
    }
}
