using System;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace StealYourVoice;

/// <summary>
/// Push-to-talk: the mic is muted in Voicemeeter and opens only while the chosen key (or mouse button) is held.
/// Works for Discord, games and recording at once. The key is polled, not registered as a hotkey,
/// so it keeps working in the game: the game still gets the key press.
/// </summary>
public partial class MainWindow
{
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    private DispatcherTimer? _pttTimer;
    private bool _pttOpen;
    private DateTime _pttReleasedAt = DateTime.MinValue;
    private DateTime _pttPressedAt = DateTime.MinValue;
    private bool _capturePtt;
    private bool _capturePttToggle;
    private const int PttToggleHotkeyId = 0x5355;

    private bool PttActive => _settings.PttVk != 0 && _settings.PttOn;

    private void InitPtt()
    {
        PttBtn.Click += _ => StartPttCapture();
        PttToggleBtn.Click += _ => StartPttToggleCapture();
        PttOnDelayS.Value = _settings.PttOnDelayMs;
        PttOffDelayS.Value = _settings.PttOffDelayMs;
        PttOnDelayS.ValueChanged += v => { _settings.PttOnDelayMs = (int)Math.Round(v); _settings.Save(); };
        PttOffDelayS.ValueChanged += v => { _settings.PttOffDelayMs = (int)Math.Round(v); _settings.Save(); };
        PttClickT.IsChecked = _settings.PttClick;
        PttClickT.Click += t =>
        {
            _settings.PttClick = t.IsChecked;
            _settings.Save();
            if (t.IsChecked) Audio.Sfx.PlayAlways("ptt-on"); // let them hear what it is
        };
        PreviewMouseDown += (_, e) =>
        {
            if (!_capturePtt) return;
            int vk = e.ChangedButton switch
            {
                MouseButton.Middle => 0x04,
                MouseButton.XButton1 => 0x05,
                MouseButton.XButton2 => 0x06,
                _ => 0
            };
            if (vk == 0) return; // left / right click: ignore, they are for the interface
            e.Handled = true;
            FinishPttCapture(vk);
        };
        UpdatePttBtn();
        SyncPtt();
    }

    // ── switching modes on a key: push-to-talk ⇄ mic always on ──

    private void RegisterPttToggleHotkey()
    {
        if (_hwnd == IntPtr.Zero) return;
        UnregisterHotKey(_hwnd, PttToggleHotkeyId);
        if (_settings.PttToggleVk == 0) { PttToggleBtn.Text = "СМЕНА РЕЖИМА НА КЛАВИШЕ: НЕТ"; return; }
        var name = KeyName(_settings.PttToggleVk, _settings.PttToggleMods);
        bool ok = RegisterHotKey(_hwnd, PttToggleHotkeyId, (uint)_settings.PttToggleMods | 0x4000, (uint)_settings.PttToggleVk);
        PttToggleBtn.Text = ok ? $"СМЕНА РЕЖИМА НА КЛАВИШЕ: {name}" : $"{name} ЗАНЯТА — ВЫБЕРИ ДРУГУЮ";
    }

    private void StartPttToggleCapture()
    {
        _capturingHotkey = true;
        _capturePttToggle = true;
        if (_capturePtt) { _capturePtt = false; UpdatePttBtn(); }
        _captureSlot = -1;
        _captureVoice = null;
        if (_hwnd != IntPtr.Zero) UnregisterHotKey(_hwnd, PttToggleHotkeyId);
        PttToggleBtn.Text = "НАЖМИ КЛАВИШУ...  (ESC — ОТМЕНА, BACKSPACE — УБРАТЬ)";
        Activate();
        Keyboard.Focus(this);
    }

    /// <summary>Part of the window's hotkey capture: store the mode-switch key. False if this capture isn't for it.</summary>
    private bool FinishPttToggleCapture(int vk, int mods)
    {
        if (!_capturePttToggle) return false;
        _capturePttToggle = false;
        _settings.PttToggleVk = vk;
        _settings.PttToggleMods = mods;
        _settings.Save();
        RegisterPttToggleHotkey();
        StatusText.Text = vk == 0 ? "КЛАВИША СМЕНЫ РЕЖИМА УБРАНА" : $"{KeyName(vk, mods)} ПЕРЕКЛЮЧАЕТ «НАЖМИ И ГОВОРИ» ⇄ «МИКРОФОН ВСЕГДА»";
        return true;
    }

