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
        if (!Denoiser.Available)
        {
            _settings.Denoise = false;
            DenoiseT.IsChecked = false;
            DenoiseT.IsEnabled = false;
            DenoiseT.Hint = "ИИ-шумодав не запустился: не загрузился rnnoise.dll (подробности в журнале). Переустанови программу из Releases";
            DenoiseT.ToolTip = DenoiseT.Hint;
            System.Windows.Controls.ToolTipService.SetShowOnDisabled(DenoiseT, true);
            return;
        }

        DenoiseT.IsChecked = _settings.Denoise;
        DenoiseT.Click += t => SetDenoise(t.IsChecked);
    }

    private void SetDenoise(bool on)
    {
        _settings.Denoise = on;
        _settings.Save();
        DenoiseT.IsChecked = on;
        SyncFxEngine();
        PushFxParams();
        if (!on) { StatusText.Text = "ИИ-ШУМОДАВ ВЫКЛЮЧЕН"; return; }
        if (!_settings.Denoise) return; // Voicemeeter refused the insert: SyncFxEngine already said why
        StatusText.Text = _fx.Registered && !_fx.DenoiseRateOk
            ? $"ИИ-ШУМОДАВУ НУЖНО 48 кГц, А VOICEMEETER РАБОТАЕТ НА {_fx.SampleRate / 1000.0:0.#} кГц — ПОМЕНЯЙ В ДИАГНОСТИКЕ"
            : "ИИ-ШУМОДАВ ВКЛЮЧЁН: КЛАВИАТУРА, ВЕНТИЛЯТОРЫ И ГУЛ НЕ ПОПАДУТ В МИКРОФОН";
    }
}
