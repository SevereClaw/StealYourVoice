using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StealYourVoice.Audio;
using StealYourVoice.Controls;
using StealYourVoice.Voicemeeter;

namespace StealYourVoice;

/// <summary>Auto-calibration and diagnostics.</summary>
public partial class MainWindow
{
    private enum ToolMode { None, Calib, Diag, Info, Listen }
    private enum Phase { Idle, Silence, Speech }

    private const double SilenceSeconds = 3;
    private const double SpeechSeconds = 5;
    private const double DiagSeconds = 3;

    private ToolMode _toolMode = ToolMode.None;
    private Phase _phase = Phase.Idle;
    private DateTime _phaseStart;
    private readonly MicAnalyzer _analyzer = new();

    private void InitTools()
    {
        CalibBtn.Click += _ => StartCalibration();
        DiagBtn.Click += _ => StartDiagnostics();
    }

    /// <summary>Called from the main 30 fps timer.</summary>
    private void ToolTick()
    {
        if (_toolMode == ToolMode.None || _phase == Phase.Idle) return;

        var (l, r) = _vm.StripChannels(_strip, 0); // pre-fader = raw input from the interface
        ToolMeter.Push(Math.Max(l, r));
        var elapsed = (DateTime.Now - _phaseStart).TotalSeconds;

        if (_phase == Phase.Silence)
        {
            _analyzer.AddSilence(l, r);
            ToolStep.Text = $"МОЛЧИ... {Math.Ceiling(SilenceSeconds - elapsed):0}";
            if (elapsed >= SilenceSeconds)
            {
                _phase = Phase.Speech;
                _phaseStart = DateTime.Now;
                ToolSub.Text = "Говори как обычно в игре, с нормальной громкостью. Например, прочитай вслух: " +
                               "«Я пришёл забрать твой голос. Сегодня ночью он станет моим».";
            }
            return;
        }

        var total = _toolMode == ToolMode.Calib ? SpeechSeconds : DiagSeconds;
        _analyzer.AddSpeech(l, r);
        ToolStep.Text = _toolMode == ToolMode.Calib
            ? $"ГОВОРИ! {Math.Ceiling(total - elapsed):0}"
            : $"СКАЖИ ЧТО-НИБУДЬ... {Math.Ceiling(total - elapsed):0}";

        if (elapsed >= total)
        {
            _phase = Phase.Idle;
            if (_toolMode == ToolMode.Calib) ShowCalibResult();
            else ShowDiagResult();
        }
    }

    private void OpenTool(ToolMode mode, string title)
    {
        _toolMode = mode;
        _analyzer.Reset();
        ToolTitle.Text = title;
        ToolBody.Children.Clear();
        ToolButtons.Children.Clear();
        ToolMeter.Visibility = Visibility.Visible;
        AddToolButton("ОТМЕНА", CloseTool);
        if (ToolOverlay.Visibility != Visibility.Visible) ShowOverlay(ToolOverlay);
    }

    private void CloseTool()
    {
        _toolMode = ToolMode.None;
        _phase = Phase.Idle;
        ToolOverlay.Visibility = Visibility.Collapsed;
    }

    // ───────────────────────── calibration ─────────────────────────

    private void StartCalibration()
    {
        if (!_vm.IsConnected) return;
        OpenTool(ToolMode.Calib, "АВТОНАСТРОЙКА");
        ToolSub.Text = "Сядь как обычно, микрофон на своём месте. Сейчас замеряю шум комнаты: кулеры, улицу, гул.";
        _phase = Phase.Silence;
        _phaseStart = DateTime.Now;
    }

