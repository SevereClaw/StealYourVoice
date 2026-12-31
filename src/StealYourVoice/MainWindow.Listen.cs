using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using StealYourVoice.Audio;

namespace StealYourVoice;

/// <summary>
/// «Послушать себя»: record 5 seconds of what Discord and recording get (bus B1, after gate, compressor,
/// voice effects and soundboard), then play it back into your headphones only (through the AUX input, like the soundboard).
/// The untouched mic is recorded alongside, so the same words can be compared without the AI noise removal and at different strengths.
/// </summary>
public partial class MainWindow
{
    private const double ListenSeconds = 5;
    private BusRecorder? _listenRec;
    private DispatcherTimer? _listenTimer;
    private DateTime _listenStart;
    private Clip? _listenClip;
    private RawTap? _listenRaw;     // the same seconds straight from the mic
    private float? _listenMix;      // strength being compared now: -1 = without the noise removal, null = the B1 recording
    private int _listenRender;      // a newer click on a strength cancels the older one

    private void InitListen()
    {
        ListenBtn.Click += _ => StartListen();
    }

    private void StartListen()
    {
        if (!_vm.IsConnected) { StatusText.Text = "НЕТ СВЯЗИ С VOICEMEETER"; return; }
        if (_toolMode is ToolMode.Calib or ToolMode.Diag) return;
        StopListen();
        Audio.Sfx.Play("whoosh");

        OpenTool(ToolMode.Listen, "ПОСЛУШАТЬ СЕБЯ");
        ToolButtons.Children.Clear();
        AddToolButton("ОТМЕНА", () => { StopListen(); CloseTool(); });

        if (_vm.Type == Voicemeeter.VmType.Standard)
        {
            ListenFail("В Voicemeeter Standard нет отдельного входа для наушников, через который я могу проиграть запись только тебе. " +
                       "Нужен Voicemeeter Banana или Potato.");
            return;
        }
        if (_vm.Get(B1("Mute")) >= 0.5f)
        {
            ListenFail("Выход B1 в MUTE — сейчас тебя никто не слышит. Включи его и попробуй ещё раз.");
            return;
        }

        // tap the mic first: connecting our processing may take a moment, better before the recording starts than during it
        if (Denoiser.Available)
        {
            _fx.Tap = _listenRaw = new RawTap(_fx.SampleRate, ListenSeconds + 1);
            PushFxParams();
            SyncFxEngine();
        }

        _listenRec = BusRecorder.Open(name => BusOfDevice(name) == "B1", ListenSeconds, out var err);
        if (_listenRec == null)
        {
            Log.Warn("послушать себя: " + err);
            ListenFail("Не получилось записать шину B1 (" + err + "). Проверь, что устройство «Voicemeeter Out B1» включено " +
                       "в настройках звука Windows (вкладка «Запись»).");
            return;
        }

        bool muted = _vm.Get(S("Mute")) >= 0.5f;
        ToolSub.Text = muted && _settings.PttVk != 0
            ? "Держи клавишу «нажми и говори» и скажи пару фраз, как в игре. Записываю ровно то, что слышат друзья и запись."
            : muted
                ? "Микрофон в MUTE — запишется тишина. Включи микрофон или говори, когда включишь."
                : "Скажи пару фраз, как в игре. Записываю ровно то, что слышат друзья и запись.";
        _listenStart = DateTime.Now;
        _listenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _listenTimer.Tick += (_, _) => ListenTick();
        _listenTimer.Start();
        Log.Info($"послушать себя: запись с «{_listenRec.DeviceName}»");
    }

    private void ListenTick()
    {
        if (_toolMode != ToolMode.Listen) { StopListen(); return; } // the panel was closed

        if (_listenRec != null)
        {
            var p = _listenRec.Peak;
            _listenRec.Peak = p * 0.5f;
            ToolMeter.Push(p);
            var left = ListenSeconds - (DateTime.Now - _listenStart).TotalSeconds;
            ToolStep.Text = $"ГОВОРИ... {Math.Max(0, Math.Ceiling(left)):0}";
            if (left > 0 && !_listenRec.Full) return;

            var data = _listenRec.Finish(_fx.SampleRate);
            _listenRec.Dispose();
            _listenRec = null;
            _fx.Tap = null;
            PlayListen(data);
            return;
        }

        // playing back
        if (_listenClip != null && _fx.Clip == _listenClip)
        {
            var c = _listenClip;
            ToolMeter.Push(0);
            ToolStep.Text = $"СЛУШАЙ... {Math.Max(0, Math.Ceiling((c.Frames - c.Pos) / (double)Math.Max(1, _fx.SampleRate))):0}";
            return;
        }

        // done
        _listenTimer?.Stop();
        _listenTimer = null;
        _listenClip = null;
        if (_listenMix != null) { ShowCompare(); return; }
        ToolStep.Text = "ВОТ ТАК ТЕБЯ СЛЫШАТ";
        ToolSub.Text = "Не нравится? Поправь шумодав, компрессор или эффект голоса и послушай ещё раз. Если голос хрипит — запусти автонастройку.";
        ToolMeter.Visibility = Visibility.Collapsed;
        ToolButtons.Children.Clear();
        if (HasRawVoice()) AddToolButton("СРАВНИТЬ ИИ-ШУМОДАВ", ShowCompare);
        AddToolButton("ЕЩЁ РАЗ", StartListen);
        AddToolButton("АВТОНАСТРОЙКА", () => { CloseTool(); StartCalibration(); });
        AddToolButton("ЗАКРЫТЬ", CloseTool);
    }