    private void CancelPttToggleCapture()
    {
        if (!_capturePttToggle) return;
        _capturePttToggle = false;
        RegisterPttToggleHotkey();
    }

    private string? CurrentMicMode() => _settings.PttVk == 0 ? null : _settings.PttOn ? "ptt" : "open";

    /// <summary>A preset (or the snapshot taken before a game) asks for a mic mode. null = leave it.</summary>
    private void ApplyMicMode(string? mode)
    {
        if (mode == null || _settings.PttVk == 0) return; // no push-to-talk key: «always on» is already the case
        bool on = mode == "ptt";
        if (_settings.PttOn == on) return;
        _settings.PttOn = on;
        _settings.Save();
        SyncPtt();
        UpdatePttBtn();
        Log.Info("пресет переключил режим: " + (on ? "нажми и говори" : "микрофон всегда включён"));
    }

    /// <summary>The mode-switch hotkey (or the tray menu): push-to-talk ⇄ mic always on.</summary>
    private void TogglePttMode()
    {
        if (_settings.PttVk == 0)
        {
            ShowPresetBanner("НАЖМИ И ГОВОРИ", "НЕ ВЫБРАНА КЛАВИША", true);
            StatusText.Text = "СНАЧАЛА ВЫБЕРИ КЛАВИШУ В НАСТРОЙКАХ → «НАЖМИ И ГОВОРИ»";
            return;
        }
        _settings.PttOn = !_settings.PttOn;
        _settings.Save();
        SyncPtt();
        UpdatePttBtn();
        if (_settings.PttOn)
        {
            ShowPresetBanner("НАЖМИ И ГОВОРИ", "ДЕРЖИ " + PttKeyName(_settings.PttVk));
            StatusText.Text = $"НАЖМИ И ГОВОРИ: МИКРОФОН ВКЛЮЧЁН, ПОКА ДЕРЖИШЬ {PttKeyName(_settings.PttVk)}";
        }
        else
        {
            ShowPresetBanner("МИКРОФОН ВСЕГДА ВКЛЮЧЁН", "БЕЗ КЛАВИШИ");
            StatusText.Text = "МИКРОФОН ВСЕГДА ВКЛЮЧЁН — «НАЖМИ И ГОВОРИ» НА ПАУЗЕ";
        }
        Log.Info(_settings.PttOn ? "режим: нажми и говори" : "режим: микрофон всегда включён");
    }

    private static string PttKeyName(int vk) => vk switch
    {
        0x04 => "КОЛЁСИКО МЫШИ",
        0x05 => "МЫШЬ 4",
        0x06 => "МЫШЬ 5",
        _ => KeyInterop.KeyFromVirtualKey(vk).ToString().ToUpperInvariant()
    };

    private void UpdatePttBtn()
    {
        PttBtn.Text = _settings.PttVk == 0 ? "НАЖМИ И ГОВОРИ: ВЫКЛ"
            : _settings.PttOn ? $"НАЖМИ И ГОВОРИ: {PttKeyName(_settings.PttVk)}"
            : $"НАЖМИ И ГОВОРИ: {PttKeyName(_settings.PttVk)} (ПАУЗА)";
        if (_trayPtt != null)
        {
            _trayPtt.Enabled = _settings.PttVk != 0;
            _trayPtt.Checked = PttActive;
        }
    }

    private void StartPttCapture()
    {
        _capturingHotkey = true; // reuse the window's key capture
        _capturePtt = true;
        CancelPttToggleCapture();
        _captureSlot = -1;
        _captureVoice = null;
        PttBtn.Text = "НАЖМИ КЛАВИШУ ИЛИ КНОПКУ МЫШИ 4/5  (ESC — ОТМЕНА, BACKSPACE — ВЫКЛЮЧИТЬ)";
        Activate();
        Keyboard.Focus(this);
    }