    private void ShowCalibResult()
    {
        var rep = _analyzer.Analyze();
        ToolBody.Children.Clear();
        ToolButtons.Children.Clear();
        ToolMeter.Visibility = Visibility.Collapsed;

        if (!rep.HeardVoice)
        {
            ToolStep.Text = "НЕ УСЛЫШАЛ ГОЛОС";
            ToolSub.Text = "С интерфейса почти не идёт сигнал, поэтому настраивать нечего.";
            AddRow(Sev.Fail, "Проверь: кнопка 48V на UMC22 включена, ручка GAIN не на нуле, кабель XLR вставлен до щелчка, " +
                             "в «Устройство» выбран твой Behringer, а говоришь ты в бок B-1 (сторона с логотипом).");
            AddToolButton("ЕЩЁ РАЗ", StartCalibration);
            AddToolButton("ДИАГНОСТИКА", StartDiagnostics);
            AddToolButton("ЗАКРЫТЬ", CloseTool);
            return;
        }

        bool currentMono = _vm.Get(S("Mono")) >= 0.5f;
        var gate = rep.SuggestGate();
        var comp = rep.SuggestComp();
        var gain = rep.SuggestGain(comp);
        bool mono = currentMono || rep.OneSided != null;

        ToolStep.Text = rep.Clipping ? "ЕСТЬ ПЕРЕГРУЗ" : rep.TooQuiet ? "ТИХОВАТО" : "ГОТОВО";
        ToolSub.Text = "Вот что я услышал и что предлагаю выставить:";

        // input level (hardware gain)
        if (rep.Clipping)
            AddRow(Sev.Fail, $"Перегруз на входе (пик {rep.MaxPeak:0.0} dB): звук хрипит, и программно это не починить. " +
                             "Убавь GAIN на UMC22 примерно на 1/8 оборота и запусти автонастройку ещё раз.");
        else if (rep.TooQuiet)
            AddRow(Sev.Warn, $"Тихо на входе (пики {rep.VoicePeak:0} dB). Прибавь GAIN на UMC22: лучше всего, " +
                             "когда пики около −12…−6 dB. Тогда шума будет меньше, чем при усилении в программе.");
        else
            AddRow(Sev.Ok, $"Уровень с UMC22 в норме: пики {rep.VoicePeak:0} dB, запас до перегруза есть.");

        // noise
        var snrText = $"Шум комнаты {rep.Noise:0} dB, голос громче шума на {rep.Snr:0} dB.";
        if (rep.Snr >= 25) AddRow(Sev.Ok, snrText + " Отлично.");
        else if (rep.Snr >= 15) AddRow(Sev.Warn, snrText + " Шумновато: шумодав поможет, но лучше говорить ближе к микрофону (10–15 см).");
        else AddRow(Sev.Fail, snrText + " Очень шумно: говори ближе к микрофону, прибавь GAIN и убери источник шума.");

        if (rep.OneSided != null)
            AddRow(Sev.Warn, $"Голос идёт только в {(rep.OneSided == "L" ? "левый" : "правый")} канал. Включу MONO.");

        AddRow(Sev.Info,
            $"Будет выставлено:  громкость {gain:+0.0;-0.0;0} dB  •  шумодав {gate:0.#}  •  компрессор {comp:0.#}" +
            (mono ? "  •  MONO" : ""));

        AddToolButton("ПРИМЕНИТЬ", () =>
        {
            _vm.Script($"{S("Gain")}={VmClient.F(gain)};{S("Gate")}={VmClient.F(gate)};" +
                       $"{S("Comp")}={VmClient.F(comp)};{S("Mono")}={(mono ? 1 : 0)};");
            CloseTool();
            StatusText.Text = "АВТОНАСТРОЙКА ПРИМЕНЕНА";
        });
        AddToolButton("ЕЩЁ РАЗ", StartCalibration);
        AddToolButton("ОТМЕНА", CloseTool);
    }

    // ───────────────────────── diagnostics ─────────────────────────

    private void StartDiagnostics()
    {
        if (!_vm.IsConnected) return;
        _ducker?.Restore(); // measure the real levels, not a momentary duck
        OpenTool(ToolMode.Diag, "ДИАГНОСТИКА");
        ToolSub.Text = "Скажи пару слов обычным голосом: проверю сигнал. Заодно проверю настройки Voicemeeter и Windows.";
        _phase = Phase.Speech;
        _phaseStart = DateTime.Now;
    }

