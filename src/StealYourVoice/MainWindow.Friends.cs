using System;
using System.IO;
using StealYourVoice.Audio;

namespace StealYourVoice;

/// <summary>
/// «Записать друзей»: the last 10 seconds of what Discord plays into «Voicemeeter AUX Input» are kept in memory,
/// and a button or global key saves them as a new soundboard sound. Nothing touches the disk before that.
/// </summary>
public partial class MainWindow
{
    private const int FriendsGrabHotkeyId = 0x53FE;
    private const double FriendsSeconds = 10;
    private LoopRing? _friendsRing;
    private DateTime _friendsRetry = DateTime.MinValue;

    private static string FriendsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StealYourVoice", "friends");

    private static bool IsAuxInput(string device)
    {
        var d = device.ToLowerInvariant();
        return d.Contains("voicemeeter") && d.Contains("aux input");
    }

    private void InitFriendsGrab()
    {
        BoardGrabBtn.Click += _ => GrabFriends();
        BoardGrabKeyBtn.Click += _ => StartSlotCapture(-3);
        UpdateGrabKeyBtn();
    }

    private void UpdateGrabKeyBtn() =>
        BoardGrabKeyBtn.Text = _settings.FriendsGrabVk == 0
            ? "ЗАПИСЬ ДРУЗЕЙ НА КЛАВИШЕ: НЕТ"
            : $"ЗАПИСЬ ДРУЗЕЙ НА КЛАВИШЕ: {KeyName(_settings.FriendsGrabVk, _settings.FriendsGrabMods)}";

    /// <summary>~once a second: keep the in-memory buffer running (Voicemeeter restarted, device came back…).</summary>
    private void FriendsTick()
    {
        bool want = _vm.IsConnected && _vm.Type != Voicemeeter.VmType.Standard;
        if (!want)
        {
            _friendsRing?.Dispose();
            _friendsRing = null;
            return;
        }
        if (_friendsRing is { Stopped: false }) return;
        if (DateTime.Now < _friendsRetry) return;
        _friendsRetry = DateTime.Now.AddSeconds(15);
        _friendsRing?.Dispose();
        _friendsRing = LoopRing.Open(IsAuxInput, FriendsSeconds);
        if (_friendsRing != null) Log.Info($"запись друзей: слушаю «{_friendsRing.DeviceName}»");
    }

    private void GrabFriends()
    {
        if (_friendsRing == null)
        {
            Fail("НЕТ «VOICEMEETER AUX INPUT»", _vm.Type == Voicemeeter.VmType.Standard
                ? "ЗАПИСЬ ДРУЗЕЙ: В VOICEMEETER STANDARD НЕТ ВХОДА AUX — НУЖЕН BANANA ИЛИ POTATO"
                : "ЗАПИСЬ ДРУЗЕЙ: НЕ НАШЁЛ УСТРОЙСТВО «VOICEMEETER AUX INPUT» — ПРОВЕРЬ, ЧТО ОНО ВКЛЮЧЕНО В WINDOWS");
            return;
        }
        if (_settings.Sounds.Count >= MaxSounds)
        {
            Fail("САУНДБОРД ПОЛОН", $"В САУНДБОРДЕ УЖЕ {MaxSounds} ЗВУКОВ — УДАЛИ ЛИШНИЙ, ЧТОБЫ ЗАПИСАТЬ ДРУЗЕЙ");
            return;
        }

        var data = _friendsRing.Snapshot();
        if (data.Length < _friendsRing.SampleRate / 5) // under 0.1 s of sound
        {
            Fail("ДРУЗЬЯ МОЛЧАЛИ", "ЗА ПОСЛЕДНИЕ 10 СЕКУНД В DISCORD БЫЛА ТИШИНА" +
                 (_dcOutputName != null && !IsAuxInput(_dcOutputName) ? $" — DISCORD ИГРАЕТ В «{_dcOutputName.ToUpperInvariant()}», А НЕ В AUX" : ""));
            return;
        }

        var now = DateTime.Now;
        var name = $"Друзья {now:HH:mm:ss}";
        var path = Path.Combine(FriendsDir, $"friends-{now:yyyyMMdd-HHmmss}.wav");
        try
        {
            Directory.CreateDirectory(FriendsDir);
            LoopRing.Save(path, data, _friendsRing.SampleRate);
        }
        catch (Exception ex)
        {
            Log.Error("запись друзей: не удалось сохранить", ex);
            Fail("НЕ УДАЛОСЬ СОХРАНИТЬ", "ЗАПИСЬ ДРУЗЕЙ: НЕ УДАЛОСЬ СОХРАНИТЬ ФАЙЛ — ПОДРОБНОСТИ В ЖУРНАЛЕ");
            return;
        }

        _settings.Sounds.Add(new SoundSlot { Name = name, Path = path });
        _settings.Save();
        BuildBoard();
        RegisterSoundHotkeys();
        double secs = data.Length / 2.0 / _friendsRing.SampleRate;
        ShowPresetBanner("ДРУЗЬЯ ЗАПИСАНЫ", $"{name.ToUpperInvariant()} • {secs:0.#} С");
        StatusText.Text = $"«{name.ToUpperInvariant()}» ДОБАВЛЕН В САУНДБОРД ({secs:0.#} С). ПКМ ПО НЕМУ — НАЗНАЧИТЬ КЛАВИШУ";
        Log.Info($"запись друзей: сохранено {secs:0.#} с в {path}");

        void Fail(string banner, string status)
        {
            ShowPresetBanner("ЗАПИСЬ ДРУЗЕЙ", banner, true);
            StatusText.Text = status;
        }
    }

    private void StopFriendsGrab()
    {
        _friendsRing?.Dispose();
        _friendsRing = null;
    }
}
