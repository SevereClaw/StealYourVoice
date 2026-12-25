using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using StealYourVoice.Controls;

namespace StealYourVoice;

/// <summary>
/// The tray icon's right-click menu, drawn like the rest of the panel: a crooked black plate with a red shadow,
/// slanted rows that flip to white under the mouse, ВКЛ / ВЫКЛ plates on the switches.
/// </summary>
public sealed class TrayMenu : ContextMenu
{
    public TrayMenu()
    {
        HasDropShadow = false;
        // own frame instead of the app-wide one (App.xaml): the plate is not a rectangle
        var rows = new FrameworkElementFactory(typeof(StackPanel));
        rows.SetValue(Panel.IsItemsHostProperty, true);
        rows.SetValue(System.Windows.Input.KeyboardNavigation.DirectionalNavigationProperty,
            System.Windows.Input.KeyboardNavigationMode.Cycle);
        var plate = new FrameworkElementFactory(typeof(TrayPlate));
        plate.AppendChild(rows);
        Template = new ControlTemplate(typeof(ContextMenu)) { VisualTree = plate };
    }

    public TrayItem Add(TrayItemKind kind, string text, Action? click = null)
    {
        var item = new TrayItem(kind, text);
        if (click != null) item.Click += (_, _) => click();
        Items.Add(item);
        return item;
    }

    /// <summary>Open at the mouse (WPF keeps it on the screen by itself).</summary>
    public void OpenAtMouse()
    {
        IsOpen = false;
        Placement = PlacementMode.MousePoint;
        IsOpen = true;

        // the menu belongs to no active window: without this a click elsewhere or Esc would not close it
        if (PresentationSource.FromVisual(this) is HwndSource src) SetForegroundWindow(src.Handle);

        int i = 0;
        foreach (var o in Items)
            if (o is TrayItem item) item.SlideIn(i++);
    }

    /// <summary>Draw the menu into a PNG without opening it (build check: <c>--render-tray file.png</c>).</summary>
    public static void RenderPreview(string path)
    {
        var m = new TrayMenu();
        m.Add(TrayItemKind.Header, "STEAL YOUR VOICE").Tail = "v" + Updater.Current.ToString(3);
        m.Add(TrayItemKind.Action, "ОТКРЫТЬ ПАНЕЛЬ").Preview();
        m.Add(TrayItemKind.Section, "ГОЛОС");
        m.Add(TrayItemKind.Switch, "МИКРОФОН").On = true;
        m.Add(TrayItemKind.Switch, "НАЖМИ И ГОВОРИ").Tail = "МЫШЬ 4";
        var rec = m.Add(TrayItemKind.Switch, "ЗАПИСЬ РАЗГОВОРА");
        rec.On = true;
        rec.Tail = "0:12:34";
        rec.Preview();
        m.Add(TrayItemKind.Switch, "ВЫКЛЮЧЕНО").IsEnabled = false;
        m.Add(TrayItemKind.Section, "ПРОГРАММА");
        m.Add(TrayItemKind.Action, "ПРОВЕРИТЬ ОБНОВЛЕНИЯ");
        m.Add(TrayItemKind.Exit, "ВЫХОД");

        m.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        m.Arrange(new Rect(m.DesiredSize));
        m.UpdateLayout();
        const double k = 2;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(m.ActualWidth * k), (int)Math.Ceiling(m.ActualHeight * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x4A, 0x5A)), null, new Rect(m.DesiredSize));
        bmp.Render(bg);
        bmp.Render(m);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = System.IO.File.Create(path);
        enc.Save(f);
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}

/// <summary>Background of the tray menu: a slightly crooked black plate with a white edge and a red shadow.</summary>
public sealed class TrayPlate : Decorator
{
    private static readonly Thickness Pad = new(14, 14, 20, 18);

    protected override Size MeasureOverride(Size available)
    {
        Child?.Measure(available);
        var s = Child?.DesiredSize ?? default;
        return new Size(s.Width + Pad.Left + Pad.Right, s.Height + Pad.Top + Pad.Bottom);
    }

    protected override Size ArrangeOverride(Size size)
    {
        Child?.Arrange(new Rect(Pad.Left, Pad.Top,
            Math.Max(0, size.Width - Pad.Left - Pad.Right), Math.Max(0, size.Height - Pad.Top - Pad.Bottom)));
        return size;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        dc.DrawGeometry(P5.Red, null, P5.Poly(new(12, 14), new(w - 2, 9), new(w - 5, h - 2), new(8, h - 5)));
        dc.DrawGeometry(P5.Black, P5.Pen(P5.White, 2.5), P5.Poly(new(7, 9), new(w - 9, 3), new(w - 12, h - 9), new(3, h - 13)));
    }
}

public enum TrayItemKind { Header, Section, Action, Switch, Exit }

/// <summary>One row of <see cref="TrayMenu"/>. Header and Section are only labels.</summary>
public sealed class TrayItem : MenuItem
{
    private readonly TrayItemKind _kind;
    private readonly TranslateTransform _slide = new();
    private string _tail = "";
    private bool _on;

    public TrayItem(TrayItemKind kind, string text)
    {
        _kind = kind;
        Header = text;
        Template = null; // everything is drawn in OnRender
        RenderTransform = _slide;
        if (kind is TrayItemKind.Header or TrayItemKind.Section)
        {
            IsEnabled = false;
            Focusable = false;
            IsHitTestVisible = false;
        }
    }