    private void ShowDiagResult()
    {
        var rep = _analyzer.Analyze();
        ToolBody.Children.Clear();
        ToolButtons.Children.Clear();
        ToolMeter.Visibility = Visibility.Collapsed;
        int fails = 0, warns = 0;
        void Count(Sev s) { if (s == Sev.Fail) fails++; else if (s == Sev.Warn) warns++; }

        // ── Voicemeeter routing ──
        var dev = _vm.GetString(S("device.name"));
        if (string.IsNullOrWhiteSpace(dev))
        {
            Count(Sev.Fail);
            AddRow(Sev.Fail, $"На входе {_strip + 1} не выбрано устройство — Voicemeeter ничего не слышит.",
                "ВЫБРАТЬ", () => { CloseTool(); ShowDeviceMenu(); });
        }
        else AddRow(Sev.Ok, $"Микрофон: {dev}");

        if (_vm.Get(S("Mute")) >= 0.5f)
        {
            Count(Sev.Fail);
            AddRow(Sev.Fail, "Микрофон в MUTE.", "ВКЛЮЧИТЬ", () => _vm.Set(S("Mute"), 0));
        }

        if (_vm.Get(S("B1")) < 0.5f)
        {
            Count(Sev.Fail);
            AddRow(Sev.Fail, "Голос не отправляется в запись: кнопка B1 на входе выключена, ShadowPlay и Discord его не услышат.",
                "ВКЛЮЧИТЬ", () => _vm.Set(S("B1"), 1));
        }

        if (_vm.Get(B1("Mute")) >= 0.5f)
        {
            Count(Sev.Fail);
            AddRow(Sev.Fail, "Выход B1 заглушён: в записи будет тишина.", "СНЯТЬ MUTE", () => _vm.Set(B1("Mute"), 0));
        }

        if (_vm.Get(S("A1")) >= 0.5f && string.IsNullOrWhiteSpace(_vm.GetString("Bus[0].device.name")))
        {
            Count(Sev.Warn);
            AddRow(Sev.Warn, "«Слышать себя» включено, но наушники (A1) не выбраны, поэтому себя не слышно.",
                "ВЫБРАТЬ", () => { CloseTool(); ShowHeadphonesMenu("Выбери наушники"); });
        }

        // where Windows plays our own sounds (interface, radio click): which Voicemeeter input that is, if any
        string? ownOut = DefaultOutputName();
        if (ownOut.Length == 0) ownOut = null;
        int defStrip = VirtualStripOf(ownOut);

        // computer sound leaking into B1 = Discord hears your PC (and friends hear themselves)
        int virtualCount = _vm.Type switch { VmType.Standard => 1, VmType.Banana => 2, _ => 3 };
        for (int v = 0; v < virtualCount; v++)
        {
            int idx = _vm.HardwareStrips + v;
            if (_vm.Get($"Strip[{idx}].B1") < 0.5f) continue;
            var name = v == 0 ? "Voicemeeter Input" : v == 1 ? "Voicemeeter AUX" : "Voicemeeter VAIO3";
            Count(Sev.Fail);
            AddRow(Sev.Fail, $"Звук компьютера ({name}) уходит в B1 — в Discord слышат всё, что у тебя играет, " +
                             "а друзья слышат сами себя (из-за этого Discord режет твой голос)." +
                             (idx == defStrip ? " Это ещё и устройство Windows по умолчанию: щелчок рации и звуки программы друзья тоже слышат." : ""),
                "УБРАТЬ ИЗ B1", () => _vm.Set($"Strip[{idx}].B1", 0));
        }

        CheckOwnSounds(ownOut, defStrip, Count);

        if (_vm.Type != VmType.Standard &&
            _vm.Get($"Strip[{_vm.HardwareStrips}].B2") >= 0.5f && _vm.Get(S("B2")) < 0.5f)
        {
            Count(Sev.Warn);
            AddRow(Sev.Warn, "Игра идёт в B2 (клипы), а твой голос — нет: в клипах будет игра без голоса.",
                "ГОЛОС В B2", () => _vm.Set(S("B2"), 1));
        }

        // ── Discord routing: friends must be audible to you, but stay out of clips unless asked ──
        if (_vm.Type != VmType.Standard)
        {
            int aux = _vm.HardwareStrips + 1;
            if (_vm.Get($"Strip[{aux}].A1") < 0.5f)
            {
                Count(Sev.Warn);
                AddRow(Sev.Warn, "Вход AUX (туда должен играть Discord) не выведен в наушники: друзей не будет слышно.",
                    "ВКЛЮЧИТЬ A1", () => _vm.Set($"Strip[{aux}].A1", 1));
            }

            if (_settings.CaptionsBus)
            {
                var cb = CaptionsBusName;
                if (_vm.Get($"Strip[{aux}].{cb}") < 0.5f)
                {
                    Count(Sev.Warn);
                    AddRow(Sev.Warn, $"Субтитры CyberCall: Discord не идёт в {cb}, CyberCall не услышит друзей.",
                        "ИСПРАВИТЬ", () => ApplyCaptionsBus(false));
                }
                else if (_vm.Get(S(cb)) >= 0.5f || _vm.Get($"Strip[{_vm.HardwareStrips}].{cb}") >= 0.5f)
                {
                    Count(Sev.Warn);
                    AddRow(Sev.Warn, $"В шину субтитров {cb} попадает не только Discord (твой голос или звук игры).",
                        "ИСПРАВИТЬ", () => ApplyCaptionsBus(false));
                }
                else AddRow(Sev.Ok, cb == "B2"
                    ? "B2 отдана под субтитры CyberCall. В ShadowPlay и Discord микрофон должен быть Voicemeeter Out B1, не B2."
                    : "B3 отдана под субтитры CyberCall.");
            }
            if (_settings.StreamsNoVoices)
            {
                if (!_dcAuthed)
                {
                    Count(Sev.Warn);
                    AddRow(Sev.Warn, "«Демки в запись»: панель не подключена к Discord («ДРУЗЬЯ»), поэтому не видит, кто говорит, и звук Discord в запись не пускает.");
                }
                else AddRow(Sev.Ok, "«Демки в запись»: звук Discord идёт в B2 и вырезается, пока говорят друзья. В программе записи микрофон должен быть Voicemeeter Out B2.");
                if (_vm.Get(S("B2")) < 0.5f)
                {
                    Count(Sev.Warn);
                    AddRow(Sev.Warn, "«Демки в запись»: твой голос не идёт в B2 — в записи тебя не будет.", "ГОЛОС В B2", () => _vm.Set(S("B2"), 1));
                }
            }
            else if (!_settings.CaptionsBus && _vm.Get($"Strip[{aux}].B2") >= 0.5f)
                AddRow(Sev.Info, "Голоса друзей пишутся в клипы (вход AUX идёт в B2). Если это не нужно — убери.",
                    "НЕ ПИСАТЬ ДРУЗЕЙ", () => _vm.Set($"Strip[{aux}].B2", 0));

            if (_dcAuthed && _dcOutputName != null)
            {
                if (_dcOutputName.Contains("AUX", StringComparison.OrdinalIgnoreCase))
                    AddRow(Sev.Ok, "Discord играет в Voicemeeter AUX Input: друзья идут отдельно от игры.");
                else
                {
                    Count(Sev.Warn);
                    AddRow(Sev.Warn, $"Discord играет в «{_dcOutputName}», а не в «Voicemeeter AUX Input». Друзья смешаны с игрой, " +
                                     "поэтому попадают в клипы, а их громкость нельзя менять отдельно. " +
                                     "Discord → Настройки → Голос и видео → Устройство вывода → Voicemeeter AUX Input.");
                }
            }
            else
                AddRow(Sev.Info, "Не могу проверить сам: в Discord → Голос и видео устройство вывода должно быть " +
                                 "«Voicemeeter AUX Input», иначе друзья попадают в клипы вместе с игрой.");
        }

        // ── signal ──
        if (!rep.HeardVoice)
        {
            Count(Sev.Fail);
            AddRow(Sev.Fail, "Голос не слышно на входе. Проверь 48V на UMC22, ручку GAIN, кабель и что говоришь в бок B-1.");
        }
        else
        {
            if (rep.Clipping)
            {
                Count(Sev.Fail);
                AddRow(Sev.Fail, $"Перегруз на входе (пик {rep.MaxPeak:0.0} dB): звук хрипит. Убавь GAIN на UMC22.");
            }
            else if (rep.TooQuiet)
            {
                Count(Sev.Warn);
                AddRow(Sev.Warn, $"Тихо на входе (пики {rep.VoicePeak:0} dB). Прибавь GAIN на UMC22 или запусти автонастройку.");
            }
            else AddRow(Sev.Ok, $"Сигнал с микрофона в норме (пики {rep.VoicePeak:0} dB).");

            if (rep.OneSided != null && _vm.Get(S("Mono")) < 0.5f)
            {
                Count(Sev.Fail);
                AddRow(Sev.Fail, $"Голос только в {(rep.OneSided == "L" ? "левом" : "правом")} канале: в записи он будет в одном ухе.",
                    "ВКЛЮЧИТЬ MONO", () => _vm.Set(S("Mono"), 1));
            }
        }

        // ── AI noise removal: switched on isn't the same as working ──
        if (!Denoiser.Available)
        {
            Count(Sev.Warn);
            AddRow(Sev.Warn, "ИИ-шумодав не запустился: не загрузился rnnoise.dll. Скачай программу заново из Releases.");
        }
        else if (!_settings.Denoise)
            AddRow(Sev.Info, "ИИ-шумодав выключен: клавиатуру и вентиляторы может быть слышно.", "ВКЛЮЧИТЬ", () => SetDenoise(true));
        else if (DenoiseProblem() is { } dnProblem)
        {
            Count(Sev.Fail);
            AddRow(Sev.Fail, "ИИ-шумодав включён, но не работает. " + dnProblem,
                "ОТКРЫТЬ VOICEMEETER", () => _vm.Script("Command.Show=1;"));
        }
        else if (_settings.DenoiseMix < 0.01f)
        {
            Count(Sev.Warn);
            AddRow(Sev.Warn, "ИИ-шумодав включён, но сила стоит на 0 %: он ничего не убирает.", "ПОСТАВИТЬ 80 %", () => ApplyDenoise(true, 0.8f));
        }
        else AddRow(Sev.Ok, $"ИИ-шумодав работает: звук идёт через него ({_fx.SampleRate} Hz, сила {Math.Round(_settings.DenoiseMix * 100)} %).");

        // ── something left turned down (e.g. the panel was killed mid-duck)? ──
        int vCount = _vm.Type switch { VmType.Standard => 1, VmType.Banana => 2, _ => 3 };
        for (int v = 0; v < vCount; v++)
        {
            int idx = _vm.HardwareStrips + v;
            var g = _vm.Get($"Strip[{idx}].Gain");
            if (g > -0.5f) continue;
            var name = v == 0 ? "Voicemeeter Input (весь звук компьютера)" : v == 1 ? "Voicemeeter AUX (Discord)" : "Voicemeeter VAIO3";
            Count(Sev.Warn);
            AddRow(Sev.Warn, $"Вход «{name}» убавлен на {-g:0.#} dB — всё, что через него играет, звучит тише.",
                "ВЕРНУТЬ 0 dB", () => _vm.Set($"Strip[{idx}].Gain", 0));
        }

        var a1Gain = _vm.Get("Bus[0].Gain");
        if (a1Gain < -0.5f)
        {
            Count(Sev.Warn);
            AddRow(Sev.Warn, $"Выход на наушники (A1) убавлен на {-a1Gain:0.#} dB — тише вообще всё.",
                "ВЕРНУТЬ 0 dB", () => _vm.Set("Bus[0].Gain", 0));
        }

        var quiet = AppDucker.QuietApps();
        if (quiet.Count > 0)
        {
            Count(Sev.Warn);
            AddRow(Sev.Warn, "В микшере громкости Windows убавлены программы: " +
                             string.Join(", ", quiet.Select(q => $"{q.Name} {q.Percent}%")) + ".",
                "ВСЕ НА 100%", AppDucker.ResetVolumes);
        }
        else AddRow(Sev.Ok, "В микшере Windows все программы на полной громкости.");

        // ── Windows ──
        var formats = WindowsAudioChecks.ActiveEndpointFormats();
        if (formats.Count > 0)
        {
            var bad = formats.Where(f => f.SampleRate != 48000).ToList();
            if (bad.Count > 0)
            {
                Count(Sev.Warn);
                var list = string.Join("\n", bad.Select(f => $"   • {f.Name} — {f.SampleRate} Hz ({(f.IsCapture ? "запись" : "воспроизведение")})"));
                AddRow(Sev.Warn, "Не все устройства на 48000 Hz. Из-за разной частоты бывают щелчки и треск. " +
                                 "Свойства устройства → Дополнительно → поставь 48000 Hz:\n" + list,
                    "ОТКРЫТЬ «ЗВУК»", WindowsAudioChecks.OpenSoundPanel);
            }
            else AddRow(Sev.Ok, $"Все активные устройства на 48000 Hz ({formats.Count} шт.)");
        }
        else AddRow(Sev.Info, "Не удалось прочитать частоты устройств Windows. Проверь вручную, что везде стоит 48000 Hz.");

        // recorders (MidnightClips, ShadowPlay "system sounds") capture the default playback device as a whole
        var defOut = DefaultOutputName();
        if (defOut.Length > 0 && _vm.Type != VmType.Standard)
        {
            bool vmMain = defOut.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase) &&
                          !defOut.Contains("AUX", StringComparison.OrdinalIgnoreCase) &&
                          !defOut.Contains("VAIO3", StringComparison.OrdinalIgnoreCase);
            if (vmMain) AddRow(Sev.Ok, "Звук Windows по умолчанию идёт в Voicemeeter Input — программы записи пишут только его, без Discord.");
            else
            {
                Count(Sev.Warn);
                AddRow(Sev.Warn, $"Устройство воспроизведения по умолчанию — «{defOut}». Программы записи (MidnightClips, «Системные звуки» ShadowPlay) " +
                                 "пишут его целиком; если это наушники, в запись попадает всё, что ты слышишь, включая друзей. " +
                                 "Сделай по умолчанию «Voicemeeter Input».",
                    "ОТКРЫТЬ «ЗВУК»", WindowsAudioChecks.OpenSoundPanel);
            }
        }