    private void PlayListen(float[] data)
    {
        float peak = 0;
        foreach (var v in data) { var a = Math.Abs(v); if (a > peak) peak = a; }
        if (data.Length < 2 || peak < 0.003f) // below about −50 dB: nothing reached B1
        {
            _listenTimer?.Stop();
            _listenTimer = null;
            ListenFail("На шину B1 не пришло ни звука. Значит, тебя сейчас не слышно и в Discord / записи. " +
                       "Запусти диагностику — она покажет, где обрывается цепочка.", diag: true);
            return;
        }

        if (!StartListenClip(data)) return;
        ToolSub.Text = "Играю тебе в наушники. Друзья это не слышат.";
        Audio.Sfx.Play("confirm");
    }

    /// <summary>Play into the headphones only. false — Voicemeeter refused, the panel already says so.</summary>
    private bool StartListenClip(float[] data)
    {
        if (_fx.Clip is { } old) old.Stop = true;
        _playingPath = null;
        _listenClip = new Clip { Data = data, ToFriends = 0, ToMe = 1f };
        _fx.Clip = _listenClip;
        PushFxParams();
        SyncFxEngine();
        if (!_fx.Registered)
        {
            _listenTimer?.Stop();
            _listenTimer = null;
            _listenClip = null;
            ListenFail("Не получилось проиграть запись: " + _fx.LastError);
            return false;
        }
        return true;
    }

    // ── the same words without the AI noise removal and at different strengths ──

    private static readonly float[] CompareMixes = { -1f, 0.6f, 0.8f, 1f };

    private static string MixName(float mix) => mix < 0 ? "БЕЗ ИИ-ШУМОДАВА" : $"{Math.Round(mix * 100)} %";

    private bool HasRawVoice()
    {
        if (_listenRaw is not { } raw || !Denoiser.Supports(raw.Rate) || raw.Pos < raw.Rate) return false;
        for (int i = 0; i < raw.Pos * 2; i++) if (Math.Abs(raw.Data[i]) > 0.003f) return true;
        return false;
    }

    private void ShowCompare()
    {
        ToolStep.Text = _listenMix is float was ? "ЭТО БЫЛО: " + MixName(was) : "СРАВНИ НА СЛУХ";
        ToolSub.Text = "Одни и те же слова: без ИИ-шумодава и с разной силой. Слышно только тебе. " +
                       "Обычный шумодав, компрессор и эффекты голоса здесь не участвуют.";
        ToolMeter.Visibility = Visibility.Collapsed;
        ToolButtons.Children.Clear();
        foreach (var m in CompareMixes)
        {
            float mix = m;
            AddToolButton("▶ " + MixName(mix), () => PlayCompare(mix));
        }
        if (_listenMix is float pick)
            AddToolButton(pick < 0 ? "ВЫКЛЮЧИТЬ ИИ-ШУМОДАВ" : "ОСТАВИТЬ " + MixName(pick), () =>
            {
                StopListen();
                CloseTool();
                if (pick >= 0) ApplyDenoise(true, pick); // sets the strength, SetDenoise below says it
                SetDenoise(pick >= 0);
            });
        AddToolButton("ЕЩЁ РАЗ", StartListen);
        AddToolButton("ЗАКРЫТЬ", () => { StopListen(); CloseTool(); });
    }

    private async void PlayCompare(float mix)
    {
        if (_listenRaw is not { } raw) return;
        int job = ++_listenRender;
        var data = new float[raw.Pos * 2];
        Array.Copy(raw.Data, data, data.Length);
        // as loud as Voicemeeter would make it, and in both ears if the mic is switched to mono
        float gain = (float)Math.Pow(10, (_vm.Get(S("Gain")) + _vm.Get(B1("Gain"))) / 20);
        bool mono = _vm.Get(S("Mono")) >= 0.5f;
        try
        {
            data = await Task.Run(() =>
            {
                var d = Denoiser.Render(data, raw.Rate, mix);
                for (int i = 0; i + 1 < d.Length; i += 2)
                {
                    float l = d[i] * gain, r = d[i + 1] * gain;
                    if (mono) l = r = (l + r) / 2;
                    d[i] = Math.Clamp(l, -1f, 1f);
                    d[i + 1] = Math.Clamp(r, -1f, 1f);
                }
                return d;
            });
        }
        catch (Exception ex) { Log.Error("сравнение ИИ-шумодава", ex); return; }
        // closed, recorded again or picked another strength meanwhile
        if (job != _listenRender || _toolMode != ToolMode.Listen || _listenRaw != raw) return;

        _listenMix = mix;
        ShowCompare(); // the «keep this one» button follows the choice
        if (!StartListenClip(data)) return;
        ToolSub.Text = "Играет: " + MixName(mix) + ". Можно сразу нажать другую кнопку и сравнить.";
        if (_listenTimer != null) return;
        _listenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _listenTimer.Tick += (_, _) => ListenTick();
        _listenTimer.Start();
    }

    private void ListenFail(string text, bool diag = false)
    {
        ToolStep.Text = "НЕ ВЫШЛО";
        ToolSub.Text = "";
        ToolMeter.Visibility = Visibility.Collapsed;
        ToolBody.Children.Clear();
        ToolButtons.Children.Clear();
        AddRow(Sev.Warn, text);
        if (diag) AddToolButton("ДИАГНОСТИКА", StartDiagnostics);
        AddToolButton("ЗАКРЫТЬ", CloseTool);
    }

    /// <summary>Stop recording and playback (panel closed, window closing).</summary>
    private void StopListen()
    {
        _listenTimer?.Stop();
        _listenTimer = null;
        _listenRec?.Dispose();
        _listenRec = null;
        if (_listenClip != null && _fx.Clip == _listenClip) _listenClip.Stop = true;
        _listenClip = null;
        _fx.Tap = null;
        _listenRaw = null;
        _listenMix = null;
        _listenRender++;
    }
}