    /// <summary>Small grey text on the right: the push-to-talk key, how long the recording is.</summary>
    public string Tail
    {
        get => _tail;
        set { if (_tail == value) return; _tail = value; InvalidateMeasure(); InvalidateVisual(); }
    }

    /// <summary>State of a Switch row.</summary>
    public bool On
    {
        get => _on;
        set { if (_on == value) return; _on = value; InvalidateVisual(); }
    }

    /// <summary>Draw as if the mouse was over it (build-check picture only).</summary>
    internal void Preview() => IsHighlighted = true;

    /// <summary>Rows run in from the left one after another when the menu opens.</summary>
    public void SlideIn(int index)
    {
        var a = new DoubleAnimation(-26, 0, TimeSpan.FromMilliseconds(170))
        {
            BeginTime = TimeSpan.FromMilliseconds(index * 14),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { BeginTime = a.BeginTime };
        _slide.X = 0;
        _slide.BeginAnimation(TranslateTransform.XProperty, a);
        BeginAnimation(OpacityProperty, fade);
    }

    private const double PillW = 50, PillH = 19, TextX = 16;

    private double FontPx => _kind switch { TrayItemKind.Header => 17, TrayItemKind.Section => 10.5, _ => 13 };

    protected override Size MeasureOverride(Size available)
    {
        var w = TextX + P5.Text(this, (string)Header, P5.HeavyItalic, FontPx, P5.White).WidthIncludingTrailingWhitespace + 30;
        if (_kind == TrayItemKind.Switch) w += PillW + 8;
        if (_tail.Length > 0) w += P5.Text(this, _tail, P5.Heavy, 10.5, P5.White).Width + 14;
        var h = _kind switch { TrayItemKind.Header => 42, TrayItemKind.Section => 23, _ => 31 };
        return new Size(Math.Max(w, 270), h);
    }

    protected override Size ArrangeOverride(Size size) => size;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsHighlightedProperty)
        {
            InvalidateVisual();
            if (IsHighlighted && IsEnabled && IsVisible) Audio.Sfx.Play("hover");
        }
        else if (e.Property == IsEnabledProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // the whole row takes the mouse
        var text = (string)Header;

        if (_kind == TrayItemKind.Header)
        {
            dc.DrawGeometry(P5.White, null, P5.Slant(new Rect(3, 4, w - 3, h - 11), 12));
            dc.DrawGeometry(P5.Red, null, P5.Slant(new Rect(0, 0, w - 4, h - 10), 12));
            Put(dc, text, P5.HeavyItalic, FontPx, P5.White, TextX, h - 10);
            if (_tail.Length > 0)
            {
                var v = P5.Text(this, _tail, P5.Heavy, 10.5, P5.White);
                dc.DrawText(v, new Point(w - v.Width - 20, (h - 10 - v.Height) / 2));
            }
            return;
        }

        if (_kind == TrayItemKind.Section)
        {
            var t = P5.Text(this, text, P5.HeavyItalic, FontPx, P5.Red);
            dc.DrawText(t, new Point(4, h - t.Height - 2));
            dc.DrawRectangle(P5.DarkRed, null, new Rect(t.Width + 14, h - t.Height / 2 - 3, Math.Max(0, w - t.Width - 20), 2));
            return;
        }

        bool hot = IsHighlighted && IsEnabled;
        if (hot)
        {
            dc.DrawGeometry(P5.Red, null, P5.Slant(new Rect(5, 4, w - 5, h - 5), 10));
            dc.DrawGeometry(P5.White, null, P5.Slant(new Rect(0, 1, w - 5, h - 5), 10));
        }
        double rowH = h - 3; // text sits in the middle of the white plate
        var fg = !IsEnabled ? P5.Grey : hot ? P5.Black : _kind == TrayItemKind.Exit ? P5.Red : P5.White;
        Put(dc, text, P5.HeavyItalic, FontPx, fg, hot ? TextX + 5 : TextX, rowH);

        double right = w - 16;
        if (_kind == TrayItemKind.Switch)
        {
            var pill = new Rect(right - PillW, (rowH - PillH) / 2, PillW, PillH);
            var edge = !IsEnabled ? P5.Grey : hot ? P5.Black : _on ? P5.White : P5.Grey;
            dc.DrawGeometry(_on && IsEnabled ? P5.Red : hot ? P5.White : P5.Black, P5.Pen(edge, 1.5), P5.Slant(pill, 6));
            var s = P5.Text(this, _on ? "ВКЛ" : "ВЫКЛ", P5.Heavy, 10, _on && IsEnabled ? P5.White : edge);
            dc.DrawText(s, new Point(pill.Left + (pill.Width - s.Width) / 2, pill.Top + (pill.Height - s.Height) / 2));
            right = pill.Left - 8;
        }
        if (_tail.Length > 0)
        {
            var t = P5.Text(this, _tail, P5.Heavy, 10.5, hot ? P5.Black : P5.Grey);
            dc.DrawText(t, new Point(right - t.Width, (rowH - t.Height) / 2));
        }
    }

    private void Put(DrawingContext dc, string s, Typeface tf, double size, Brush b, double x, double rowH)
    {
        var ft = P5.Text(this, s, tf, size, b);
        dc.DrawText(ft, new Point(x, (rowH - ft.Height) / 2));
    }
}
