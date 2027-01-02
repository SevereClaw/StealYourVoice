using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace StealYourVoice;

public sealed class UserPreset
{
    public string Name { get; set; } = "";
    public float Gain { get; set; }
    public float Gate { get; set; }
    public float Comp { get; set; }
    public float Tone { get; set; }   // Strip Color_x
    public bool Mono { get; set; }
    public bool A1 { get; set; }
    public bool B1 { get; set; } = true;
    public float OutGain { get; set; } // Bus B1 gain

    /// <summary>Microphone device that was selected when the preset was saved (empty = don't touch the device).</summary>
    public string DeviceName { get; set; } = "";
    public string DeviceKind { get; set; } = ""; // wdm / mme / ks

    /// <summary>When this preset was last switched on (picks between several presets of the same mic).</summary>
    public DateTime LastUsed { get; set; }

    /// <summary>Process name (without .exe) that auto-applies this preset while it runs.</summary>
    public string? Process { get; set; }

    /// <summary>Mic mode this preset switches to: "ptt" = push-to-talk, "open" = always on, null = leave as it is.</summary>
    public string? MicMode { get; set; }

    /// <summary>AI noise removal on / off and its strength (null = preset saved before 0.47, don't touch).</summary>
    public bool? Denoise { get; set; }
    public float? DenoiseMix { get; set; }
}

public sealed class SpeakerLayoutPreset
{
    public string Name { get; set; } = "";
    public string Layout { get; set; } = "list";
    public int Corner { get; set; } = 1;
    public double? X { get; set; }
    public double? Y { get; set; }
    public double Scale { get; set; } = 1;
    public Dictionary<string, double[]> Positions { get; set; } = new();
    /// <summary>Who is docked into which zone (left / right / top / bottom) and in what order.</summary>
    public Dictionary<string, string> Docks { get; set; } = new();
    public List<string> DockOrder { get; set; } = new();
}

/// <summary>A voice-changer set the user saved from the sliders.</summary>
public sealed class VoiceSet
{
    public string Name { get; set; } = "";
    public float Pitch { get; set; }
    /// <summary>null — набор сохранён до 0.53, когда тембр ехал вместе с высотой: значит, он равен высоте.</summary>
    public float? Timbre { get; set; }
    public float Whisper { get; set; }
    public float Robot { get; set; }
    public float Radio { get; set; }
    public float Echo { get; set; }
    public float Cave { get; set; }
}

/// <summary>Global key that switches to a voice (built-in or the user's own), by the voice's name.</summary>
public sealed class VoiceKey
{
    public string Name { get; set; } = "";
    public int Vk { get; set; }
    public int Mods { get; set; }
}

public sealed class SoundSlot
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public int HotkeyVk { get; set; }
    public int HotkeyMods { get; set; }
}

public sealed class Settings
{
    public int Strip { get; set; }

    /// <summary>Virtual-key code of the mute hotkey (0 = none). Default: Pause.</summary>
    public int HotkeyVk { get; set; } = 0x13;

    /// <summary>MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8.</summary>
    public int HotkeyMods { get; set; }

    public bool ShowToast { get; set; } = true;
    public bool SoundsEnabled { get; set; } = true;

    /// <summary>Last open tab of the main window.</summary>
    public int Tab { get; set; }
    /// <summary>Size of the main window, 1 = 100 % (it gets smaller by itself on a low screen).</summary>
    public double PanelSize { get; set; } = 1;
    /// <summary>Build check: never touch the settings file.</summary>
    internal static bool ReadOnly;

    /// <summary>Switching to / plugging in a mic turns on the preset that was saved with it.</summary>
    public bool MicPresetAuto { get; set; } = true;

    /// <summary>Start talking into another mic that has a preset → switch the input (and the preset) to it.</summary>
    public bool FollowVoice { get; set; }

    /// <summary>Monitor for pop-up notifications: 0 = main, 1… = other monitors left to right.</summary>
    public int NotifyScreen { get; set; }

