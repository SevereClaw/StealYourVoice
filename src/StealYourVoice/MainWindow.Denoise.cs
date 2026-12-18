using System;
using StealYourVoice.Audio;

namespace StealYourVoice;

/// <summary>
/// AI noise removal on the mic (RNNoise), inserted through the same Voicemeeter callback as the voice effects,
/// before them. Unlike the gate (which only closes in silence) it also cleans the noise under the voice.
/// </summary>
public partial class MainWindow
{
    private void InitDenoise()
    {
        DenoiseS.Value = Math.Round(_settings.DenoiseMix * 100);
        if (!Denoiser.Available)
        {
            _settings.Denoise = false;
            DenoiseT.IsChecked = false;
            DenoiseT.IsEnabled = false;
            DenoiseT.Hint = "ИИ-шумодав не запустился: не загрузился rnnoise.dll (подробности в журнале). Переустанови программу из Releases";
            DenoiseT.ToolTip = DenoiseT.Hint;
            System.Windows.Controls.ToolTipService.SetShowOnDisabled(DenoiseT, true);
            DenoiseS.Visibility = System.Windows.Visibility.Collapsed;
            return;
        }

        DenoiseT.IsChecked = _settings.Denoise;
        DimDenoiseSlider();
        DenoiseT.Click += t => SetDenoise(t.IsChecked);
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
        DenoiseT.IsChecked = on;
        SyncFxEngine();
        PushFxParams();
        DimDenoiseSlider();
        if (!on) { StatusText.Text = "ИИ-ШУМОДАВ ВЫКЛЮЧЕН"; return; }
        if (!_settings.Denoise) return; // Voicemeeter refused the insert: SyncFxEngine already said why
        StatusText.Text = _fx.Registered && !_fx.DenoiseRateOk
            ? $"ИИ-ШУМОДАВУ НУЖНО 48 кГц, А VOICEMEETER РАБОТАЕТ НА {_fx.SampleRate / 1000.0:0.#} кГц — ПОМЕНЯЙ В ДИАГНОСТИКЕ"
            : $"ИИ-ШУМОДАВ ВКЛЮЧЁН ({Math.Round(_settings.DenoiseMix * 100)} %): КЛАВИАТУРА, ВЕНТИЛЯТОРЫ И ГУЛ НЕ ПОПАДУТ В МИКРОФОН";
    }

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
        DenoiseT.IsChecked = on;
        SyncFxEngine();
        PushFxParams();
        DimDenoiseSlider();
    }

    /// <summary>Off = the slider is see-through (still works: moving it switches the network on).</summary>
    private void DimDenoiseSlider() => DenoiseS.Opacity = _settings.Denoise ? 1 : 0.45;
}
