using System;
using StealYourVoice.Audio;

namespace StealYourVoice;

/// <summary>
/// AI noise removal on the mic (RNNoise), inserted through the same Voicemeeter callback as the voice effects,
/// before them. Unlike the gate (which only closes in silence) it also cleans the noise under the voice.
/// Its control is one slider: the label tag switches it on / off, the bar sets the strength.
/// </summary>
public partial class MainWindow
{
    private void InitDenoise()
    {
        DenoiseS.Value = Math.Round(_settings.DenoiseMix * 100);
        DenoiseS.Format = (v, _) => $"{v:0}%";
        if (!Denoiser.Available)
        {
            DenoiseS.IsOn = false;
            DenoiseS.IsEnabled = false;
            DenoiseS.Opacity = 0.45;
            DenoiseS.Hint = "ИИ-шумодав не запустился: не загрузился rnnoise.dll (подробности в журнале). Переустанови программу из Releases";
            DenoiseS.ToolTip = DenoiseS.Hint;
            System.Windows.Controls.ToolTipService.SetShowOnDisabled(DenoiseS, true);
            return;
        }

        DenoiseS.IsOn = _settings.Denoise;
        DenoiseS.Switched += on => SetDenoise(on);
        DenoiseS.ValueChanged += v =>
        {
            _settings.DenoiseMix = (float)(v / 100);
            _fx.P.DenoiseMix = _settings.DenoiseMix;
            if (!_settings.Denoise) SetDenoise(true); // moved the strength — clearly wants it on
            else
            {
                _settings.Save();
                StatusText.Text = $"СИЛА ИИ-ШУМОДАВА: {v:0} %";
            }
        };
    }

    private void SetDenoise(bool on)
    {
        _settings.Denoise = on;
        _settings.Save();
        DenoiseS.IsOn = on;
        SyncFxEngine();
        PushFxParams();
        if (!on) { StatusText.Text = "ИИ-ШУМОДАВ ВЫКЛЮЧЕН"; return; }
        if (!_vm.IsConnected) { StatusText.Text = "ИИ-ШУМОДАВ ВКЛЮЧИТСЯ, КОГДА ЗАПУСТИТСЯ VOICEMEETER"; return; }
        if (!_fx.Registered) return; // Voicemeeter refused the insert: SyncFxEngine already said why
        StatusText.Text = !_fx.DenoiseRateOk
            ? DenoiseRateText()
            : $"ИИ-ШУМОДАВ ВКЛЮЧЁН ({Math.Round(_settings.DenoiseMix * 100)} %): КЛАВИАТУРА, ВЕНТИЛЯТОРЫ И ГУЛ НЕ ПОПАДУТ В МИКРОФОН";
    }

    /// <summary>Why the noise network does nothing although it's switched on; null = it works (or is off).</summary>
    private string? DenoiseProblem()
    {
        if (!_settings.Denoise || !Denoiser.Available || !_vm.IsConnected) return null;
        if (!_fx.Registered)
            return (_fx.LastError.Length > 0 ? _fx.LastError : "Voicemeeter не подключил обработку.") + " Пробую снова каждые несколько секунд.";
        if (_fx.Stalled)
            return "Voicemeeter не пропускает звук через обработку. Пробую запустить её снова. Проверь, что в Voicemeeter выбран выход A1.";
        if (!_fx.DenoiseRateOk)
            return $"Нужно 48000 Гц, а Voicemeeter работает на {_fx.SampleRate} Гц. " +
                   "Поставь 48000 в меню Voicemeeter (Preferred Main SampleRate) и в свойствах наушников A1 в Windows.";
        return null;
    }

    /// <summary>The slider must never look fine while the noise network is silently doing nothing.</summary>
    private void RefreshDenoiseState()
    {
        if (!Denoiser.Available) return; // has its own look, set once in InitDenoise
        var p = DenoiseProblem();
        DenoiseS.Problem = p == null ? null : "ИИ-шумодав включён, но не работает. " + p;
    }

    private string DenoiseRateText() =>
        $"ИИ-ШУМОДАВУ НУЖНО 48 кГц, А VOICEMEETER РАБОТАЕТ НА {_fx.SampleRate / 1000.0:0.#} кГц — ПОМЕНЯЙ В ДИАГНОСТИКЕ";

    /// <summary>From a preset: switch on / off and set the strength, without a status line of its own (the preset banner says it).</summary>
    private void ApplyDenoise(bool on, float? mix)
    {
        if (!Denoiser.Available) return;
        if (mix is float m)
        {
            _settings.DenoiseMix = Math.Clamp(m, 0f, 1f);
            DenoiseS.Value = Math.Round(_settings.DenoiseMix * 100);
        }
        _settings.Denoise = on;
        _settings.Save();
        DenoiseS.IsOn = on;
        SyncFxEngine();
        PushFxParams();
    }

    // ── words instead of bare 0–10 numbers on the mic sliders ──

    /// <summary>Voicemeeter's 0–10 knobs (gate, compressor) as words; the number shows while adjusting.</summary>
    private static string Amount(double v, bool detailed)
    {
        string word = v <= 0.01 ? "ВЫКЛ" : v <= 3 ? "МЯГКО" : v <= 6 ? "СРЕДНЕ" : "СИЛЬНО";
        return detailed && v > 0.01 ? $"{word} {v:0.#}" : word;
    }

    private void InitMicSliderText()
    {
        GateS.Format = Amount;
        CompS.Format = Amount;
        GainS.Format = (v, _) => Math.Abs(v) < 0.05 ? "0 dB" : $"{(v > 0 ? "+" : "−")}{Math.Abs(v):0.#} dB";
        ToneS.Format = (v, detailed) =>
            Math.Abs(v) < 0.05 ? "РОВНО"
            : (v < 0 ? "ТЕПЛЕЕ" : "ЯРЧЕ") + (detailed ? $" {Math.Abs(v):0.#}" : "");
    }
}
