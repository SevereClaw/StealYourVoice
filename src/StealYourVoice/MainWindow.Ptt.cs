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

    private const int PttTailMs = 250;          // keep the mic open a moment after release: the last syllable isn't cut
    private DispatcherTimer? _pttTimer;
    private bool _pttOpen;
    private DateTime _pttReleasedAt = DateTime.MinValue;
    private bool _capturePtt;

    private void InitPtt()
    {
        PttBtn.Click += _ => StartPttCapture();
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

    private static string PttKeyName(int vk) => vk switch
    {
        0x04 => "КОЛЁСИКО МЫШИ",
        0x05 => "МЫШЬ 4",
        0x06 => "МЫШЬ 5",
        _ => KeyInterop.KeyFromVirtualKey(vk).ToString().ToUpperInvariant()
    };

    private void UpdatePttBtn()
    {
        PttBtn.Text = _settings.PttVk == 0 ? "НАЖМИ И ГОВОРИ: ВЫКЛ" : $"НАЖМИ И ГОВОРИ: {PttKeyName(_settings.PttVk)}";
    }

    private void StartPttCapture()
    {
        _capturingHotkey = true; // reuse the window's key capture
        _capturePtt = true;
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
        if (_settings.PttVk == 0)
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
        _pttOpen = true; // force the first tick to apply the closed state
        PttTick();
    }

    private void PttTick()
    {
        if (!_vm.IsConnected || _capturePtt) return;
        bool held = (GetAsyncKeyState(_settings.PttVk) & 0x8000) != 0;
        var now = DateTime.Now;
        if (held)
        {
            _pttReleasedAt = DateTime.MinValue;
            if (!_pttOpen) { _pttOpen = true; SetPttMute(false); }
        }
        else if (_pttOpen)
        {
            if (_pttReleasedAt == DateTime.MinValue) _pttReleasedAt = now;
            if ((now - _pttReleasedAt).TotalMilliseconds >= PttTailMs)
            {
                _pttOpen = false;
                SetPttMute(true);
            }
        }
    }

    /// <summary>After Voicemeeter (re)connects: the mic must be closed again if the key isn't held.</summary>
    private void ReapplyPtt()
    {
        if (_settings.PttVk == 0) return;
        _pttOpen = true;
        PttTick();
    }

    private void SetPttMute(bool mute)
    {
        if (!_vm.IsConnected) return;
        _vm.Set(S("Mute"), mute ? 1 : 0);
        MuteT.IsChecked = mute;
        UpdateTrayMute();
    }
}
