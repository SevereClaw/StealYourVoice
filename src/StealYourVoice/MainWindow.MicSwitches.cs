using System;

namespace StealYourVoice;

/// <summary>
/// Шумодав (gate) и тембр выключаются кликом по подписи, как ИИ-шумодав: в Voicemeeter уходит 0 (ровно),
/// а ползунок помнит силу и возвращает её при включении. То же можно сделать из меню MidnightClips (Alt+Z).
/// </summary>
public partial class MainWindow
{
    private void InitMicSwitches()
    {
        GateS.IsOn = !_settings.GateOff;
        ToneS.IsOn = !_settings.ToneOff;
        if (_settings.GateOff) GateS.Value = _settings.GateKeep;
        if (_settings.ToneOff) ToneS.Value = _settings.ToneKeep * 10.0;
        GateS.Switched += on => SetGate(on);
        ToneS.Switched += on => SetTone(on);
    }

    /// <summary>Шумодав вкл / выкл. false — Voicemeeter не запущен.</summary>
    private bool SetGate(bool on)
    {
        GateS.IsOn = !_settings.GateOff;
        if (!_vm.IsConnected) return false;
        bool working = !_settings.GateOff && _vm.Get(S("Gate")) > 0.01f;   // включён и не на нуле
        if (on == working && on != _settings.GateOff) return true;   // уже так
        if (on)
        {
            _settings.GateOff = false;
            float v = _settings.GateKeep > 0.01f ? _settings.GateKeep : 3f;
            GateS.Value = v;
            _vm.Set(S("Gate"), v);
            StatusText.Text = $"ШУМОДАВ ВКЛЮЧЁН ({v:0.#})";
        }
        else
        {
            float now = _vm.Get(S("Gate"));
            if (now > 0.01f) _settings.GateKeep = now;
            _settings.GateOff = true;
            _vm.Set(S("Gate"), 0f);
            StatusText.Text = "ШУМОДАВ ВЫКЛЮЧЕН: ФОН МЕЖДУ ФРАЗАМИ БУДЕТ СЛЫШЕН";
        }
        _settings.Save();
        GateS.IsOn = on;
        return true;
    }

    /// <summary>Тембр вкл / выкл (выкл — ровный, как с микрофона). false — Voicemeeter не запущен.</summary>
    private bool SetTone(bool on)
    {
        ToneS.IsOn = !_settings.ToneOff;
        if (!_vm.IsConnected) return false;
        if (on != _settings.ToneOff) return true;
        if (on)
        {
            _settings.ToneOff = false;
            ToneS.Value = _settings.ToneKeep * 10.0;
            _vm.Set(S("Color_x"), _settings.ToneKeep);
            StatusText.Text = "ТЕМБР ВКЛЮЧЁН";
        }
        else
        {
            _settings.ToneKeep = _vm.Get(S("Color_x"));
            _settings.ToneOff = true;
            _vm.Set(S("Color_x"), 0f);
            StatusText.Text = "ТЕМБР ВЫКЛЮЧЕН: ГОЛОС РОВНЫЙ, КАК С МИКРОФОНА";
        }
        _settings.Save();
        ToneS.IsOn = on;
        return true;
    }

    /// <summary>Двинули ползунок выключенного — значит, нужен: включаем.</summary>
    private void GateTouched()
    {
        if (!_settings.GateOff) return;
        _settings.GateOff = false;
        _settings.Save();
        GateS.IsOn = true;
    }

    private void ToneTouched()
    {
        if (!_settings.ToneOff) return;
        _settings.ToneOff = false;
        _settings.Save();
        ToneS.IsOn = true;
    }

    /// <summary>Из Voicemeeter: если шумодав включили там (или пресетом), переключатель тоже включается.
    /// Пока выключен, ползунок показывает запомненную силу, а не 0.</summary>
    private void RefreshGate()
    {
        float v = _vm.Get(S("Gate"));
        if (_settings.GateOff && v > 0.01f) { _settings.GateOff = false; _settings.Save(); }
        GateS.IsOn = !_settings.GateOff;
        if (!_settings.GateOff) SetSlider(GateS, v);
    }

    private void RefreshTone()
    {
        float v = _vm.Get(S("Color_x"));
        if (_settings.ToneOff && Math.Abs(v) > 0.001f) { _settings.ToneOff = false; _settings.Save(); }
        ToneS.IsOn = !_settings.ToneOff;
        if (!_settings.ToneOff) SetSlider(ToneS, v * 10.0);
    }
}