    /// <summary>Warn when two microphones are heard in Discord / the recording at the same time.</summary>
    public bool TwoMicWarn { get; set; } = true;
    /// <summary>Push-to-talk key (virtual key; 4/5/6 = middle / 4th / 5th mouse button). 0 = off.</summary>
    public int PttVk { get; set; }
    /// <summary>Push-to-talk switched on (the key stays remembered while it's off).</summary>
    public bool PttOn { get; set; } = true;
    /// <summary>Quiet radio click in your own headphones when push-to-talk opens and closes the mic.</summary>
    public bool PttClick { get; set; } = true;
    /// <summary>The newcomer tour was finished or skipped once.</summary>
    public bool TourDone { get; set; }
    /// <summary>Win + the keyboard volume knob turns the program playing right now (not everything).</summary>
    public bool GameKnob { get; set; } = true;
    /// <summary>Push-to-talk: how long the key must be held before the mic opens (ms). A shorter tap does nothing.</summary>
    public int PttOnDelayMs { get; set; }
    /// <summary>Push-to-talk: how long the mic stays open after the key is let go (ms), so the last word isn't cut.</summary>
    public int PttOffDelayMs { get; set; } = 250;
    /// <summary>Switch the mic off while Windows is locked (Win+L).</summary>
    public bool AwayOnLock { get; set; } = true;
    /// <summary>Minutes without mouse, keyboard and voice before the mic switches off. 0 = don't watch.</summary>
    public int AwayIdleMin { get; set; } = 10;
    /// <summary>«Защита ушей»: limiter ceiling on the Discord input (AUX) in dB. 0 = off.</summary>
    public int EarGuardDb { get; set; }
    /// <summary>What Voicemeeter's AUX limit was before we set ours (given back when switched off).</summary>
    public float? EarGuardPrev { get; set; }
    /// <summary>Global hotkey that switches between push-to-talk and an always-open mic. 0 = none.</summary>
    public int PttToggleVk { get; set; }
    public int PttToggleMods { get; set; }
    /// <summary>Warn over the game when the mic clips (hardware input overload).</summary>
    public bool ClipWarn { get; set; } = true;

    /// <summary>RNNoise on the mic: removes keyboard, fans, hum.</summary>
    public bool Denoise { get; set; }
    /// <summary>How much of the cleaned voice goes out, 0..1 (the rest is the original): below 1 sounds more natural.</summary>
    public float DenoiseMix { get; set; } = 1f;

    /// <summary>What to give back when the programs with presets close, and which of them was active: survives
    /// closing the panel (or a crash) in the middle of a game.</summary>
    public UserPreset? BeforeGame { get; set; }
    public string? BeforeGameProcess { get; set; }

    /// <summary>Шумодав (gate) и тембр выключены переключателем на подписи; значение ползунка запомнено на потом.</summary>
    public bool GateOff { get; set; }
    public float GateKeep { get; set; } = 3f;
    public bool ToneOff { get; set; }
    public float ToneKeep { get; set; }

    // voice changer
    public bool FxOn { get; set; }
    public string FxVoice { get; set; } = "ДЕМОН";
    public float FxPitch { get; set; } = -7;
    /// <summary>null — настройки до 0.53, см. VoiceSet.Timbre.</summary>
    public float? FxTimbre { get; set; }
    public float FxWhisper { get; set; }
    public float FxRobot { get; set; }
    public float FxRadio { get; set; } = 0.15f;
    public float FxEcho { get; set; }
    public float FxCave { get; set; } = 0.3f;
    public int FxHotkeyVk { get; set; }
    public List<VoiceSet> FxSets { get; set; } = new();
    public List<VoiceKey> FxKeys { get; set; } = new();

    // soundboard
    public List<SoundSlot> Sounds { get; set; } = new();
    public float SoundToFriends { get; set; } = 0.8f;
    public float SoundToMe { get; set; } = 0.6f;
    public int SoundStopVk { get; set; }
    /// <summary>Global hotkey: save the last seconds of Discord (friends) as a soundboard sound. 0 = none.</summary>
    public int FriendsGrabVk { get; set; }
    public int FriendsGrabMods { get; set; }
    public int SoundStopMods { get; set; }
    public int FxHotkeyMods { get; set; }

