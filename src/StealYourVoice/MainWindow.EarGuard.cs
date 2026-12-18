using System;

namespace StealYourVoice;

/// <summary>
/// «Защита ушей»: Voicemeeter's own limiter on the Discord input (AUX). A friend screaming into the mic
/// or blasting a soundboard reaches your headphones no louder than the chosen ceiling; normal talk is untouched.
/// The limiter lives in Voicemeeter, so it works even when this program is closed; switching it off
/// puts back whatever was set there before.
/// </summary>
public partial class MainWindow
{
    private static readonly int[] EarGuardChoices = { 0, -4, -8, -12 }; // 0 = off
    private const float LimitOff = 12f;                                 // Voicemeeter: +12 dB = no limiting

    private bool EarGuardPossible => _vm.IsConnected && _vm.Type != Voicemeeter.VmType.Standard;

    private void InitEarGuard()
    {
        EarGuardBtn.Click += _ =>
        {
            if (!EarGuardPossible)
            {
                StatusText.Text = _vm.IsConnected
                    ? "ЗАЩИТА УШЕЙ: В VOICEMEETER STANDARD НЕТ ВХОДА AUX ДЛЯ DISCORD — НУЖЕН BANANA ИЛИ POTATO"
                    : "НЕТ СВЯЗИ С VOICEMEETER";
                return;
            }
            int i = Array.IndexOf(EarGuardChoices, _settings.EarGuardDb);
            _settings.EarGuardDb = EarGuardChoices[(i + 1) % EarGuardChoices.Length];
            _settings.Save();
            ApplyEarGuard(announce: true);
        };
        UpdateEarGuardBtn();
    }

    private void UpdateEarGuardBtn()
    {
        EarGuardBtn.Text = _settings.EarGuardDb switch
        {
            0 => "ЗАЩИТА УШЕЙ: ВЫКЛ",
            -4 => "ЗАЩИТА УШЕЙ: МЯГКО (−4 dB)",
            -8 => "ЗАЩИТА УШЕЙ: СРЕДНЕ (−8 dB)",
            _ => $"ЗАЩИТА УШЕЙ: СИЛЬНО ({_settings.EarGuardDb} dB)".Replace("-", "−")
        };
        EarGuardBtn.IsChecked = _settings.EarGuardDb != 0;
    }

    /// <summary>Put the chosen ceiling on the AUX strip (on connect, and when the button is pressed).</summary>
    private void ApplyEarGuard(bool announce = false)
    {
        UpdateEarGuardBtn();
        if (!EarGuardPossible) return;
        var param = $"Strip[{AuxStrip}].Limit";

        if (_settings.EarGuardDb == 0)
        {
            if (_settings.EarGuardPrev is { } prev)
            {
                _vm.Set(param, prev);
                _settings.EarGuardPrev = null;
                _settings.Save();
            }
            if (announce)
            {
                StatusText.Text = "ЗАЩИТА УШЕЙ ВЫКЛЮЧЕНА — DISCORD БЕЗ ОГРАНИЧЕНИЯ ГРОМКОСТИ";
                Log.Info("защита ушей выключена");
            }
            return;
        }

        if (_settings.EarGuardPrev == null)
        {
            // remember what Voicemeeter had, so switching off gives it back
            _settings.EarGuardPrev = _vm.Get(param, LimitOff);
            _settings.Save();
        }
        _vm.Set(param, _settings.EarGuardDb);
        if (announce)
        {
            StatusText.Text = $"ЗАЩИТА УШЕЙ: DISCORD НЕ ГРОМЧЕ {_settings.EarGuardDb} dB — КРИК И ГРОМКИЕ ЗВУКИ ПРИЖМЁТ, ОБЫЧНУЮ РЕЧЬ НЕТ".Replace("-", "−");
            Log.Info($"защита ушей: потолок {_settings.EarGuardDb} dB");
        }
    }
}
