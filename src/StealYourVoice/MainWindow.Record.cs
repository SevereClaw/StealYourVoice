using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Controls;
using StealYourVoice.Audio;

namespace StealYourVoice;

/// <summary>
/// «Запись разговора»: one button records the whole evening — you as friends hear you (B1) plus your friends
/// (Discord in «Voicemeeter AUX Input») — into Music\Steal Your Voice\&lt;date&gt;\Разговор HH-mm-ss.mp3.
/// </summary>
public partial class MainWindow
{
    private TalkRecorder? _rec;
    private bool _recSaving;
    private DateTime _recDiskCheck = DateTime.MinValue;
    private System.Windows.Forms.ToolStripMenuItem? _trayRec;

    private static string RecordsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Steal Your Voice");

    private void InitRecord()
    {
        RecBtn.Click += _ => ToggleRecording();
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Открыть папку с записями" };
        open.Click += (_, _) => OpenRecordsFolder();
        menu.Items.Add(open);
        RecBtn.ContextMenu = menu;
        UpdateRecBtn();
    }

    private static void OpenRecordsFolder()
    {
        try
        {
            Directory.CreateDirectory(RecordsDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(RecordsDir) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("не удалось открыть папку с записями", ex); }
    }

    private void ToggleRecording()
    {
        if (_recSaving) return;
        if (_rec != null) { StopRecording(); return; }

        if (!_vm.IsConnected) { StatusText.Text = "НЕТ СВЯЗИ С VOICEMEETER"; return; }
        try
        {
            Directory.CreateDirectory(RecordsDir);
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(RecordsDir))!).AvailableFreeSpace;
            if (free < 1L << 30)
            {
                StatusText.Text = "ЗАПИСЬ РАЗГОВОРА: НА ДИСКЕ МЕНЬШЕ 1 ГБ — ОСВОБОДИ МЕСТО";
                return;
            }
        }
        catch { /* can't tell: try anyway */ }

        var now = DateTime.Now;
        var wav = Path.Combine(RecordsDir, now.ToString("yyyy-MM-dd"), $"Разговор {now:HH-mm-ss}.wav");
        _rec = TalkRecorder.Start(wav, name => BusOfDevice(name) == "B1", IsAuxInput, out var err);
        if (_rec == null)
        {
            Log.Warn("запись разговора: " + err);
            ShowPresetBanner("ЗАПИСЬ РАЗГОВОРА", "НЕ ПОЛУЧИЛОСЬ НАЧАТЬ", true);
            StatusText.Text = $"ЗАПИСЬ РАЗГОВОРА: {err.ToUpperInvariant()} — ПРОВЕРЬ, ЧТО «VOICEMEETER OUT B1» ВКЛЮЧЁН В WINDOWS (ЗВУК → ЗАПИСЬ)";
            return;
        }

        Audio.Sfx.Play("confirm");
        bool friends = _rec.FriendsDevice != null;
        ShowPresetBanner("● ЗАПИСЬ РАЗГОВОРА", friends ? "ТЫ + ДРУЗЬЯ" : "ТОЛЬКО ТЫ — DISCORD НЕ НАЙДЕН");
        StatusText.Text = friends
            ? "ПИШУ РАЗГОВОР: ТВОЙ ГОЛОС (B1) + ДРУЗЬЯ (AUX). ЕЩЁ РАЗ НАЖМИ — ОСТАНОВИТЬ И СОХРАНИТЬ"
            : "ПИШУ ТОЛЬКО ТВОЙ ГОЛОС: НЕ НАШЁЛ «VOICEMEETER AUX INPUT», КУДА ИГРАЕТ DISCORD";
        Log.Info($"запись разговора: старт, голос «{_rec.VoiceDevice}», друзья «{_rec.FriendsDevice ?? "нет"}»");
        UpdateRecBtn();
    }

    private void StopRecording(bool exiting = false)
    {
        var rec = _rec;
        if (rec == null) return;
        _rec = null;
        rec.Finish();
        var len = rec.Length;
        Log.Info($"запись разговора: стоп, {len:hh\\:mm\\:ss}");

        if (exiting) return; // closing: keep the WAV, no time to encode

        if (len.TotalSeconds < 1)
        {
            try { File.Delete(rec.WavPath); } catch { /* ignore */ }
            StatusText.Text = "ЗАПИСЬ РАЗГОВОРА: НИЧЕГО НЕ ЗАПИСАЛОСЬ";
            UpdateRecBtn();
            return;
        }

        _recSaving = true;
        UpdateRecBtn();
        Audio.Sfx.Play("cancel");
        Task.Run(() => TalkRecorder.ToMp3(rec.WavPath)).ContinueWith(t =>
        {
            _recSaving = false;
            var file = t.Result ?? rec.WavPath;
            var mins = len.TotalMinutes < 1 ? $"{len.Seconds} С" : $"{(int)len.TotalMinutes} МИН";
            ShowPresetBanner("РАЗГОВОР СОХРАНЁН", $"{mins} • {Path.GetExtension(file).TrimStart('.').ToUpperInvariant()}");
            StatusText.Text = $"СОХРАНЕНО: {Path.GetFileName(file).ToUpperInvariant()} — ПКМ ПО «ЗАПИСЬ РАЗГОВОРА» → ОТКРЫТЬ ПАПКУ";
            if (!IsVisible)
                _tray?.ShowBalloonTip(4000, "Разговор сохранён", file, System.Windows.Forms.ToolTipIcon.Info);
            Log.Info($"запись разговора: сохранено {file}");
            UpdateRecBtn();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Every UI tick: the running time on the button, and a stop if the disk is filling up or writing broke.</summary>
    private void RecordTick()
    {
        if (_rec == null) return;
        if (_rec.Error != null)
        {
            var err = _rec.Error;
            StopRecording();
            StatusText.Text = "ЗАПИСЬ РАЗГОВОРА ОСТАНОВЛЕНА: " + err.ToUpperInvariant();
            return;
        }
        if (DateTime.Now - _recDiskCheck > TimeSpan.FromMinutes(1))
        {
            _recDiskCheck = DateTime.Now;
            try
            {
                var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_rec.WavPath))!).AvailableFreeSpace;
                if (free < 300L << 20)
                {
                    StopRecording();
                    ShowPresetBanner("ЗАПИСЬ ОСТАНОВЛЕНА", "КОНЧАЕТСЯ МЕСТО НА ДИСКЕ", true);
                    return;
                }
            }
            catch { /* ignore */ }
        }
        UpdateRecBtn();
    }

    private void UpdateRecBtn()
    {
        if (_recSaving) RecBtn.Text = "СОХРАНЯЮ...";
        else if (_rec != null) RecBtn.Text = $"■ СТОП  {_rec.Length:h\\:mm\\:ss}";
        else RecBtn.Text = "● ЗАПИСЬ РАЗГОВОРА";
        RecBtn.IsChecked = _rec != null;
        if (_trayRec != null)
        {
            _trayRec.Checked = _rec != null;
            _trayRec.Enabled = !_recSaving;
        }
    }
}