        if (WindowsAudioChecks.MicrophoneBlocked())
        {
            Count(Sev.Fail);
            AddRow(Sev.Fail, "Windows запрещает программам доступ к микрофону.", "ОТКРЫТЬ НАСТРОЙКИ", WindowsAudioChecks.OpenMicPrivacy);
        }
        else AddRow(Sev.Ok, "Доступ к микрофону в Windows разрешён.");

        if (WindowsAudioChecks.DuckingEnabled())
        {
            Count(Sev.Warn);
            AddRow(Sev.Warn, "Windows приглушает игру и музыку, когда ты говоришь в Discord (вкладка «Связь»).",
                "ОТКЛЮЧИТЬ", WindowsAudioChecks.DisableDucking);
        }
        else AddRow(Sev.Ok, "Windows не приглушает звук во время разговора.");

        ToolStep.Text = fails + warns == 0 ? "ВСЁ ЧИСТО" : $"ПРОБЛЕМ: {fails}  •  ПРЕДУПРЕЖДЕНИЙ: {warns}";
        ToolSub.Text = fails + warns == 0
            ? "Цепочка в порядке. Если голос всё равно не нравится, запусти автонастройку."
            : "Жми кнопки справа: большую часть исправлю сам.";

        Log.Info($"диагностика: проблем {fails}, предупреждений {warns}");
        AddRow(Sev.Info, "Если что-то работает не так, а проверка этого не видит, открой журнал: там записаны ошибки и падения программы.",
            "ЖУРНАЛ", () => Log.Open());

