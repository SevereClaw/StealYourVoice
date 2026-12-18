using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Path = System.Windows.Shapes.Path;
using StealYourVoice.Controls;

namespace StealYourVoice;

/// <summary>
/// «Обучение»: a step-by-step walk through the window for newcomers. Everything but the control being explained
/// is dimmed, a red frame marks it, and a card next to it says what it does. Arrows / Enter step, Esc leaves.
/// Starts by itself on the very first launch; the «?» button in the title bar replays it any time.
/// </summary>
public partial class MainWindow
{
    private sealed record TourStep(int Tab, Func<FrameworkElement?> Target, string Title, string Text);

    private TourStep[] _tourSteps = Array.Empty<TourStep>();
    private int _tourIndex = -1;
    private int _tourReturnTab;
    private bool _tourPending;
    private DateTime _tourReadySince = DateTime.MinValue;
    private Canvas? _tourLayer;
    private Path? _tourDim;
    private Border? _tourFrame, _tourCard;
    private TextBlock? _tourCounter, _tourTitle, _tourText;
    private SlashToggle? _tourBack, _tourNext;

    private bool TourActive => _tourIndex >= 0;

    private void InitTour()
    {
        _tourSteps = new[]
        {
            new TourStep(-1, () => null, "ПРИВЕТ!",
                "Steal Your Voice — пульт для Voicemeeter: микрофон, Discord, звук игры и запись в одном окне.\n\n" +
                "Покажу главное за минуту. Дальше — кнопка «ДАЛЕЕ» или стрелка →, назад — ←, выйти — Esc."),
            new TourStep(0, () => TabBar, "РАЗДЕЛЫ",
                "Голос, эффекты, саундборд, звук игры, Discord и настройки. Быстрый переход — Ctrl+1…6."),
            new TourStep(0, () => MicCard, "МИКРОФОН",
                "Здесь твой микрофон. Полоска показывает уровень — когда говоришь, она должна прыгать.\n\n" +
                "MUTE — выключить микрофон. A1 — слышать себя в наушниках. B1 — отправлять голос в Discord и запись: должна гореть."),
            new TourStep(0, () => GateS, "ЧИСТОТА И ЗВУЧАНИЕ",
                "ЧИСТОТА — что убрать: ШУМОДАВ закрывает микрофон в паузах. " +
                "ЗВУЧАНИЕ — как звучит голос: ГРОМКОСТЬ, КОМПРЕССОР выравнивает тихое и громкое, ТЕМБР — теплее или ярче.\n\n" +
                "Значения подписаны словами (МЯГКО, СРЕДНЕ, СИЛЬНО) — наведи мышь, и увидишь точное число. Двойной клик — вернуть по умолчанию."),
            new TourStep(0, () => DenoiseS, "ИИ-ШУМОДАВ",
                "Нейросеть убирает из микрофона клавиатуру, вентиляторы и гул — даже пока ты говоришь, а голос оставляет.\n\n" +
                "Клик по подписи «○ ИИ-ШУМОДАВ» — включить. Ползунок — сила: 100 % — убрать всё, 60–80 % — голос естественнее."),
            new TourStep(0, () => CalibBtn, "НЕ ЗНАЕШЬ, ЧТО КРУТИТЬ?",
                "Нажми «АВТОНАСТРОЙКА»: 3 секунды помолчи, 5 секунд поговори — программа сама выставит громкость, шумодав и компрессор. " +
                "С этого лучше всего начать."),
            new TourStep(0, () => ListenBtn, "КАК МЕНЯ СЛЫШАТ?",
                "«ПОСЛУШАТЬ СЕБЯ» запишет 5 секунд того, что слышат друзья, и проиграет тебе в наушники."),
            new TourStep(0, () => DiagBtn, "ЧТО-ТО НЕ ТАК?",
                "Тебя не слышно или звук странный — жми «ДИАГНОСТИКА». Она проверит настройки Voicemeeter, Windows и Discord " +
                "и предложит исправить в один клик."),
            new TourStep(0, () => RecBtn, "ЗАПИСЬ РАЗГОВОРА",
                "Весь разговор с друзьями — в один MP3: ты и друзья из Discord, без звука игры. Ещё раз нажми — сохранить."),
            new TourStep(0, () => PresetPanel, "ПРЕСЕТЫ",
                "Готовые настройки звука в одно нажатие. «+ СВОЙ» сохраняет твои. ПКМ по своему пресету — привязать к игре " +
                "и выбрать режим микрофона для неё."),
            new TourStep(0, () => StatusText, "ЧТО ПРОИСХОДИТ",
                "В этой строке программа пишет, что сейчас делает и что изменила. Если что-то непонятно — смотри сюда."),
            new TourStep(1, () => FxVoicePanel, "ЭФФЕКТЫ ГОЛОСА",
                "Демон, гигант, робот, рация и другие. Выбери голос и включи эффект — друзья услышат тебя по-новому. " +
                "ПКМ по голосу — повесить его на клавишу."),
            new TourStep(2, () => BoardAddBtn, "САУНДБОРД",
                "Добавь звуки (mp3, wav…) и включай их друзьям по кнопке или клавише. " +
                "«ЗАПИСАТЬ ДРУЗЕЙ» превратит последние 10 секунд Discord в новый звук."),
            new TourStep(3, () => GameGainS, "ЗВУК ИГРЫ",
                "Громкость игры и наушников отдельно от Discord. Здесь же автоприглушение: игра стихает, пока ты говоришь."),
            new TourStep(4, () => AuxGainS, "DISCORD",
                "В Discord → Голос и видео поставь устройство вывода «Voicemeeter AUX Input». Тогда друзья идут отдельно от игры: " +
                "своя громкость, «ЗАЩИТА УШЕЙ» от крика и громкость каждого друга."),
            new TourStep(5, () => HotkeyBtn, "КЛАВИШИ",
                "MUTE на клавише и «НАЖМИ И ГОВОРИ» — микрофон работает, только пока держишь клавишу. " +
                "Левый Alt + регулятор громкости на клавиатуре — громкость только игры. Всё это работает прямо из игры."),
            new TourStep(5, () => OverlayBtn, "ПОВЕРХ ИГРЫ",
                "Маленький индикатор микрофона в углу экрана и плашки MIC OFF — видно, слышат ли тебя, не сворачивая игру."),
            new TourStep(-1, () => null, "ГОТОВО!",
                "Наведи курсор на любую кнопку — появится подсказка, что она делает.\n\n" +
                "Повторить обучение — кнопка «?» вверху окна. Удачи в эфире!"),
        };

        HelpBtn.Click += _ => StartTour();
        // handledEventsToo: the window already swallows Enter/Space before us
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (!TourActive) return;
            switch (e.Key)
            {
                case Key.Right: case Key.Enter: case Key.Space: TourGo(_tourIndex + 1); e.Handled = true; break;
                case Key.Left: TourGo(_tourIndex - 1); e.Handled = true; break;
                case Key.Escape: EndTour(); e.Handled = true; break;
            }
        }), true);
        Root.SizeChanged += (_, _) => { if (TourActive) PlaceTour(); };

        // first launch ever: show it once the window is up and Voicemeeter answers
        _tourPending = Settings.IsNew && !_settings.TourDone;
    }

    /// <summary>~twice a second: start the first-launch tour when nothing else is in the way.</summary>
    private void TourTick()
    {
        if (!_tourPending || TourActive) return;
        if (!IsVisible || Offline.Visibility == Visibility.Visible || _toolMode != ToolMode.None)
        {
            _tourReadySince = DateTime.MinValue;
            return;
        }
        // let the entrance animation finish first
        if (_tourReadySince == DateTime.MinValue) _tourReadySince = DateTime.Now;
        if (DateTime.Now - _tourReadySince < TimeSpan.FromSeconds(1.5)) return;
        _tourPending = false;
        StartTour();
    }

    private void StartTour()
    {
        if (TourActive) return;
        if (_toolMode is ToolMode.Calib or ToolMode.Diag or ToolMode.Listen) return;
        if (_toolMode != ToolMode.None) CloseTool();
        _tourReturnTab = _settings.Tab;
        BuildTourLayer();
        Log.Info("обучение: начато");
        TourGo(0);
    }

    private void BuildTourLayer()
    {
        if (_tourLayer != null) { _tourLayer.Visibility = Visibility.Visible; return; }

        var red = new SolidColorBrush(Color.FromRgb(0xE6, 0x00, 0x12));
        var white = new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF5));

        // transparent background: clicks on the dimmed window go nowhere while the tour is on
        _tourLayer = new Canvas { Background = Brushes.Transparent, ClipToBounds = true };
        Panel.SetZIndex(_tourLayer, 1000);
        Grid.SetRowSpan(_tourLayer, 99);
        Grid.SetColumnSpan(_tourLayer, 99);

        _tourDim = new Path { Fill = new SolidColorBrush(Color.FromArgb(0xC8, 0x05, 0x05, 0x05)), IsHitTestVisible = false };
        _tourFrame = new Border
        {
            BorderBrush = red, BorderThickness = new Thickness(3), IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new SkewTransform(-4, 0)
        };

        _tourCounter = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)), FontFamily = new FontFamily("Arial Black"), FontSize = 12 };
        _tourTitle = new TextBlock
        {
            Foreground = red, FontFamily = new FontFamily("Arial Black"), FontStyle = FontStyles.Italic, FontSize = 22,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8)
        };
        _tourText = new TextBlock { Foreground = white, FontSize = 14, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };

        _tourBack = new SlashToggle { Text = "← НАЗАД", IsToggle = false, Height = 36, FontSize = 13, Sound = "click" };
        _tourNext = new SlashToggle { Text = "ДАЛЕЕ →", IsToggle = false, Height = 36, FontSize = 14, Sound = "confirm" };
        var skip = new SlashToggle { Text = "ПРОПУСТИТЬ", IsToggle = false, Height = 36, FontSize = 12, Sound = "cancel" };
        _tourBack.Click += _ => TourGo(_tourIndex - 1);
        _tourNext.Click += _ => TourGo(_tourIndex + 1);
        skip.Click += _ => EndTour();

        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(_tourBack);
        buttons.Children.Add(_tourNext);
        buttons.Children.Add(skip);

        var stack = new StackPanel();
        stack.Children.Add(_tourCounter);
        stack.Children.Add(_tourTitle);
        stack.Children.Add(_tourText);
        stack.Children.Add(buttons);

        _tourCard = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0A, 0x0A)), BorderBrush = white, BorderThickness = new Thickness(3),
            Padding = new Thickness(20, 14, 20, 16), Width = 420, Child = stack,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(-0.8)
        };

        _tourLayer.Children.Add(_tourDim);
        _tourLayer.Children.Add(_tourFrame);
        _tourLayer.Children.Add(_tourCard);
        Root.Children.Add(_tourLayer);
    }

    private void TourGo(int i)
    {
        if (!TourActive && i != 0) return;
        if (i < 0) return;
        if (i >= _tourSteps.Length) { EndTour(finished: true); return; }
        _tourIndex = i;
        var step = _tourSteps[i];
        if (step.Tab >= 0 && step.Tab != _settings.Tab) SwitchTab(step.Tab, false);

        _tourCounter!.Text = $"ОБУЧЕНИЕ  {i + 1} / {_tourSteps.Length}";
        _tourTitle!.Text = step.Title;
        _tourText!.Text = step.Text;
        _tourBack!.Visibility = i == 0 ? Visibility.Collapsed : Visibility.Visible;
        _tourNext!.Text = i == _tourSteps.Length - 1 ? "ГОТОВО" : "ДАЛЕЕ →";
        Keyboard.Focus(this);

        // the page may have just switched: place the frame once layout has caught up
        Dispatcher.BeginInvoke(PlaceTour, System.Windows.Threading.DispatcherPriority.Loaded);
        _tourCard!.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    private void PlaceTour()
    {
        if (!TourActive || _tourLayer == null) return;
        double w = Root.ActualWidth, h = Root.ActualHeight;
        var full = new RectangleGeometry(new Rect(0, 0, w, h));
        var target = _tourSteps[_tourIndex].Target();

        Rect hole = Rect.Empty;
        if (target != null && target.IsVisible && target.ActualWidth > 0)
        {
            try
            {
                hole = target.TransformToAncestor(Root).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
                hole.Inflate(8, 6);
                hole.Intersect(new Rect(0, 0, w, h));
            }
            catch { hole = Rect.Empty; }
        }

        _tourCard!.Measure(new Size(_tourCard.Width, double.PositiveInfinity));
        var card = _tourCard.DesiredSize;
        double x, y;

        if (hole.IsEmpty)
        {
            _tourDim!.Data = full;
            _tourFrame!.Visibility = Visibility.Collapsed;
            x = (w - card.Width) / 2;
            y = (h - card.Height) / 2;
        }
        else
        {
            _tourDim!.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(hole, 4, 4));
            _tourFrame!.Visibility = Visibility.Visible;
            _tourFrame.Width = hole.Width;
            _tourFrame.Height = hole.Height;
            Canvas.SetLeft(_tourFrame, hole.X);
            Canvas.SetTop(_tourFrame, hole.Y);

            // below the control if it fits, else above, else beside it
            const double gap = 14;
            x = hole.X + hole.Width / 2 - card.Width / 2;
            if (hole.Bottom + gap + card.Height <= h) y = hole.Bottom + gap;
            else if (hole.Top - gap - card.Height >= 0) y = hole.Top - gap - card.Height;
            else
            {
                y = hole.Y + hole.Height / 2 - card.Height / 2;
                x = hole.Right + gap + card.Width <= w ? hole.Right + gap : hole.Left - gap - card.Width;
            }
        }

        Canvas.SetLeft(_tourCard, Math.Clamp(x, 10, Math.Max(10, w - card.Width - 10)));
        Canvas.SetTop(_tourCard, Math.Clamp(y, 10, Math.Max(10, h - card.Height - 10)));
    }

    private void EndTour(bool finished = false)
    {
        if (!TourActive) return;
        _tourIndex = -1;
        if (_tourLayer != null) _tourLayer.Visibility = Visibility.Collapsed;
        SwitchTab(_tourReturnTab, false);
        _settings.TourDone = true;
        _settings.Save();
        Log.Info(finished ? "обучение: пройдено" : "обучение: пропущено");
        if (!finished) StatusText.Text = "ОБУЧЕНИЕ МОЖНО ПОВТОРИТЬ КНОПКОЙ «?» ВВЕРХУ";
    }
}
