using System;
using System.Linq;
using System.Runtime.InteropServices;
using StealYourVoice.Audio;

namespace StealYourVoice;

/// <summary>
/// Left Alt + the keyboard's volume knob: turns the program that is playing right now up or down on its own
/// (Windows mixer), instead of everything. Left Alt + pressing the knob mutes / unmutes just that program.
/// «Right now» = the window in focus if it has sound, else the last such program, else the loudest one.
/// The plain knob (without Alt) keeps doing what it did. (Win was tried first: Windows insists on opening Start.)
/// </summary>
public partial class MainWindow
{
    private const int GameVolUpId = 0x5363, GameVolDownId = 0x5364, GameVolMuteId = 0x5365;
    private const int GameVolStep = 4; // % per click of the knob

    private static readonly string[] NotAGame =
        { "StealYourVoice", "Discord", "DiscordPTB", "DiscordCanary", "DiscordDevelopment", "explorer", "ShellExperienceHost" };

    private AppAudio? _gameVolTarget;
    private DateTime _gameVolLast = DateTime.MinValue;
    private string? _gameVolLastProc;
    private bool _gameKnobOn;

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    /// <summary>
    /// A window opens its menu when Alt goes down and up with no other key in between — and the knob's key
    /// never reaches it, we take it. So press an unused key (vk 0xE8, unassigned) under the held Alt:
    /// the window then counts it as an Alt-combo and leaves its menu closed. Nothing else reacts to that key.
    /// </summary>
    private static void MaskAltRelease()
    {
        const uint KEYEVENTF_KEYUP = 0x0002;
        keybd_event(0xE8, 0, 0, UIntPtr.Zero);
        keybd_event(0xE8, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private void InitGameVolume()
    {
        GameKnobT.IsChecked = _settings.GameKnob;
        GameKnobT.Click += t =>
        {
            _settings.GameKnob = t.IsChecked;
            _settings.Save();
            SyncGameKnob();
            StatusText.Text = t.IsChecked
                ? "ЛЕВЫЙ ALT + РЕГУЛЯТОР ГРОМКОСТИ — ГРОМКОСТЬ ИГРЫ, ЛЕВЫЙ ALT + НАЖАТЬ НА РЕГУЛЯТОР — ВЫКЛЮЧИТЬ ЕЁ ЗВУК"
                : "ALT + РЕГУЛЯТОР ГРОМКОСТИ БОЛЬШЕ НЕ ТРОГАЕТ ИГРУ";
        };
    }

    private void SyncGameKnob()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (_settings.GameKnob == _gameKnobOn) return;
        if (_settings.GameKnob)
        {
            const uint MOD_ALT = 0x0001; // Windows can't tell left from right Alt here: checked on each press
            bool ok = RegisterHotKey(_hwnd, GameVolUpId, MOD_ALT, 0xAF)
                    & RegisterHotKey(_hwnd, GameVolDownId, MOD_ALT, 0xAE)
                    & RegisterHotKey(_hwnd, GameVolMuteId, MOD_ALT, 0xAD);
            if (!ok) Log.Warn("Alt + регулятор громкости: Windows не дала занять сочетание (занято другой программой?)");
        }
        else
        {
            UnregisterHotKey(_hwnd, GameVolUpId);
            UnregisterHotKey(_hwnd, GameVolDownId);
            UnregisterHotKey(_hwnd, GameVolMuteId);
        }
        _gameKnobOn = _settings.GameKnob;
    }

    private bool OnGameVolumeKey(int id)
    {
        if (id != GameVolUpId && id != GameVolDownId && id != GameVolMuteId) return false;
        MaskAltRelease(); // otherwise letting go of Alt can open the window's menu
        if ((GetAsyncKeyState(0xA4) & 0x8000) == 0)
        {
            // right Alt: the hotkey still swallowed the key, so do what the plain knob does — the Windows volume
            KnobToSystem(id);
            return true;
        }

        // while the knob keeps turning, stay on the same program (and don't re-scan the mixer every click)
        bool rolling = (DateTime.Now - _gameVolLast).TotalSeconds < 1.5 && _gameVolTarget != null;
        var app = rolling ? _gameVolTarget : PickGameForVolume();
        _gameVolLast = DateTime.Now;
        if (app == null)
        {
            ShowPresetBanner("ГРОМКОСТЬ ИГРЫ", "НЕ НАШЁЛ, ЧТО СЕЙЧАС ИГРАЕТ", true);
            return true;
        }
        _gameVolTarget = app;
        _gameVolLastProc = app.Process;

        bool muted = app.Mute;
        int pct = (int)Math.Round(app.Volume * 100);
        bool up = id == GameVolUpId;
        if (id == GameVolMuteId)
        {
            muted = !muted;
            app.Mute = muted;
        }
        else
        {
            if (muted) { app.Mute = false; muted = false; }
            // snap to the step grid so 37 % → 40 / 36, not 41 / 33
            pct = up ? (pct / GameVolStep + 1) * GameVolStep : ((pct + GameVolStep - 1) / GameVolStep - 1) * GameVolStep;
            pct = Math.Clamp(pct, 0, 100);
            app.Volume = pct / 100f;
        }

        var name = app.Title.Length > 30 ? app.Title[..28] + "…" : app.Title;
        _volToast ??= new VolumeToast();
        _volToast.ShowPercent(name.ToUpperInvariant(), pct, muted, up);
        return true;
    }

    /// <summary>The knob's own job on the default output (our Alt hotkey took the key away from Windows).</summary>
    private static void KnobToSystem(int id)
    {
        try
        {
            using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var dev = en.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
            var vol = dev.AudioEndpointVolume;
            if (id == GameVolMuteId) vol.Mute = !vol.Mute;
            else
            {
                if (vol.Mute) vol.Mute = false;
                if (id == GameVolUpId) vol.VolumeStepUp(); else vol.VolumeStepDown();
            }
        }
        catch (Exception e) { Log.Warn("Правый Alt + регулятор: не удалось поменять громкость Windows: " + e.Message); }
    }

    /// <summary>The window in focus if it plays sound; else the last program we turned; else the loudest one.</summary>
    private AppAudio? PickGameForVolume()
    {
        var apps = AppMixer.List()
            .Where(a => !NotAGame.Contains(a.Process, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (apps.Count == 0) return null;

        var fg = ForegroundProcessName();
        var hit = fg == null ? null : apps.FirstOrDefault(a => string.Equals(a.Process, fg, StringComparison.OrdinalIgnoreCase));
        if (hit != null) return hit;

        if (_gameVolLastProc != null)
        {
            hit = apps.FirstOrDefault(a => string.Equals(a.Process, _gameVolLastProc, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
        }

        var loudest = apps.OrderByDescending(a => a.Peak).First();
        return loudest.Peak > 0.001f ? loudest : null;
    }
}
