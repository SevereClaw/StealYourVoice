using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace StealYourVoice;

/// <summary>
/// «Отошёл от компьютера»: the mic switches off when Windows is locked (Win+L) or when nobody has touched
/// the mouse or keyboard and nobody has spoken for a few minutes. It comes back by itself on return,
/// but only if it was us who switched it off. Skipped in push-to-talk: the mic is closed there anyway.
/// </summary>
public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    private static readonly int[] AwayChoices = { 0, 5, 10, 15, 30 };
    private const double SpeechDb = -38;          // pre-fader peak that counts as "someone is talking"

    private bool _awayMuted;                      // we switched the mic off and owe it back
    private string _awayWhy = "";
    private DateTime _awaySince;
    private DateTime _lastSpeech = DateTime.Now;
    private int _speechRun;
    private bool _locked;

    private void InitAway()
    {
        AwayLockT.IsChecked = _settings.AwayOnLock;
        AwayLockT.Click += t => { _settings.AwayOnLock = t.IsChecked; _settings.Save(); };
        AwayIdleBtn.Click += _ =>
        {
            int i = Array.IndexOf(AwayChoices, _settings.AwayIdleMin);
            _settings.AwayIdleMin = AwayChoices[(i + 1) % AwayChoices.Length];
            _settings.Save();
            UpdateAwayBtn();
        };
        UpdateAwayBtn();
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private void UpdateAwayBtn() =>
        AwayIdleBtn.Text = _settings.AwayIdleMin == 0 ? "НЕ У КОМПА: НЕ СЛЕДИТЬ" : $"НЕ У КОМПА {_settings.AwayIdleMin} МИН — ВЫКЛ. МИКРОФОН";

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            switch (e.Reason)
            {
                case SessionSwitchReason.SessionLock:
                case SessionSwitchReason.ConsoleDisconnect:
                case SessionSwitchReason.RemoteDisconnect:
                    _locked = true;
                    if (_settings.AwayOnLock) GoAway("компьютер заблокирован");
                    break;
                case SessionSwitchReason.SessionUnlock:
                case SessionSwitchReason.ConsoleConnect:
                case SessionSwitchReason.RemoteConnect:
                    _locked = false;
                    _lastSpeech = DateTime.Now;
                    ComeBack();
                    break;
            }
        });
    }

    private static TimeSpan IdleFor()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref li)) return TimeSpan.Zero;
        uint ms = unchecked((uint)Environment.TickCount - li.dwTime);
        return TimeSpan.FromMilliseconds(ms);
    }

    /// <summary>Every UI tick (~30 per second when visible, slower in the tray).</summary>
    private void AwayTick()
    {
        if (!_vm.IsConnected) return;

        // speech on the raw input (before mute) — also what brings the mic back after a silent gamepad session
        var (l, r) = _vm.StripChannels(_strip, 0);
        if (Controls.P5.ToDb(Math.Max(l, r)) > SpeechDb) { if (++_speechRun >= 3) _lastSpeech = DateTime.Now; }
        else _speechRun = 0;

        if (_awayMuted)
        {
            // they switched the mic on themselves (hotkey, button, another program): it's theirs again
            if (_vm.Get(S("Mute")) < 0.5f) { _awayMuted = false; return; }
            if (_locked) return;
            if (IdleFor() < TimeSpan.FromSeconds(2) || (DateTime.Now - _lastSpeech) < TimeSpan.FromSeconds(1))
                ComeBack();
            return;
        }

        if (_settings.AwayIdleMin == 0 || _locked) return;
        var limit = TimeSpan.FromMinutes(_settings.AwayIdleMin);
        if (IdleFor() >= limit && DateTime.Now - _lastSpeech >= limit)
            GoAway($"{_settings.AwayIdleMin} мин без мыши, клавиатуры и голоса");
    }

    private void GoAway(string why)
    {
        if (_awayMuted || !_vm.IsConnected || PttActive) return;
        if (_vm.Get(S("Mute")) >= 0.5f) return; // already off: nothing to give back later
        _vm.Set(S("Mute"), 1);
        MuteT.IsChecked = true;
        UpdateTrayMute();
        _awayMuted = true;
        _awayWhy = why;
        _awaySince = DateTime.Now;
        Log.Info($"отошёл: микрофон выключен ({why})");
    }

    private void ComeBack()
    {
        if (!_awayMuted || !_vm.IsConnected) return;
        _awayMuted = false;
        if (_vm.Get(S("Mute")) < 0.5f) return; // already back on
        _vm.Set(S("Mute"), 0);
        MuteT.IsChecked = false;
        UpdateTrayMute();
        var mins = (int)Math.Round((DateTime.Now - _awaySince).TotalMinutes);
        var how = mins < 1 ? "МЕНЬШЕ МИНУТЫ" : $"{mins} МИН";
        ShowPresetBanner("С ВОЗВРАЩЕНИЕМ", $"МИКРОФОН БЫЛ ВЫКЛЮЧЕН {how}");
        StatusText.Text = $"МИКРОФОН СНОВА ВКЛЮЧЁН — БЫЛ ВЫКЛЮЧЕН {how}, ПОКА ТЕБЯ НЕ БЫЛО ({_awayWhy.ToUpperInvariant()})";
        Log.Info($"вернулся через {how.ToLowerInvariant()}: микрофон включён");
    }

    private void StopAway()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        // don't leave the mic off behind us if we were the ones who switched it off
        if (_awayMuted && _vm.IsConnected) _vm.Set(S("Mute"), 0);
        _awayMuted = false;
    }
}