    /// <summary>Called from OnPreviewKeyDown while capturing the push-to-talk key. Returns true if it handled the key.</summary>
    private bool HandlePttCaptureKey(Key key)
    {
        if (!_capturePtt) return false;
        switch (key)
        {
            case Key.Escape:
                _capturePtt = false;
                _capturingHotkey = false;
                UpdatePttBtn();
                return true;
            case Key.Back:
                FinishPttCapture(0);
                return true;
        }
        // any key will do: it isn't grabbed from other programs, only watched
        FinishPttCapture(KeyInterop.VirtualKeyFromKey(key));
        return true;
    }

    private void FinishPttCapture(int vk)
    {
        _capturePtt = false;
        _capturingHotkey = false;
        if (vk != 0 && vk == _settings.HotkeyVk && _settings.HotkeyMods == 0)
        {
            // the same key both toggling and holding the mic would fight
            _settings.HotkeyVk = 0;
            RegisterMuteHotkey();
        }
        _settings.PttVk = vk;
        if (vk != 0) _settings.PttOn = true; // picking a key means you want it now
        _settings.Save();
        UpdatePttBtn();
        SyncPtt();
        Audio.Sfx.Play(vk == 0 ? "cancel" : "confirm");
        StatusText.Text = vk == 0
            ? "НАЖМИ И ГОВОРИ ВЫКЛЮЧЕНО — МИКРОФОН ВКЛЮЧЁН"
            : $"МИКРОФОН ВКЛЮЧАЕТСЯ, ПОКА ДЕРЖИШЬ {PttKeyName(vk)}";
        Log.Info(vk == 0 ? "push-to-talk выключен" : $"push-to-talk на {PttKeyName(vk)}");
    }

    /// <summary>Start or stop watching the key; on stop the mic is left switched on.</summary>
    private void SyncPtt()
    {
        if (!PttActive)
        {
            if (_pttTimer != null)
            {
                _pttTimer.Stop();
                _pttTimer = null;
                SetPttMute(false);
            }
            return;
        }
        if (_pttTimer == null)
        {
            _pttTimer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(15) };
            _pttTimer.Tick += (_, _) => PttTick();
            _pttTimer.Start();
        }
        ForcePttState();
    }

    /// <summary>Put the mic straight into the state the key says (mode switched on, Voicemeeter reconnected): no click, no tail.</summary>
    private void ForcePttState()
    {
        if (!_vm.IsConnected) return;
        bool held = (GetAsyncKeyState(_settings.PttVk) & 0x8000) != 0;
        _pttOpen = held;
        _pttReleasedAt = DateTime.MinValue;
        SetPttMute(!held);
    }

    private void PttTick()
    {
        if (!_vm.IsConnected || _capturePtt) return;
        bool held = (GetAsyncKeyState(_settings.PttVk) & 0x8000) != 0;
        var now = DateTime.Now;
        if (held)
        {
            _pttReleasedAt = DateTime.MinValue;
            if (_pttPressedAt == DateTime.MinValue) _pttPressedAt = now;
            // on-delay: the key has to stay down this long before the mic opens
            if (!_pttOpen && (now - _pttPressedAt).TotalMilliseconds >= _settings.PttOnDelayMs)
            {
                _pttOpen = true;
                SetPttMute(false);
                if (_settings.PttClick) Audio.Sfx.PlayAlways("ptt-on");
            }
        }
        else
        {
            _pttPressedAt = DateTime.MinValue; // a tap shorter than the on-delay is forgotten
            if (!_pttOpen) return;
            if (_pttReleasedAt == DateTime.MinValue) _pttReleasedAt = now;
            // off-delay: the mic stays open this long after release, so the last word isn't cut
            if ((now - _pttReleasedAt).TotalMilliseconds >= _settings.PttOffDelayMs)
            {
                _pttOpen = false;
                SetPttMute(true);
                if (_settings.PttClick) Audio.Sfx.PlayAlways("ptt-off");
            }
        }
    }

    /// <summary>After Voicemeeter (re)connects: the mic must be closed again if the key isn't held.</summary>
    private void ReapplyPtt()
    {
        if (!PttActive) return;
        ForcePttState();
    }

    private void SetPttMute(bool mute)
    {
        if (!_vm.IsConnected) return;
        _vm.Set(S("Mute"), mute ? 1 : 0);
        MuteT.IsChecked = mute;
        UpdateTrayMute();
    }
}