    /// <summary>
    /// A virtual bus (B2 on Banana, B3 on Potato) carries only Discord, so CyberCall can subtitle friends
    /// while recorders never see that bus.
    /// </summary>
    public bool CaptionsBus { get; set; }

    /// <summary>
    /// Record Discord (streams) through B2, but cut it out of B2 while a friend is talking —
    /// the recording keeps game + streams + you, without friends' voices.
    /// </summary>
    public bool StreamsNoVoices { get; set; }

    /// <summary>
    /// MidnightClips takes the mic from a Voicemeeter bus and records programs by itself: keep only your voice
    /// on that bus. null = not decided yet (switched on automatically once MidnightClips is found listening to a bus).
    /// </summary>
    public bool? MidnightClips { get; set; }

    /// <summary>Keyboard volume keys drive the Voicemeeter headphones bus (A1) while Voicemeeter is the default device.</summary>
    public bool VolumeKeys { get; set; } = true;

    // auto-ducking
    public bool DuckEnabled { get; set; }
    public bool DuckMain { get; set; } = true;  // "Voicemeeter Input" virtual strip
    public bool DuckAux { get; set; }           // "Voicemeeter AUX" virtual strip
    public double DuckAmount { get; set; } = -12;
    public double DuckThreshold { get; set; } = -40;
    /// <summary>Programs that must NOT be ducked. Non-empty = duck app by app instead of whole Voicemeeter inputs.</summary>
    public List<string> DuckExclude { get; set; } = new();
    public bool DuckFriends { get; set; }       // duck the game while Discord (AUX) is talking

    /// <summary>Corner mic indicator: 0 = off, 1..4 = TL, TR, BL, BR.</summary>
    public int OverlayCorner { get; set; }
    public double OverlayScale { get; set; } = 1.0;

    /// <summary>Free position of the mic indicator (set by Shift+drag); null = snapped to OverlayCorner.</summary>
    public double? OverlayX { get; set; }
    public double? OverlayY { get; set; }

    public List<UserPreset> Presets { get; set; } = new();

    // Discord per-friend volume (secret and tokens are DPAPI-encrypted)
    public string DiscordClientId { get; set; } = "";
    public string DiscordSecretEnc { get; set; } = "";
    public string DiscordAccessEnc { get; set; } = "";
    public string DiscordRefreshEnc { get; set; } = "";
    public DateTime DiscordTokenExpires { get; set; }
    public Dictionary<string, int> FriendVolumes { get; set; } = new();

    /// <summary>"Who is talking" overlay: 0 = off, 1..4 = TL, TR, BL, BR.</summary>
    public int SpeakersCorner { get; set; }
    public bool SpeakersOnlyTalking { get; set; }
    public bool SpeakersAvatarsOnly { get; set; }
    public bool SpeakersShowSelf { get; set; } = true;
    public bool JoinLeaveToasts { get; set; } = true;
    public bool SpeakersLoudness { get; set; } = true;
    public double SpeakersSilentOpacity { get; set; } = 0.3;
    public double SpeakersScale { get; set; } = 1.0;

    /// <summary>Free position of the list (set by Shift+drag); null = snapped to SpeakersCorner.</summary>
    public double? SpeakersX { get; set; }
    public double? SpeakersY { get; set; }

    /// <summary>People pulled out of the list and parked on their own: user id → [x, y].</summary>
    public Dictionary<string, double[]> SpeakerPositions { get; set; } = new();
    /// <summary>Ctrl + drag a person into a zone: id → left / right / top / bottom, lined up in DockOrder.</summary>
    public Dictionary<string, string> SpeakerDocks { get; set; } = new();
    public List<string> SpeakerDockOrder { get; set; } = new();

    /// <summary>How people are laid out: list | row-top | row-bottom | edges | stairs.</summary>
    public string SpeakersLayout { get; set; } = "list";

    /// <summary>Your own saved arrangements.</summary>
    public List<SpeakerLayoutPreset> SpeakerLayouts { get; set; } = new();

