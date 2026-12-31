using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using StealYourVoice.Controls;
using StealYourVoice.Voicemeeter;

namespace StealYourVoice;

public partial class MainWindow : Window
{
    private readonly VmClient _vm = new();
    private readonly DispatcherTimer _timer;
    private System.Windows.Forms.NotifyIcon? _tray;
    private TrayMenu? _trayMenu;
    private TrayItem? _trayMute, _trayPtt, _trayRec;
    private int _strip;
    private int _tick;
    private bool _exiting;
    private bool _balloonShown;
    private bool _paramsDirty;
    private Audio.AudioWatch? _audioWatch;

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);
    private readonly Updater _updater = new();
    private readonly DispatcherTimer _updateTimer;
    private bool _updating;

    private readonly Settings _settings = Settings.Load();
    private MicToast? _toast;
    private Audio.Ducker? _ducker;
    private DateTime _lastGameSound = DateTime.MinValue;
    private readonly Audio.AppDucker _appDucker = new();
    private bool _capturingHotkey;
    private IntPtr _hwnd;
    private const int HotkeyId = 0x5359;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private string S(string p) => $"Strip[{_strip}].{p}";
    private string B1(string p) => $"Bus[{_vm.B1Index}].{p}";

    public MainWindow()
    {
        InitializeComponent();
        _strip = Math.Max(0, _settings.Strip);

        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };

        MinBtn.Click += _ => HideToTray();
        CloseBtn.Click += _ => HideToTray(); // the noise network and voice effects live in this program — a real exit is in the tray menu
        Application.Current.SessionEnding += (_, _) => _exiting = true; // Windows is shutting down: don't hold it up
        OfflineCloseBtn.Click += _ => ExitApp();
        LaunchBtn.Click += _ => { OfflineText.Text = "Запускаю Voicemeeter..."; _vm.Launch(); };

        // mic strip
        InitMicSliderText();
        GainS.ValueChanged += v => _vm.Set(S("Gain"), (float)v);
        GateS.ValueChanged += v => { GateTouched(); _vm.Set(S("Gate"), (float)v); };
        CompS.ValueChanged += v => _vm.Set(S("Comp"), (float)v);
        ToneS.ValueChanged += v => { ToneTouched(); _vm.Set(S("Color_x"), (float)(v / 10.0)); };
        MonoT.Click += t => _vm.Set(S("Mono"), t.IsChecked ? 1 : 0);
        MuteT.Click += t => { _vm.Set(S("Mute"), t.IsChecked ? 1 : 0); UpdateTrayMute(); };
        A1T.Click += t =>
        {
            _vm.Set(S("A1"), t.IsChecked ? 1 : 0);
            // A1 without a hardware device = silence. Ask where the headphones are.
            if (t.IsChecked && string.IsNullOrWhiteSpace(_vm.GetString("Bus[0].device.name")))
                ShowHeadphonesMenu("Выбери наушники — без них A1 молчит");
        };
        HeadBtn.Click += _ => ShowHeadphonesMenu(null);
        B1T.Click += t => _vm.Set(S("B1"), t.IsChecked ? 1 : 0);
        DeviceBtn.Click += _ => ShowDeviceMenu();

        // output bus
        OutGainS.ValueChanged += v => _vm.Set(B1("Gain"), (float)v);
        OutMuteT.Click += t => _vm.Set(B1("Mute"), t.IsChecked ? 1 : 0);

        InitTools();
        InitDucking();
        InitTabs();
        InitFit();
        InitFx();
        InitExtras();
        InitMidnight();
        InitLink();
        InitVoiceFx();
        InitBoard();
        InitDiscord();
        InitPtt();
        InitAway();
        InitEarGuard();
        InitRecord();
        InitTour();
        InitGameVolume();
        InitDenoise();
        InitMicSwitches();
        InitListen();
        InitClipWarn();

        // presets
        BuildPresets();
        SaveOk.Click += _ => SaveOverlayOk();
        SaveCancel.Click += _ => SaveOverlay.Visibility = Visibility.Collapsed;
        PresetNameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) SaveOverlayOk();
            else if (e.Key == Key.Escape) SaveOverlay.Visibility = Visibility.Collapsed;
        };

        // bottom bar: hotkey / toast / autostart
        var cur = Updater.Current;
        CheckUpdBtn.Click += async _ =>
        {
            if (_updater.Ready) { ApplyUpdate(); return; } // already downloaded — install right away
            await CheckForUpdates(true);
        };
        VersionText.Text = VersionLabel;
        VersionText.Cursor = Cursors.Hand;
        VersionText.ToolTip = "Нажми, чтобы проверить обновления";
        VersionText.MouseLeftButtonDown += async (_, e) =>
        {
            e.Handled = true; // don't start window drag
            await CheckForUpdates(true);
        };
        ToastT.IsChecked = _settings.ShowToast;
        ToastT.Click += t => { _settings.ShowToast = t.IsChecked; _settings.Save(); };
        AutostartT.IsChecked = IsAutostart();
        AutostartT.Click += t => { SetAutostart(t.IsChecked); t.IsChecked = IsAutostart(); };
        HotkeyBtn.Click += _ => StartHotkeyCapture();
        PreviewKeyDown += OnPreviewKeyDown;

        ShowVmBtn.Click += _ => _vm.Script("Command.Show=1;");
        RestartBtn.Click += _ => _vm.Script("Command.Restart=1;");

        SetupTray();

        if (Settings.LoadProblem is { } problem)
        {
            _tray?.ShowBalloonTip(6000, "Steal Your Voice", problem, System.Windows.Forms.ToolTipIcon.Warning);
            Loaded += (_, _) => ShowInfo("НАСТРОЙКИ", "ФАЙЛ НАСТРОЕК БЫЛ ПОВРЕЖДЁН", problem,
                "Обычно так бывает, если компьютер выключился или программа упала в момент сохранения. " +
                "Теперь настройки сохраняются так, что это не повторится.\n\n" +
                "Проверь пресеты, голоса и саундборд. Подробности — в журнале (ДИАГНОСТИКА → ЖУРНАЛ).", Sev.Warn);
        }

        // auto-update: first check shortly after start, then every 6 hours
        UpdateBtn.Click += _ => ApplyUpdate();
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromMinutes(30);
            await CheckForUpdates(false);
        };
        _updateTimer.Start();

        _timer =new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += OnTick;
        _timer.Start();

        // window handle exists even when we start hidden in the tray
        // older versions allowed bare typing keys (e.g. Enter) — those would hijack the key system-wide
        if (_settings.HotkeyVk != 0 && !IsAllowedHotkey(KeyInterop.KeyFromVirtualKey(_settings.HotkeyVk), _settings.HotkeyMods))
        {
            _settings.HotkeyVk = 0x13; // Pause
            _settings.HotkeyMods = 0;
            _settings.Save();
        }

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        RegisterMuteHotkey();
        RegisterFxHotkey();
        RegisterSoundHotkeys();
        RegisterVoiceKeys();
        RegisterPttToggleHotkey();
        SyncGameKnob();
        UpdatePttBtn(); // the tray menu exists now
    }

    // ───────────────────────── polling ─────────────────────────

    private void OnTick(object? sender, EventArgs e)
    {
        _tick++;

        // nothing on screen and nothing reacting to sound → no need to run 30 times a second
        bool busy = IsVisible || _settings.DuckEnabled || _settings.DuckFriends
                    || _settings.OverlayCorner != 0 || _settings.SpeakersCorner != 0;
        double wantMs = busy ? 33 : 100;
        if (Math.Abs(_timer.Interval.TotalMilliseconds - wantMs) > 1) _timer.Interval = TimeSpan.FromMilliseconds(wantMs);

        DiscordTick();
        VoiceLogTick();   // кто говорит в Discord — для меток в клипах MidnightClips
        if (_tick % 60 == 30) CheckMicPlugged();
        if (_tick % 3 == 0) FollowVoiceTick();
        if (_tick % 3 == 1) TwoMicTick();
        if (_tick % 60 == 15) AppsTick();
        if (_tick % 30 == 7) BoardTick();
        if (_tick % 30 == 19) FriendsTick();
        if (_tick % 150 == 0) SyncVolumeKeys();

        if (!_vm.IsConnected)
        {
            if (_tick % 30 == 1)
            {
                if (_vm.Connect()) OnConnected();
                else ShowOffline(_vm.LastError);
            }
            return;
        }

        // ducking changes a fader on every tick; re-reading all parameters that often is wasted work
        if (_vm.IsDirty()) _paramsDirty = true;
        if (_paramsDirty && _tick % (IsVisible ? 3 : 10) == 0)
        {
            _paramsDirty = false;
            RefreshParams();
        }
        if (!_vm.IsConnected) { ShowOffline(_vm.LastError); return; }

        if (IsVisible)
        {
            MicMeter.Push(_vm.StripLevel(_strip));
            OutMeter.Push(_vm.BusLevel(_vm.B1Index));
        }

        if (_tick % (busy ? 30 : 10) == 1) { FxTick(); RefreshDenoiseState(); }
        ToolTick();
        ExtrasTick();
        ClipWarnTick();
        AwayTick();
        RecordTick();
        if (_tick % 15 == 4) TourTick();
        DuckTick();
        if (_tick % 60 == 41) MidnightTick();
    }

    private void OnConnected()
    {
        if (_strip >= _vm.HardwareStrips) _strip = 0;
        Audio.Ducker.RestoreAfterCrash(_vm);
        ReapplyPtt();
        ApplyEarGuard();
        _fx.Stop(); // a fresh Voicemeeter session needs a fresh registration
        SyncFxEngine();
        PushFxParams();
        SyncVolumeKeys();
        BuildStripButtons();
        RefreshParams();
        if (_settings.MidnightClips == true) ApplyMidnight(false);   // Voicemeeter мог запуститься со старой раскладкой
        Offline.Visibility = Visibility.Collapsed;
        if (!_fxFailed) StatusText.Text = $"VOICEMEETER {_vm.Type.ToString().ToUpperInvariant()} // НА СВЯЗИ";
    }

    private void ShowOffline(string reason)
    {
        Offline.Visibility = Visibility.Visible;
        OfflineText.Text = string.IsNullOrEmpty(reason) ? "Voicemeeter не запущен." : reason;
        StatusText.Text = "НЕТ СВЯЗИ С VOICEMEETER";
    }

    private void RefreshParams()
    {
        if (!_vm.IsConnected) return;

        SetSlider(GainS, _vm.Get(S("Gain")));
        RefreshGate();
        SetSlider(CompS, _vm.Get(S("Comp")));
        RefreshTone();
        MonoT.IsChecked = _vm.Get(S("Mono")) >= 0.5f;
        MuteT.IsChecked = _vm.Get(S("Mute")) >= 0.5f;
        A1T.IsChecked = _vm.Get(S("A1")) >= 0.5f;
        B1T.IsChecked = _vm.Get(S("B1")) >= 0.5f;

        SetSlider(OutGainS, _vm.Get(B1("Gain")));
        OutMuteT.IsChecked = _vm.Get(B1("Mute")) >= 0.5f;
        GameToB2T.IsChecked = _vm.Type != VmType.Standard && _vm.Get($"Strip[{_vm.HardwareStrips}].B2") >= 0.5f;
        GameToB2T.Visibility = _vm.Type == VmType.Standard ? Visibility.Collapsed : Visibility.Visible;
        DuckAuxT.Visibility = _vm.Type == VmType.Standard ? Visibility.Collapsed : Visibility.Visible;

        var dev = _vm.GetString(S("device.name"));
        if (dev.Length > 42) dev = dev[..40] + "…";
        DeviceBtn.Text = "УСТРОЙСТВО: " + (string.IsNullOrWhiteSpace(dev) ? "НЕ ВЫБРАНО" : dev.ToUpperInvariant());

        var head = _vm.GetString("Bus[0].device.name");
        if (head.Length > 40) head = head[..38] + "…";
        HeadBtn.Text = "НАУШНИКИ (A1): " + (string.IsNullOrWhiteSpace(head) ? "НЕ ВЫБРАНЫ ⚠" : head.ToUpperInvariant());

        RefreshExtras();
        RefreshMidnightUi();
        CheckMicChanged();
        RefreshRoutedStrips();
        UpdateTrayMute();
    }

    private static void SetSlider(SlashSlider s, double v)
    {
        if (!s.IsDragging) s.Value = v;
    }

    // ───────────────────────── strips / devices ─────────────────────────

    private void BuildStripButtons()
    {
        StripPanel.Children.Clear();
        StripPanel.Children.Add(new TextBlock
        {
            Text = "ВХОД:",
            Foreground = P5.Grey,
            FontFamily = new System.Windows.Media.FontFamily("Arial Black"),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 8)
        });

        for (int i = 0; i < _vm.HardwareStrips; i++)
        {
            int idx = i;
            var label = _vm.GetString($"Strip[{i}].Label");
            var t = new SlashToggle
            {
                Text = $"{i + 1}" + (string.IsNullOrWhiteSpace(label) ? "" : $" {label.ToUpperInvariant()}"),
                IsChecked = i == _strip,
                Height = 32,
                FontSize = 13,
                Hint = $"Hardware Input {i + 1} в Voicemeeter"
            };
            t.Click += _ => SelectStrip(idx);
            StripPanel.Children.Add(t);
        }
    }

    private void SelectStrip(int idx)
    {
        _strip = idx;
        SaveStrip();
        _fx.P.Strip = idx;
        Wipe.Play();
        Audio.Sfx.Play("whoosh");
        foreach (var t in StripPanel.Children.OfType<SlashToggle>()) t.IsChecked = false;
        var list = StripPanel.Children.OfType<SlashToggle>().ToList();
        if (idx < list.Count) list[idx].IsChecked = true;
        RefreshParams();
    }

    private void ShowDeviceMenu()
    {
        var menu = new ContextMenu { PlacementTarget = DeviceBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var devices = _vm.InputDevices()
            .OrderBy(d => d.Kind == "wdm" ? 0 : d.Kind == "mme" ? 1 : 2)
            .ThenBy(d => d.Name)
            .ToList();

        if (devices.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Устройства не найдены", IsEnabled = false });

        foreach (var d in devices)
        {
            var dev = d;
            var mi = new MenuItem { Header = dev.ToString() };
            mi.Click += (_, _) => { _vm.SetStripDevice(_strip, dev); };
            menu.Items.Add(mi);
        }

        menu.Items.Add(new Separator());
        var hint = new MenuItem { Header = "WDM — лучший вариант для микрофона", IsEnabled = false };
        menu.Items.Add(hint);
        menu.IsOpen = true;
    }

    private void ShowHeadphonesMenu(string? title)
    {
        var menu = new ContextMenu { PlacementTarget = HeadBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (title != null)
        {
            menu.Items.Add(new MenuItem { Header = title, IsEnabled = false });
            menu.Items.Add(new Separator());
        }

        var devices = _vm.OutputDevices()
            .Where(d => !d.Name.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.Kind == "wdm" ? 0 : d.Kind == "mme" ? 1 : 2)
            .ThenBy(d => d.Name)
            .ToList();

        if (devices.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Устройства не найдены", IsEnabled = false });

        foreach (var d in devices)
        {
            var dev = d;
            var mi = new MenuItem { Header = dev.ToString() };
            mi.Click += (_, _) => _vm.SetBusDevice(0, dev);
            menu.Items.Add(mi);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "WDM — меньше задержка. Если трещит — бери MME", IsEnabled = false });
        menu.IsOpen = true;
    }

    private void SaveStrip()
    {
        _settings.Strip = _strip;
        _settings.Save();
    }

    // ───────────────────────── presets ─────────────────────────

    private void BuildPresets()
    {
        PresetPanel.Children.Clear();

        AddPresetButton("ЧИСТЫЙ", "Шумодав 3, компрессор 4, моно, ИИ-шумодав 100 %", -1.5, () => ApplyBuiltinPreset("ЧИСТЫЙ"));
        AddPresetButton("СТРИМ", "Шумодав 4.5, компрессор 6.5, моно, ИИ-шумодав 80 % — ровный голос поверх игры", 1, () => ApplyBuiltinPreset("СТРИМ"));
        AddPresetButton("СЫРОЙ", "Без обработки (ИИ-шумодав тоже выключается)", -0.5, () => ApplyBuiltinPreset("СЫРОЙ"));

        var rnd = new Random(42);
        foreach (var p in _settings.Presets)
        {
            var preset = p;
            var btn = AddPresetButton(PresetTitle(preset),
                $"Громкость {preset.Gain:0.#} dB, шумодав {preset.Gate:0.#}, компрессор {preset.Comp:0.#}" +
                (preset.Denoise == true ? $", ИИ-шумодав {Math.Round((preset.DenoiseMix ?? 1) * 100)} %" : "") +
                (string.IsNullOrWhiteSpace(preset.DeviceName) ? "" : $"\nМикрофон: {preset.DeviceName}") +
                (string.IsNullOrEmpty(preset.Process) ? "" : $"\nВключается в игре: {preset.Process}.exe"),
                rnd.Next(-20, 21) / 10.0, () => ApplyUserPreset(preset));

            var menu = new ContextMenu();
            var overwrite = new MenuItem { Header = "Перезаписать текущими настройками" };
            overwrite.Click += (_, _) =>
            {
                var fresh = CaptureCurrent(preset.Name);
                fresh.Process = preset.Process;
                fresh.MicMode = preset.MicMode;
                var i = _settings.Presets.IndexOf(preset);
                if (i >= 0) _settings.Presets[i] = fresh;
                _settings.Save();
                BuildPresets();
            };
            var delete = new MenuItem { Header = "Удалить" };
            delete.Click += (_, _) =>
            {
                _settings.Presets.Remove(preset);
                _settings.Save();
                BuildPresets();
            };
            menu.Items.Add(overwrite);
            AddGameMenuItems(menu, preset, btn);
            menu.Items.Add(delete);
            btn.ContextMenu = menu;
        }

        var add = AddPresetButton("+ СВОЙ", "Сохранить текущие настройки как пресет", 2, OpenSaveOverlay);
        add.IsToggle = false;
    }

    private SlashToggle AddPresetButton(string text, string hint, double tilt, Action onClick)
    {
        var b = new SlashToggle { Text = text, IsToggle = false, Tilt = tilt, Hint = hint, Height = 34, FontSize = 14, Sound = "" }; // the banner plays the preset chime
        b.Click += _ => onClick();
        PresetPanel.Children.Add(b);
        return b;
    }

    private bool _savingVoiceSet;   // the name box is for a voice-changer set, not a mic preset

    private void SaveOverlayOk()
    {
        if (!_savingVoiceSet) { SaveNewPreset(); return; }
        if (SaveVoiceSet(PresetNameBox.Text)) SaveOverlay.Visibility = Visibility.Collapsed;
    }

    private void OpenSaveOverlay()
    {
        if (!_vm.IsConnected) return;
        _savingVoiceSet = false;
        SaveTitle.Text = "НОВЫЙ ПРЕСЕТ";
        SaveHint.Text = "Сохранит текущие настройки микрофона и громкость B1";
        PresetNameBox.Text = $"Пресет {_settings.Presets.Count + 1}";
        ShowOverlay(SaveOverlay);
        PresetNameBox.Focus();
        PresetNameBox.SelectAll();
    }

    private void SaveNewPreset()
    {
        var name = PresetNameBox.Text.Trim();
        if (name.Length == 0) return;
        var existing = _settings.Presets.FindIndex(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        var p = CaptureCurrent(name);
        if (existing >= 0) { p.Process = _settings.Presets[existing].Process; p.MicMode = _settings.Presets[existing].MicMode; _settings.Presets[existing] = p; }
        else _settings.Presets.Add(p);
        _settings.Save();
        SaveOverlay.Visibility = Visibility.Collapsed;
        BuildPresets();
    }

    private UserPreset CaptureCurrent(string name) => new()
    {
        Name = name,
        Gain = _vm.Get(S("Gain")),
        Gate = _vm.Get(S("Gate")),
        Comp = _vm.Get(S("Comp")),
        Tone = _vm.Get(S("Color_x")),
        Mono = _vm.Get(S("Mono")) >= 0.5f,
        A1 = _vm.Get(S("A1")) >= 0.5f,
        B1 = _vm.Get(S("B1")) >= 0.5f,
        OutGain = _vm.Get(B1("Gain")),
        DeviceName = _vm.GetString(S("device.name")),
        DeviceKind = CurrentDeviceKind(),
        Denoise = _settings.Denoise,
        DenoiseMix = _settings.DenoiseMix,
    };

    /// <summary>Voicemeeter tells us the device name but not its driver type, so look it up in the device list.</summary>
    private string CurrentDeviceKind()
    {
        var name = _vm.GetString(S("device.name"));
        if (string.IsNullOrWhiteSpace(name)) return "";
        var matches = _vm.InputDevices().Where(d => d.Name == name).ToList();
        return matches.FirstOrDefault(d => d.Kind == "wdm")?.Kind ?? matches.FirstOrDefault()?.Kind ?? "";
    }

    /// <summary>Switch the mic input to the device stored in the preset (only if it differs and is plugged in).</summary>
    private void ApplyPresetDevice(UserPreset p)
    {
        if (string.IsNullOrWhiteSpace(p.DeviceName)) return;
        if (_vm.GetString(S("device.name")) == p.DeviceName) return; // switching restarts audio — don't do it needlessly

        var devices = _vm.InputDevices().Where(d => d.Name == p.DeviceName).ToList();
        var dev = devices.FirstOrDefault(d => d.Kind == p.DeviceKind)
                  ?? devices.FirstOrDefault(d => d.Kind == "wdm")
                  ?? devices.FirstOrDefault();
        if (dev == null)
        {
            StatusText.Text = $"МИКРОФОН ИЗ ПРЕСЕТА НЕ ПОДКЛЮЧЁН: {p.DeviceName.ToUpperInvariant()}";
            return;
        }
        _presetDevice = dev.Name;
        _seenDevice = null; // the next refresh just records the new mic
        _vm.SetStripDevice(_strip, dev);
    }

    private void ApplyUserPreset(UserPreset p, string? reason = null)
    {
        if (!string.IsNullOrEmpty(p.Name))
        {
            p.LastUsed = DateTime.Now;
            _settings.Save();
            _activePreset = p.Name;
        }
        // unnamed = the snapshot we restore when the bound programs close; that one announces itself separately
        if (!string.IsNullOrEmpty(p.Name)) ShowPresetBanner(reason ?? "ПРЕСЕТ ВКЛЮЧЁН", p.Name.ToUpperInvariant());
        ApplyPresetDevice(p);
        _vm.Script(
            $"{S("Gain")}={VmClient.F(p.Gain)};" +
            $"{S("Gate")}={VmClient.F(p.Gate)};" +
            $"{S("Comp")}={VmClient.F(p.Comp)};" +
            $"{S("Color_x")}={VmClient.F(p.Tone)};" +
            $"{S("Mono")}={(p.Mono ? 1 : 0)};" +
            $"{S("A1")}={(p.A1 ? 1 : 0)};" +
            $"{S("B1")}={(p.B1 ? 1 : 0)};" +
            $"{B1("Gain")}={VmClient.F(p.OutGain)};");
        ApplyMicMode(p.MicMode);
        if (p.Denoise is bool dn) ApplyDenoise(dn, p.DenoiseMix);
    }

    // ───────────────────────── mute hotkey ─────────────────────────

    private void RegisterMuteHotkey()
    {
        if (_hwnd == IntPtr.Zero) return;
        UnregisterHotKey(_hwnd, HotkeyId);
        if (_settings.HotkeyVk == 0) { HotkeyBtn.Text = "MUTE НА КЛАВИШЕ: НЕТ"; return; }

        bool ok = RegisterHotKey(_hwnd, HotkeyId, (uint)_settings.HotkeyMods | 0x4000 /* NOREPEAT */, (uint)_settings.HotkeyVk);
        HotkeyBtn.Text = ok
            ? $"MUTE НА КЛАВИШЕ: {HotkeyName()}"
            : $"{HotkeyName()} ЗАНЯТА — ВЫБЕРИ ДРУГУЮ";
    }

    private string HotkeyName()
    {
        var parts = new System.Collections.Generic.List<string>();
        if ((_settings.HotkeyMods & 2) != 0) parts.Add("CTRL");
        if ((_settings.HotkeyMods & 1) != 0) parts.Add("ALT");
        if ((_settings.HotkeyMods & 4) != 0) parts.Add("SHIFT");
        if ((_settings.HotkeyMods & 8) != 0) parts.Add("WIN");
        parts.Add(KeyInterop.KeyFromVirtualKey(_settings.HotkeyVk).ToString().ToUpperInvariant());
        return string.Join("+", parts);
    }

    private void StartHotkeyCapture() => StartHotkeyCapture(false);

    private void StartHotkeyCapture(bool fx)
    {
        _capturingHotkey = true;
        _captureFx = fx;
        CancelPttToggleCapture();
        _captureSlot = -1;
        _captureVoice = null;
        if (_hwnd != IntPtr.Zero) UnregisterHotKey(_hwnd, fx ? FxHotkeyId : HotkeyId);
        (fx ? FxHotkeyBtn : HotkeyBtn).Text = "НАЖМИ КЛАВИШУ...  (ESC — ОТМЕНА, BACKSPACE — УБРАТЬ)";
        Activate();
        Keyboard.Focus(this);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturingHotkey)
        {
            if ((e.Key == Key.Enter || e.Key == Key.Space) && e.OriginalSource is not TextBox && e.OriginalSource is not PasswordBox) e.Handled = true;
            return;
        }
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (HandlePttCaptureKey(key)) return;
        switch (key)
        {
            case Key.LeftCtrl: case Key.RightCtrl: case Key.LeftAlt: case Key.RightAlt:
            case Key.LeftShift: case Key.RightShift: case Key.LWin: case Key.RWin:
                return; // wait for the real key
            case Key.Escape:
                _capturingHotkey = false;
                _captureSlot = -1;
                if (_captureVoice != null) StatusText.Text = "ОТМЕНЕНО";
                _captureVoice = null;
                CancelPttToggleCapture();
                RegisterMuteHotkey();
                RegisterFxHotkey();
                RegisterSoundHotkeys();
                RegisterVoiceKeys();
                BuildBoard();
                return;
            case Key.Back:
                _capturingHotkey = false;
                if (FinishPttToggleCapture(0, 0)) return;
                if (FinishSlotCapture(0, 0)) return;
                if (FinishVoiceCapture(0, 0)) return;
                if (_captureFx) { _settings.FxHotkeyVk = 0; _settings.FxHotkeyMods = 0; }
                else { _settings.HotkeyVk = 0; _settings.HotkeyMods = 0; }
                _settings.Save();
                RegisterMuteHotkey();
                RegisterFxHotkey();
                return;
        }

        int mods = 0;
        var m = Keyboard.Modifiers;
        if (m.HasFlag(ModifierKeys.Alt)) mods |= 1;
        if (m.HasFlag(ModifierKeys.Control)) mods |= 2;
        if (m.HasFlag(ModifierKeys.Shift)) mods |= 4;
        if (m.HasFlag(ModifierKeys.Windows)) mods |= 8;

        if (!IsAllowedHotkey(key, mods))
        {
            // stay in capture mode and explain
            var msg = $"{key.ToString().ToUpperInvariant()} НЕЛЬЗЯ БЕЗ CTRL/ALT/SHIFT — ДРУГУЮ?";
            if (_capturePttToggle) PttToggleBtn.Text = msg;
            else if (_captureSlot != -1 || _captureVoice != null) StatusText.Text = msg;
            else (_captureFx ? FxHotkeyBtn : HotkeyBtn).Text = msg;
            Audio.Sfx.Play("cancel");
            return;
        }

        _capturingHotkey = false;
        if (FinishPttToggleCapture(KeyInterop.VirtualKeyFromKey(key), mods)) return;
        if (FinishSlotCapture(KeyInterop.VirtualKeyFromKey(key), mods)) return;
        if (FinishVoiceCapture(KeyInterop.VirtualKeyFromKey(key), mods)) return;
        if (_captureFx)
        {
            _settings.FxHotkeyVk = KeyInterop.VirtualKeyFromKey(key);
            _settings.FxHotkeyMods = mods;
        }
        else
        {
            _settings.HotkeyVk = KeyInterop.VirtualKeyFromKey(key);
            _settings.HotkeyMods = mods;
        }
        _settings.Save();
        RegisterMuteHotkey();
        RegisterFxHotkey();
    }

    /// <summary>
    /// A global hotkey swallows the key in every program. Bare keys are only allowed if nobody types with them
    /// (F-keys, Pause, Scroll Lock, Insert, numpad extras); anything else needs a modifier.
    /// </summary>
    private static bool IsAllowedHotkey(Key key, int mods)
    {
        if (mods != 0) return key != Key.None;
        if (key >= Key.F1 && key <= Key.F24) return true;
        return key is Key.Pause or Key.Scroll or Key.Insert or Key.Multiply or Key.Divide or Key.Subtract
            or Key.Add or Key.MediaPlayPause or Key.VolumeMute;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_HOTKEY = 0x0312;
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            ToggleMute();
            handled = true;
        }
        else if (msg == WM_HOTKEY && wParam.ToInt32() == FxHotkeyId)
        {
            SetFx(!_settings.FxOn, true);
            handled = true;
        }
        else if (msg == WM_HOTKEY && wParam.ToInt32() == PttToggleHotkeyId)
        {
            TogglePttMode();
            handled = true;
        }
        else if (msg == WM_HOTKEY && OnSoundHotkey(wParam.ToInt32())) handled = true;
        else if (msg == WM_HOTKEY && OnVoiceHotkey(wParam.ToInt32())) handled = true;
        else if (msg == WM_HOTKEY && OnGameVolumeKey(wParam.ToInt32())) handled = true;
        else if (msg == WM_HOTKEY && OnVolumeKey(wParam.ToInt32())) handled = true;
        return IntPtr.Zero;
    }

    // ───────────────────────── autostart ─────────────────────────

    private static bool IsAutostart()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue("StealYourVoice") != null;
        }
        catch { return false; }
    }

    private static void SetAutostart(bool on)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (on && Environment.ProcessPath != null)
                k.SetValue("StealYourVoice", $"\"{Environment.ProcessPath}\" --tray");
            else
                k.DeleteValue("StealYourVoice", false);
        }
        catch { /* ignore */ }
    }

    // ───────────────────────── auto-ducking ─────────────────────────

    private void InitDucking()
    {
        _ducker = new Audio.Ducker(_vm);
        Audio.AppDucker.RestoreAfterCrash();
        _audioWatch = new Audio.AudioWatch();
        // Windows shutting down / logging off: never leave anything ducked behind
        Application.Current.SessionEnding += (_, _) => _ducker?.Restore();
        UpdateExcludeButton();
        ExcludeBtn.Click += _ => ShowExcludeMenu();
        DuckT.IsChecked = _settings.DuckEnabled;
        DuckMainT.IsChecked = _settings.DuckMain;
        DuckAuxT.IsChecked = _settings.DuckAux;
        DuckAmountS.Value = _settings.DuckAmount;
        DuckThreshS.Value = _settings.DuckThreshold;

        DuckT.Click += t =>
        {
            _settings.DuckEnabled = t.IsChecked;
            _settings.Save();
            if (!t.IsChecked) _ducker.Restore();
        };
        DuckMainT.Click += t => { _settings.DuckMain = t.IsChecked; _settings.Save(); };
        DuckAuxT.Click += t => { _settings.DuckAux = t.IsChecked; _settings.Save(); };
        DuckAmountS.ValueChanged += v => { _settings.DuckAmount = v; _settings.Save(); };
        DuckThreshS.ValueChanged += v => { _settings.DuckThreshold = v; _settings.Save(); };
        GameToB2T.Click += t =>
        {
            int vin = _vm.HardwareStrips; // "Voicemeeter Input" virtual strip
            if (t.IsChecked)
            {
                // clips mix on B2: computer sound + your voice; Discord (B1) keeps voice only
                _vm.Script($"Strip[{vin}].B2=1;Strip[{vin}].B1=0;{S("B2")}=1;");
                StatusText.Text = "SHADOWPLAY: МИКРОФОН = VOICEMEETER OUT B2, СИСТЕМНЫЕ ЗВУКИ = 0%";
            }
            else
            {
                _vm.Script($"Strip[{vin}].B2=0;");
                StatusText.Text = "SHADOWPLAY: МИКРОФОН = VOICEMEETER OUT B1, СИСТЕМНЫЕ ЗВУКИ = 100%";
            }
        };
    }

    private void UpdateExcludeButton() =>
        ExcludeBtn.Text = "НЕ ГЛУШИТЬ: " + (_settings.DuckExclude.Count == 0 ? "—" : _settings.DuckExclude.Count.ToString());

    private void ShowExcludeMenu()
    {
        var menu = new ContextMenu { PlacementTarget = ExcludeBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.Items.Add(new MenuItem { Header = "Отметь программы, которые НЕ надо приглушать:", IsEnabled = false });
        menu.Items.Add(new Separator());

        var names = Audio.AppDucker.AppsWithSound()
            .Concat(_settings.DuckExclude)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Сейчас ни одна программа не играет звук — включи её и открой меню снова", IsEnabled = false });

        foreach (var n in names)
        {
            var name = n;
            bool Has() => _settings.DuckExclude.Contains(name, StringComparer.OrdinalIgnoreCase);
            var mi = new MenuItem { Header = (Has() ? "✓  " : "      ") + name, StaysOpenOnClick = true };
            mi.Click += (_, _) =>
            {
                _ducker?.Restore(); // never change the list while something is held down
                if (Has()) _settings.DuckExclude.RemoveAll(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
                else _settings.DuckExclude.Add(name);
                _settings.Save();
                mi.Header = (Has() ? "✓  " : "      ") + name;
                UpdateExcludeButton();
            };
            menu.Items.Add(mi);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Discord не приглушается никогда. Сними все галочки — вернётся обычный режим.", IsEnabled = false });
        menu.IsOpen = true;
    }

    private void DuckTick()
    {
        if (_ducker == null) return;
        bool friendsOn = _settings.DuckFriends && _vm.Type != VmType.Standard;
        if (!_vm.IsConnected || (!_settings.DuckEnabled && !friendsOn))
        {
            if (_ducker.Active) _ducker.Restore();
            DuckState.Text = "ВЫКЛЮЧЕНО";
            DuckState.Foreground = P5.Grey;
            return;
        }

        var targets = new System.Collections.Generic.List<int>();
        int hw = _vm.HardwareStrips;
        if (_settings.DuckMain || friendsOn) targets.Add(hw);
        // friends can't duck themselves: with "under friends" on, AUX is never a target
        if (_settings.DuckEnabled && _settings.DuckAux && !friendsOn && _vm.Type != VmType.Standard) targets.Add(hw + 1);

        // with exceptions chosen we duck app by app (Windows mixer) instead of whole Voicemeeter inputs
        bool perApp = _settings.DuckExclude.Count > 0;
        if (perApp) targets.Clear();
        var wantApps = perApp ? _appDucker : null;
        if (!ReferenceEquals(_ducker.Apps, wantApps))
        {
            _ducker.Restore();
            _ducker.Apps = wantApps;
        }
        _appDucker.Exclude = _settings.DuckExclude;

        // post-mute level: a muted mic never ducks the game
        var (l, r) = _vm.StripChannels(_strip, 2);
        var micDb = P5.ToDb(Math.Max(l, r));
        bool voice = _settings.DuckEnabled && micDb > _settings.DuckThreshold;
        _ducker.Tick(voice || (friendsOn && _friendsTalking), targets, _settings.DuckAmount);
        if (!IsVisible || _tick % 6 != 0) return; // the rest only updates the status text — 5 times a second is plenty

        // is anything actually playing through the ducked inputs? (pre-fader, so ducking itself doesn't fool us)
        double gameDb = -90;
        foreach (var t in targets)
        {
            var (gl, gr) = _vm.StripChannels(t, 0);
            gameDb = Math.Max(gameDb, P5.ToDb(Math.Max(gl, gr)));
        }
        if (gameDb > -70) _lastGameSound = DateTime.Now;
        bool noGame = !perApp && (DateTime.Now - _lastGameSound).TotalSeconds > 3;

        if (targets.Count == 0 && !perApp)
        {
            DuckState.Text = "ВЫБЕРИ, ЧТО ПРИГЛУШАТЬ";
            DuckState.Foreground = P5.Grey;
        }
        else if (_ducker.Active)
        {
            DuckState.Text = $"▼ ИГРА {_ducker.Offset:0} dB";
            DuckState.Foreground = P5.Red;
        }
        else if (noGame)
        {
            DuckState.Text = "⚠ ЗВУК НЕ ИДЁТ ЧЕРЕЗ VOICEMEETER";
            DuckState.Foreground = P5.Red;
            DuckState.ToolTip = "На выбранных входах тишина: приглушать нечего. " +
                                "Сделай «Voicemeeter Input» устройством воспроизведения по умолчанию в Windows " +
                                "(или выбери его как выход в самой игре).";
        }
        else
        {
            DuckState.Text = !_settings.DuckEnabled ? "ЖДУ ДРУЗЕЙ"
                : micDb > -90 ? $"ЖДУ ГОЛОС  ({micDb:0} / {_settings.DuckThreshold:0} dB)" : "ЖДУ ГОЛОС";
            DuckState.Foreground = P5.White;
            DuckState.ToolTip = "Первое число — громкость микрофона сейчас, второе — порог. Говоришь, а число ниже порога? Опусти порог.";
        }
    }

    // ───────────────────────── auto-update ─────────────────────────

    private static string VersionLabel
    {
        get { var c = Updater.Current; return $"v{c.Major}.{c.Minor}.{Math.Max(c.Build, 0)}"; }
    }

    private DateTime _lastUpdateCheck = DateTime.MinValue;
    private bool _justUpdated = Array.IndexOf(Environment.GetCommandLineArgs(), "--updated") >= 0;

    private async System.Threading.Tasks.Task CheckForUpdates(bool manual)
    {
        if (_updater.Ready)
        {
            if (manual) { UpdateBtn.Visibility = Visibility.Visible; Audio.Sfx.Play("confirm"); }
            return;
        }
        if (_updating) return;
        _updating = true;
        _lastUpdateCheck = DateTime.Now;
        if (manual) VersionText.Text = $"{VersionLabel} • ПРОВЕРЯЮ...";
        try
        {
            var progress = new Progress<int>(p =>
            {
                UpdateBtn.Visibility = Visibility.Visible;
                UpdateBtn.IsChecked = false;
                UpdateBtn.Text = $"КАЧАЮ ОБНОВЛЕНИЕ {p}%";
            });

            if (await _updater.CheckAndDownloadAsync(progress))
            {
                var v = _updater.Latest;
                var label = $"v{v?.Major}.{v?.Minor}.{Math.Max(v?.Build ?? 0, 0)}";
                UpdateBtn.Text = $"ОБНОВИТЬ ДО {label}";
                UpdateBtn.IsChecked = true;
                UpdateBtn.Visibility = Visibility.Visible;
                UpdateBtn.ToolTip = _updater.Notes == null
                    ? "Вышла новая версия — нажми, чтобы обновиться и перезапуститься"
                    : $"Что нового в {label}:\n\n{_updater.Notes}\n\nНажми, чтобы обновиться и перезапуститься.";
                if (!IsVisible)
                {
                    var first = _updater.Notes?.Split('\n')[0];
                    _tray?.ShowBalloonTip(3000, $"Steal Your Voice {label}",
                        (string.IsNullOrEmpty(first) ? "" : first + "\n") + "Скачано обновление — открой окно и нажми «Обновить».",
                        System.Windows.Forms.ToolTipIcon.Info);
                }
            }
            else
            {
                UpdateBtn.Visibility = Visibility.Collapsed;
                // first check after an update: show what changed in this version, once
                if (_justUpdated && _updater.Latest is { } l && l.Major == Updater.Current.Major && l.Minor == Updater.Current.Minor
                    && Math.Max(l.Build, 0) == Math.Max(Updater.Current.Build, 0) && _updater.Notes != null)
                {
                    _justUpdated = false;
                    ShowInfo("ЧТО НОВОГО", $"ОБНОВЛЕНО ДО {VersionLabel}", "Вот что поменялось:", _updater.Notes.Replace("\n", "\n\n"));
                }
                if (manual)
                {
                    VersionText.Text = _updater.Latest == null
                        ? $"{VersionLabel} • НЕ УДАЛОСЬ ПРОВЕРИТЬ (НЕТ СЕТИ?)"
                        : $"{VersionLabel} • ЭТО ПОСЛЕДНЯЯ ВЕРСИЯ";
                    var reset = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                    reset.Tick += (_, _) => { reset.Stop(); VersionText.Text = VersionLabel; };
                    reset.Start();
                }
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private void ApplyUpdate()
    {
        if (!_updater.Ready) { UpdateBtn.IsChecked = false; return; }
        UpdateBtn.IsChecked = true;
        UpdateBtn.Text = "ПЕРЕЗАПУСК...";
        if (_updater.ApplyAndRestart())
        {
            ExitApp();
            return;
        }

        UpdateBtn.Text = "НЕ ВЫШЛО — ОТКРОЙ РЕЛИЗ";
        try
        {
            if (_updater.ReleaseUrl != null)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_updater.ReleaseUrl) { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    // ───────────────────────── tray ─────────────────────────

    private void SetupTray()
    {
        System.Drawing.Icon? icon = null;
        try
        {
            var path = Environment.ProcessPath;
            if (path != null) icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
        }
        catch { /* ignore */ }

        var version = $"v{Updater.Current.Major}.{Updater.Current.Minor}.{Math.Max(Updater.Current.Build, 0)}";
        var menu = _trayMenu = new TrayMenu();
        menu.Add(TrayItemKind.Header, "STEAL YOUR VOICE").Tail = version;
        menu.Add(TrayItemKind.Action, "ОТКРЫТЬ ПАНЕЛЬ", ShowFromTray);
        menu.Add(TrayItemKind.Section, "ГОЛОС");
        _trayMute = menu.Add(TrayItemKind.Switch, "МИКРОФОН", ToggleMute);
        _trayPtt = menu.Add(TrayItemKind.Switch, "НАЖМИ И ГОВОРИ", TogglePttMode);
        _trayRec = menu.Add(TrayItemKind.Switch, "ЗАПИСЬ РАЗГОВОРА", ToggleRecording);
        menu.Add(TrayItemKind.Section, "ПРОГРАММА");
        menu.Add(TrayItemKind.Action, "ОТКРЫТЬ VOICEMEETER", () => _vm.Script("Command.Show=1;"));
        menu.Add(TrayItemKind.Action, "ПАПКА СО СВОИМИ ЗВУКАМИ", () =>
        {
            try
            {
                System.IO.Directory.CreateDirectory(Audio.Sfx.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Audio.Sfx.Folder) { UseShellExecute = true });
            }
            catch { /* ignore */ }
        });
        menu.Add(TrayItemKind.Action, "ПЕРЕЗАГРУЗИТЬ ЗВУКИ", () => { Audio.Sfx.Load(); Audio.Sfx.Play("confirm"); });
        menu.Add(TrayItemKind.Action, "ПРОВЕРИТЬ ОБНОВЛЕНИЯ", async () => { ShowFromTray(); await CheckForUpdates(true); });
        menu.Add(TrayItemKind.Exit, "ВЫХОД", ExitApp);

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon ?? System.Drawing.SystemIcons.Application,
            Text = "Steal Your Voice " + version,
            Visible = true
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left) ShowFromTray();
            else if (e.Button == System.Windows.Forms.MouseButtons.Right)
            {
                RefreshTrayMenu();
                _trayMenu?.OpenAtMouse();
            }
        };
    }

    /// <summary>Switches in the tray menu show what is on right now.</summary>
    private void RefreshTrayMenu()
    {
        if (_trayMute == null || _trayPtt == null || _trayRec == null) return;
        _trayMute.IsEnabled = _vm.IsConnected;
        _trayMute.On = !MuteT.IsChecked;
        _trayPtt.IsEnabled = _settings.PttVk != 0;
        _trayPtt.On = PttActive;
        _trayPtt.Tail = _settings.PttVk == 0 ? "НЕТ КЛАВИШИ" : PttKeyName(_settings.PttVk);
        _trayRec.IsEnabled = !_recSaving && (_vm.IsConnected || _rec != null);
        _trayRec.On = _rec != null;
        _trayRec.Tail = _recSaving ? "СОХРАНЯЮ" : _rec != null ? $"{_rec.Length:h\\:mm\\:ss}" : "";
    }

    private void ToggleMute()
    {
        if (!_vm.IsConnected) return;
        var muted = _vm.Get(S("Mute")) >= 0.5f;
        _vm.Set(S("Mute"), muted ? 0 : 1);
        MuteT.IsChecked = !muted;
        UpdateTrayMute();
        Audio.Sfx.Play(muted ? "confirm" : "cancel");
        if (IsVisible) Shake();
        if (_settings.ShowToast)
        {
            _toast ??= new MicToast();
            _toast.Flash(!muted);
        }
    }

    private void UpdateTrayMute()
    {
        UpdateSpeakers(); // your own row shows the crossed-out mic
        RefreshTrayMenu();
    }

    private void HideToTray()
    {
        Hide();
        // in the tray nothing needs the window's memory: give it back to Windows
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle);
            }
            catch { /* ignore */ }
        }), DispatcherPriority.ApplicationIdle);
        if (_balloonShown) return;
        _balloonShown = true;
        _tray?.ShowBalloonTip(4000, "Steal Your Voice", "Я в трее и продолжаю работать. Клик по иконке — вернуть окно, правая кнопка → ВЫХОД — закрыть совсем.",
            System.Windows.Forms.ToolTipIcon.None);
    }

    private void ShowFromTray()
    {
        bool wasHidden = !IsVisible && IsLoaded; // first show plays the intro via Loaded
        Show();
        WindowState = WindowState.Normal;
        Activate();
        FitPanel(true);
        if (wasHidden) PlayEntrance();
        if ((DateTime.Now - _lastUpdateCheck).TotalMinutes > 2) _ = CheckForUpdates(false);
    }

    private void ExitApp()
    {
        _exiting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _exiting) return;
        // Alt+F4 or «close» on the taskbar: same as the cross. Hide after WPF is done with this close.
        e.Cancel = true;
        Dispatcher.BeginInvoke(new Action(HideToTray));
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _ducker?.Restore();
        // the gate can't run without us — never leave Discord (with voices) flowing into the recording
        if (_settings.StreamsNoVoices && _vm.IsConnected && _vm.Type != VmType.Standard)
            _vm.Set($"Strip[{_vm.HardwareStrips + 1}].B2", 0);
        if (_hwnd != IntPtr.Zero) UnregisterHotKey(_hwnd, HotkeyId);
        // push-to-talk lives in this program: don't leave the mic muted in Voicemeeter after we're gone
        if (PttActive) { _pttTimer?.Stop(); SetPttMute(false); }
        StopListen();
        StopRecording(exiting: true);
        StopAway();
        StopFriendsGrab();
        _settings.Flush();
        _toast?.Close();
        _micWatcher?.Dispose();
        _fx.Dispose();
        _link?.Dispose();
        _audioWatch?.Dispose();
        _warnToast?.Close();
        ReleaseVolumeKeys();
        _volToast?.Close();
        _overlay?.Close();
        _dc?.Dispose();
        _speakers?.Close();
        foreach (var d in _detached.Values) d.Close();
        _mouseHook?.Dispose();
        _joinToast?.Close();
        _presetToast?.Close();
        if (_trayMenu != null) _trayMenu.IsOpen = false;
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _vm.Dispose();
        base.OnClosed(e);
        if (_exiting) Application.Current.Shutdown();
    }
}
