using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace StealYourVoice;

/// <summary>
/// The window always fits the screen: everything is drawn at the size chosen in the settings (100–70 %),
/// and smaller still if the monitor is too low for that.
/// </summary>
public partial class MainWindow
{
    private const double BaseWidth = 1040;
    private static readonly double[] PanelSizes = { 1, 0.9, 0.8, 0.7 };
    private double _fit = 1;

    private void InitFit()
    {
        _settings.PanelSize = Math.Clamp(_settings.PanelSize, 0.7, 1);
        UpdatePanelSizeBtn();
        PanelSizeBtn.Click += _ =>
        {
            int i = Array.FindIndex(PanelSizes, x => Math.Abs(x - _settings.PanelSize) < 0.01);
            _settings.PanelSize = PanelSizes[(i + 1) % PanelSizes.Length];
            _settings.Save();
            FitPanel(true);
            UpdatePanelSizeBtn();
        };
        // after the first layout: a width set inside Loaded itself is lost while the window is still being sized
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => FitPanel(true)));
        // content grew (more presets, more programs): shrink if needed, but never grow back by itself — the window would jump
        Root.SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => FitPanel(false)));
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(() => FitPanel(true)));

    private void UpdatePanelSizeBtn() => PanelSizeBtn.Text = $"РАЗМЕР ОКНА: {_settings.PanelSize * 100:0} %";

    /// <summary>Height the window wants at 100 %. Counted from the rows: the window itself may already be cut by the screen.</summary>
    private double NaturalHeight() =>
        Stage.Margin.Top + Stage.Margin.Bottom + Stage.Children.OfType<UIElement>().Sum(c => c.DesiredSize.Height);

    private void FitPanel(bool mayGrow)
    {
        if (!IsVisible || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target) return;
        var px = System.Windows.Forms.Screen.FromHandle(_hwnd).WorkingArea;
        double k = target.TransformFromDevice.M11;
        var area = new Rect(px.Left * k, px.Top * k, px.Width * k, px.Height * k);

        // a few passes: at another scale the text wraps a little differently, so the height has to be asked again
        for (int pass = 0; pass < 3; pass++)
        {
            UpdateLayout();
            double natural = NaturalHeight();
            if (natural < 100) return; // not laid out yet
            double fit = Math.Min(_settings.PanelSize, Math.Min((area.Height - 8) / natural, (area.Width - 8) / BaseWidth));
            fit = Math.Max(0.5, Math.Floor(fit * 100 + 0.001) / 100);
            bool change = fit < _fit - 0.001 || (mayGrow && pass == 0 && fit > _fit + 0.001);
            if (change)
            {
                _fit = fit;
                Root.LayoutTransform = fit > 0.999 ? Transform.Identity : new ScaleTransform(fit, fit);
            }
            double width = Math.Round(BaseWidth * _fit);
            if (Math.Abs(Width - width) > 0.5) Width = width;
            else if (Math.Abs(ActualWidth - width) > 1.5) { Width = width + 1; Width = width; } // the window didn't follow
            else if (!change) break;
        }
        UpdateLayout();

        // whole window on the screen, title first
        double left = Math.Max(area.Left, Math.Min(Left, area.Right - ActualWidth));
        double top = Math.Max(area.Top, Math.Min(Top, area.Bottom - ActualHeight));
        if (Math.Abs(left - Left) > 0.5) Left = left;
        if (Math.Abs(top - Top) > 0.5) Top = top;
    }

    /// <summary>Build check: every tab as a picture plus the heights, with a typical amount of presets and long device names.</summary>
    internal void RenderPages(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var n in new[] { "Пресет 1", "Дискорд", "Пресет 3", "Гмод", "Игрулька", "VR" })
            _settings.Presets.Add(new UserPreset { Name = n, Process = n == "Дискорд" ? "Discord" : n == "Игрулька" ? "Bombanana" : null });
        BuildPresets();
        BuildStripButtons();
        DeviceBtn.Text = "УСТРОЙСТВО: LINE IN (2- BEHRINGER USB WDM AUDIO 2.8…";
        HeadBtn.Text = "НАУШНИКИ (A1): SPEAKERS [A]";
        StatusText.Text = "ИИ-ШУМОДАВ ВКЛЮЧЁН (80 %): КЛАВИАТУРА, ВЕНТИЛЯТОРЫ И ГУЛ НЕ ПОПАДУТ В МИКРОФОН";
        DenoiseS.IsOn = true;
        DenoiseS.Problem = "проверка";
        Offline.Visibility = Visibility.Collapsed;
        var report = new System.Text.StringBuilder();
        report.AppendLine($"окно при запуске: {ActualWidth:0}x{ActualHeight:0}, масштаб {_fit:0.00}");
        FitPanel(true);
        for (int i = 0; i < _pages.Length; i++)
        {
            SwitchTab(i, false);
            UpdateLayout();
            var card = _pages[i];
            Snap(Path.Combine(dir, $"{i}.jpg"));
            // Pages stretch to the tallest one, so ask every page for its own height
            card.Measure(new Size(BaseWidth - 56, double.PositiveInfinity));
            report.AppendLine($"{card.Name}: {card.DesiredSize.Height:0}");
        }
        Pages.InvalidateMeasure();
        FitPanel(true);
        report.AppendLine($"окно при 100 %: {NaturalHeight():0}, масштаб {_fit:0.00}, сейчас {ActualWidth:0}x{ActualHeight:0}, " +
                          $"рабочая область {SystemParameters.WorkArea.Width:0}x{SystemParameters.WorkArea.Height:0}, верх {Top:0}");
        _settings.PanelSize = 0.7;
        FitPanel(true);
        report.AppendLine($"при 70 %: {ActualWidth:0}x{ActualHeight:0}");
        SwitchTab(5, false);
        UpdateLayout();
        Snap(Path.Combine(dir, "small.jpg"));
        File.WriteAllText(Path.Combine(dir, "report.txt"), report.ToString());
    }

    private void Snap(string path)
    {
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth), (int)Math.Ceiling(ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(this);
        var enc = new JpegBitmapEncoder { QualityLevel = 70 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        enc.Save(f);
    }
}