        AddToolButton("ПРОВЕРИТЬ ЕЩЁ РАЗ", StartDiagnostics);
        AddToolButton("АВТОНАСТРОЙКА", StartCalibration);
        AddToolButton("ЗАКРЫТЬ", CloseTool);
    }

    /// <summary>Which Voicemeeter virtual input a Windows playback device feeds; -1 if it isn't one.</summary>
    private int VirtualStripOf(string? device)
    {
        if (string.IsNullOrEmpty(device)) return -1;
        var d = device.ToLowerInvariant();
        if (!d.Contains("voicemeeter")) return -1;
        if (d.Contains("aux")) return _vm.Type == VmType.Standard ? -1 : _vm.HardwareStrips + 1;
        if (d.Contains("vaio3")) return _vm.Type == VmType.Potato ? _vm.HardwareStrips + 2 : -1;
        if (d.Contains("voicemeeter input")) return _vm.HardwareStrips;
        return -1;
    }

    /// <summary>
    /// Interface sounds and the push-to-talk click play into the Windows default device.
    /// Friends must not hear them (B1), and they'd better not end up in clips (B2/B3) either.
    /// </summary>
    private void CheckOwnSounds(string? defOut, int defStrip, Action<Sev> Count)
    {
        bool anySounds = _settings.SoundsEnabled || (_settings.PttClick && PttActive);
        if (defOut == null || !anySounds) return;
        var what = _settings.PttClick && PttActive ? "Щелчок рации и звуки программы" : "Звуки программы";

        if (defStrip < 0)
        {
            Count(Sev.Ok);
            AddRow(Sev.Ok, $"{what} играют в «{defOut}» мимо Voicemeeter — друзья их не слышат.");
            return;
        }
        if (_vm.Get($"Strip[{defStrip}].B1") >= 0.5f) return; // already reported above as B1 leaking

        var rec = new System.Collections.Generic.List<string>();
        if (_vm.Type != VmType.Standard && _vm.Get($"Strip[{defStrip}].B2") >= 0.5f) rec.Add("B2");
        if (_vm.Type == VmType.Potato && _vm.Get($"Strip[{defStrip}].B3") >= 0.5f) rec.Add("B3");
        int aBuses = _vm.Type switch { VmType.Standard => 1, VmType.Banana => 3, _ => 5 };
        bool heard = false;
        for (int a = 1; a <= aBuses && !heard; a++) heard = _vm.Get($"Strip[{defStrip}].A{a}") >= 0.5f;

        if (rec.Count > 0)
        {
            Count(Sev.Warn);
            AddRow(Sev.Warn, $"{what} играют в «{defOut}» (устройство Windows по умолчанию), а оно идёт в {string.Join(" и ", rec)} — " +
                             "вместе с игрой они попадут в клипы и запись. Друзья их не слышат. Если щелчки в клипах мешают — выключи их.",
                "ВЫКЛ. ЗВУКИ", () =>
                {
                    _settings.SoundsEnabled = false;
                    _settings.PttClick = false;
                    _settings.Save();
                    Sfx.Enabled = false;
                    SfxT.IsChecked = false;
                    PttClickT.IsChecked = false;
                });
        }
        else if (!heard)
        {
            Count(Sev.Warn);
            AddRow(Sev.Warn, $"{what} играют в «{defOut}», но этот вход Voicemeeter не выведен в наушники (A) — ты их не слышишь.",
                "ВКЛЮЧИТЬ A1", () => _vm.Set($"Strip[{defStrip}].A1", 1));
        }
        else
        {
            Count(Sev.Ok);
            AddRow(Sev.Ok, $"{what} играют в «{defOut}» и идут только тебе в наушники — друзья их не слышат.");
        }
    }

    // ───────────────────────── info panel (what's new, settings trouble) ─────────────────────────

    /// <summary>Show a message in the tool panel. Does nothing while calibration or diagnostics is running.</summary>
    private void ShowInfo(string title, string step, string sub, string body, Sev sev = Sev.Info)
    {
        if (_toolMode is ToolMode.Calib or ToolMode.Diag or ToolMode.Listen) return;
        OpenTool(ToolMode.Info, title);
        ToolButtons.Children.Clear();
        ToolMeter.Visibility = Visibility.Collapsed;
        ToolStep.Text = step;
        ToolSub.Text = sub;
        foreach (var block in body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            AddRow(sev, block.Trim());
        AddToolButton("ЗАКРЫТЬ", CloseTool);
    }

    // ───────────────────────── UI helpers ─────────────────────────

    private enum Sev { Ok, Warn, Fail, Info }

    private void AddRow(Sev sev, string text, string? fixLabel = null, Action? fix = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var (tagText, tagBg, tagFg) = sev switch
        {
            Sev.Ok => ("OK", P5.White, P5.Black),
            Sev.Warn => ("!", P5.DarkRed, P5.White),
            Sev.Fail => ("✕", P5.Red, P5.White),
            _ => ("i", P5.Coal, P5.White),
        };
        var tag = new Border
        {
            Background = tagBg,
            Width = 44,
            Height = 26,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            RenderTransform = new SkewTransform(-15, 0),
            Child = new TextBlock
            {
                Text = tagText,
                Foreground = tagFg,
                FontFamily = new FontFamily("Arial Black"),
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        grid.Children.Add(tag);

        var tb = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = sev == Sev.Ok ? P5.Grey : P5.White,
            FontSize = 14,
            Margin = new Thickness(0, 3, 10, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetColumn(tb, 1);
        grid.Children.Add(tb);

        if (fixLabel != null && fix != null)
        {
            var btn = new SlashToggle { Text = fixLabel, IsToggle = false, Height = 32, FontSize = 12, VerticalAlignment = VerticalAlignment.Top };
            btn.Click += _ =>
            {
                fix();
                btn.Text = "ГОТОВО ✓";
                btn.IsToggle = true;
                btn.IsChecked = true;
                btn.IsEnabled = false;
                tb.Foreground = P5.Grey;
            };
            Grid.SetColumn(btn, 2);
            grid.Children.Add(btn);
        }

        ToolBody.Children.Add(grid);
    }

    private void AddToolButton(string text, Action onClick)
    {
        var sound = text is "ОТМЕНА" or "ЗАКРЫТЬ" ? "cancel" : text == "ПРИМЕНИТЬ" ? "confirm" : "click";
        var b = new SlashToggle { Text = text, IsToggle = false, Height = 40, FontSize = 15, Sound = sound };
        b.Click += _ => onClick();
        ToolButtons.Children.Add(b);
    }
}