    /// <summary>People in the call (you included) → arrangement to switch to: a built-in key, or "my:" + saved name.</summary>
    public Dictionary<int, string> LayoutByCount { get; set; } = new();

    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StealYourVoice");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static readonly string BackupPath = Path.Combine(Dir, "settings.bak.json");
    private static string TempPath => FilePath + ".tmp";

    /// <summary>What happened while loading, for the user: null when settings.json was fine.</summary>
    public static string? LoadProblem { get; private set; }

    /// <summary>No settings were found at start: a brand-new user (the tour starts by itself).</summary>
    public static bool IsNew { get; private set; }

    public static Settings Load()
    {
        bool hadMain = File.Exists(FilePath);
        if (hadMain)
        {
            var s = TryRead(FilePath, out var err);
            if (s != null) return s;

            // settings.json is broken (power cut or crash mid-write): keep a copy, then fall back to the backup
            Log.Error("settings.json не читается", err);
            var keep = Path.Combine(Dir, $"settings.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try { File.Copy(FilePath, keep, true); } catch { /* ignore */ }

            var b = File.Exists(BackupPath) ? TryRead(BackupPath, out var berr) : null;
            if (b != null)
            {
                LoadProblem = "Файл настроек был повреждён — восстановил последнюю рабочую копию.";
                Log.Warn($"настройки восстановлены из settings.bak.json, битый файл сохранён как {Path.GetFileName(keep)}");
                return b;
            }
            LoadProblem = $"Файл настроек повреждён, а копии нет — начал с чистых настроек. Старый файл сохранён: {Path.GetFileName(keep)}.";
            Log.Warn("резервной копии нет или она тоже битая — чистые настройки");
            return new Settings();
        }

        // no settings.json: maybe the app died between writing the temp file and swapping it in
        foreach (var p in new[] { TempPath, BackupPath })
        {
            if (!File.Exists(p)) continue;
            var s = TryRead(p, out _);
            if (s != null)
            {
                Log.Warn($"settings.json нет, настройки взяты из {Path.GetFileName(p)}");
                return s;
            }
        }

        // migrate from v0.1 strip.txt
        IsNew = true;
        var fresh = new Settings();
        try
        {
            var old = Path.Combine(Dir, "strip.txt");
            if (File.Exists(old) && int.TryParse(File.ReadAllText(old).Trim(), out var strip)) fresh.Strip = strip;
        }
        catch { /* ignore */ }
        return fresh;
    }

    private static Settings? TryRead(string path, out Exception? error)
    {
        error = null;
        try
        {
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) { error = new InvalidDataException("пустой файл"); return null; }
            return JsonSerializer.Deserialize<Settings>(text);
        }
        catch (Exception ex)
        {
            error = ex;
            return null;
        }
    }

    private static System.Windows.Threading.DispatcherTimer? _saveTimer;
    private static Settings? _pending;

    /// <summary>Queue a save: a burst of changes (dragging a slider, rolling the wheel) becomes one write.</summary>
    public void Save()
    {
        _pending = this;
        try
        {
            if (_saveTimer == null)
            {
                _saveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                _saveTimer.Tick += (_, _) => { _saveTimer!.Stop(); _pending?.Flush(); };
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }
        catch { Flush(); }
    }

    /// <summary>Write to disk right now (called on exit).</summary>
    public void Flush()
    {
        _pending = null;
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Dir);

            // write the whole file next to the real one and flush it to disk first,
            // so a power cut can only ever leave the old settings.json or the new one, never half of it
            var json = JsonSerializer.Serialize(this, Json);
            using (var fs = new FileStream(TempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
            {
                w.Write(json);
                w.Flush();
                fs.Flush(true);
            }

            if (File.Exists(FilePath))
            {
                // the previous settings.json becomes settings.bak.json in the same step
                try { File.Replace(TempPath, FilePath, BackupPath, true); }
                catch (Exception)
                {
                    File.Copy(FilePath, BackupPath, true);
                    File.Move(TempPath, FilePath, true);
                }
            }
            else File.Move(TempPath, FilePath, true);
        }
        catch (Exception ex) { Log.Error("не удалось сохранить настройки", ex); }
    }
}
