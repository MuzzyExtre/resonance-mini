// Окно-виджет: обложка, название, исполнитель, позиция и кнопки. Фон карточки — размытое Windows то,
// что под окном, и затемнение поверх; цвет полосы — из обложки. Перетаскивается мышью, размер меняется
// за края и углы; колесо и стрелки ↑↓ меняют громкость колонки. Лайк, дизлайк, «поделиться» и меню —
// справа сверху, появляются при наведении; в меню — прозрачность. QR-код для входа появляется, только когда в меню
// выбрали «Подключить Яндекс Станцию»
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

static class Ui
{
    public static readonly FontFamily Text = new FontFamily("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily Display = new FontFamily("Segoe UI Variable Display, Segoe UI");
    public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
    public const string Play = "", Pause = "", Prev = "", Next = "", More = "",
        Volume = "", Mute = "", Speaker = "", Note = "", Check = "", Warning = "",
        Heart = "", HeartFill = "", Dislike = "", Open = "", Share = "", Minus = "", Plus = "";

    public static SolidColorBrush Brush(byte a, byte r, byte g, byte b) { return new SolidColorBrush(Color.FromArgb(a, r, g, b)); }
    public static readonly Brush White = Brushes.White;
    public static readonly Brush Dim = Brush(0xB8, 255, 255, 255);
    public static readonly Brush Faint = Brush(0x80, 255, 255, 255);
    public static readonly Brush Love = Brush(255, 0xFF, 0x52, 0x70);   // «Мне нравится» и дизлайк

    public static TextBlock Label(string text, double size, Brush fg, FontWeight weight, FontFamily family)
    {
        TextBlock t = new TextBlock();
        t.Text = text; t.FontSize = size; t.Foreground = fg; t.FontWeight = weight; t.FontFamily = family;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    public static void Fade(UIElement el, double to, double ms)
    {
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new QuadraticEase() });
    }

    public static void Show(UIElement el, double to)
    {
        el.BeginAnimation(UIElement.OpacityProperty, null);
        el.Opacity = to;
    }

    public static void Tint(SolidColorBrush b, Color to, double ms)
    {
        b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(ms)));
    }

    // подсказка при наведении — тёмная, в тон виджету
    public static void Tip(FrameworkElement el, string text)
    {
        el.ToolTip = new ToolTip
        {
            Content = text, FontFamily = Text, FontSize = 12, Foreground = White, Padding = new Thickness(8, 4, 8, 5),
            Background = Brush(0xF2, 0x1C, 0x1E, 0x25), BorderBrush = Brush(0x30, 255, 255, 255)
        };
        ToolTipService.SetInitialShowDelay(el, 500);
    }

    public static string Percent(double v) { return (int)Math.Round(v * 100) + "%"; }
}

// круглая кнопка-значок: подсветка при наведении, лёгкое нажатие
sealed class IconButton : Border
{
    readonly TextBlock glyph;
    readonly SolidColorBrush bg, hover;
    readonly ScaleTransform scale = new ScaleTransform(1, 1);
    public event Action Click;

    public IconButton(string g, double size, double font, bool filled)
    {
        Width = Height = size;
        CornerRadius = new CornerRadius(size / 2);
        bg = filled ? Ui.Brush(255, 255, 255, 255) : Ui.Brush(0, 255, 255, 255);
        hover = filled ? null : bg;
        Background = bg;
        glyph = Ui.Label(g, font, filled ? Ui.Brush(255, 16, 18, 24) : Ui.White, FontWeights.Normal, Ui.Icons);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        glyph.TextTrimming = TextTrimming.None;
        Child = glyph;
        Cursor = Cursors.Hand;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = scale;
        MouseEnter += (s, e) => { if (hover != null) Ui.Tint(hover, Color.FromArgb(0x24, 255, 255, 255), 120); else Zoom(1.06); };
        MouseLeave += (s, e) => { if (hover != null) Ui.Tint(hover, Color.FromArgb(0, 255, 255, 255), 200); Zoom(1); };
        MouseLeftButtonDown += (s, e) => { e.Handled = true; Zoom(0.9); CaptureMouse(); };
        MouseLeftButtonUp += (s, e) =>
        {
            e.Handled = true;
            ReleaseMouseCapture();
            Zoom(IsMouseOver && hover == null ? 1.06 : 1);
            if (IsMouseOver && Click != null) Click();
        };
    }

    public string Glyph { set { glyph.Text = value; } }
    public Brush GlyphBrush { set { glyph.Foreground = value; } }

    public void PerformClick() { if (Click != null) Click(); }

    // короткий «прыжок» — отклик на лайк
    public void Pulse()
    {
        DoubleAnimation a = new DoubleAnimation(1, 1.3, TimeSpan.FromMilliseconds(130)) { AutoReverse = true, EasingFunction = new QuadraticEase() };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    void Zoom(double k)
    {
        DoubleAnimation a = new DoubleAnimation(k, TimeSpan.FromMilliseconds(120)) { EasingFunction = new QuadraticEase() };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }
}

// полоса позиции: клик и перетаскивание — перемотка (она же — ползунок прозрачности в меню)
sealed class SeekBar : Grid
{
    readonly Border track, fill;
    readonly Ellipse knob;
    readonly TranslateTransform knobAt = new TranslateTransform();
    double frac;
    public bool Dragging { get; private set; }
    public double Frac { get { return frac; } }
    public event Action<double> Seek;
    public event Action Moved;

    public SeekBar()
    {
        Height = 16;
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        track = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Ui.Brush(0x33, 255, 255, 255), VerticalAlignment = VerticalAlignment.Center };
        fill = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        knob = new Ellipse { Width = 11, Height = 11, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, RenderTransform = knobAt, IsHitTestVisible = false };
        knob.Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.4 };
        Children.Add(track); Children.Add(fill); Children.Add(knob);
        Accent = Colors.White;
        SizeChanged += (s, e) => Layout();
        MouseEnter += (s, e) => { Ui.Fade(knob, 1, 120); track.Height = fill.Height = 4; };
        MouseLeave += (s, e) => { if (!Dragging) { Ui.Fade(knob, 0, 200); track.Height = fill.Height = 3; } };
        MouseLeftButtonDown += (s, e) => { e.Handled = true; Dragging = true; CaptureMouse(); Pick(e); };
        MouseMove += (s, e) => { if (Dragging) Pick(e); };
        MouseLeftButtonUp += (s, e) =>
        {
            if (!Dragging) return;
            e.Handled = true;
            Dragging = false;
            ReleaseMouseCapture();
            if (!IsMouseOver) { Ui.Fade(knob, 0, 200); track.Height = fill.Height = 3; }
            if (Seek != null) Seek(frac);
        };
    }

    public Color Accent { set { fill.Background = new SolidColorBrush(value); } }

    public void Set(double f)
    {
        if (Dragging) return;
        frac = Math.Max(0, Math.Min(1, f));
        Layout();
    }

    void Pick(MouseEventArgs e)
    {
        double w = Math.Max(1, ActualWidth);
        frac = Math.Max(0, Math.Min(1, e.GetPosition(this).X / w));
        Layout();
        if (Moved != null) Moved();
    }

    void Layout()
    {
        double w = ActualWidth;
        fill.Width = Math.Max(0, w * frac);
        knobAt.X = w * frac - 5.5;
    }
}

sealed partial class MiniWindow : Window
{
    const double CardW = 408, MiniW = 272, Pad = 12, Art = 68, QrSize = 176;
    const double MinScale = 0.6, MaxScale = 2, MaxFade = 1, Grip = 7;

    readonly Grid card, player, login;
    Grid art;
    readonly Image artA, artB, qr;
    readonly Rectangle tint;
    readonly Border frame, glowA, glowB;
    readonly Canvas glowLayer;
    const double MaxGlow = 220;
    double glow = 70;              // радиус свечения обложки вокруг неё; 0 — без свечения
    const double MaxRadius = 28;
    double radius = 20;            // скругление углов; размытый фон даёт подложка Backdrop с тем же скруглением
    Backdrop under;                // null — композиция недоступна, размыт весь прямоугольник окна и углы прямые
    IntPtr hwnd;
    TopKeeper keeper;
    readonly TextBlock title, artist, tCur, tDur, loginLine, loginLink, loginState, artGlyph, volText, openIcon, toastGlyph, toastText;
    readonly IconButton prev, play, next, more, moreLogin, like, dislike, share, sound;
    readonly SeekBar seek;
    readonly StackPanel controls, actions;
    readonly Grid textBox, rail, titleBox;
    bool mini, compactApplied;     // мини-вид: без позиции, кнопки под названием
    public bool Mini { get { return mini && !suspended; } }   // временный вид на полный экран не сохраняется

    /* оверлей: в покое только обложка, под мышью раскрывается в мини-вид. Обложка при этом стоит на месте:
       в правой половине экрана панель выезжает влево (mirrored), в левой — вправо */
    /* окно оверлея всегда размером с раскрытую панель и при раскрытии не двигается — поэтому плавно. В покое
       видна только обложка, остальное прозрачно и пропускает мышь */
    bool overlay, open, mirrored, docked, animating, redock;
    bool dragging;                 // окно сейчас тащат мышью
    int layoutKey = -1, away;
    double reveal, revealFrom, revealTo;   // 0 — только обложка, 1 — панель раскрыта
    readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
    Rect shown;                    // видимая часть окна оверлея
    double shownRadius;
    DispatcherTimer watch;
    const double OpenMs = 300, CloseMs = 240, FullH = Art + Pad * 2;
    public bool Overlay { get { return overlay && !suspended; } }
    bool Compact { get { return mini || overlay; } }
    bool Folding { get { return overlay && login.Visibility != Visibility.Visible; } }   // экран входа — обычное окно
    readonly Grid progressRow;
    readonly Border volPill, toast;
    readonly DispatcherTimer poll, volHide, toastHide;
    readonly ScaleTransform zoom = new ScaleTransform(1, 1);

    bool artFront = true;          // какой из двух слоёв обложки сейчас сверху
    string coverUri = "", qrLink = "";
    Snapshot last = new Snapshot();
    double clockPos, volume = -1, volSent = -1;
    DateTime clockAt = DateTime.UtcNow, loginAsked = DateTime.MinValue, volAt = DateTime.MinValue;
    bool clockPlaying;
    string clockId = "";

    double scale = 1, fade;        // размер и прозрачность фона в покое: 0 — плотный, при наведении всегда плотный
    bool hovered, cardHover, anchorPending, anchorRight, anchorBottom;
    double anchorX, anchorY;

    /* растягивание за край: биты 1 — левый, 2 — правый, 4 — верхний, 8 — нижний */
    int dragEdge;
    double dragScale;
    Point dragFrom;
    Rect dragRect;

    /* оценка, поставленная только что: показываем её сразу, пока Яндекс не подтвердил */
    string rateId = "", linkId = "";
    bool rateLike, rateDislike, liked, disliked, likeShown;
    DateTime rateAt = DateTime.MinValue;

    public Action<bool> TopmostChanged;
    public Action<string> SourceChanged;
    public Action LookChanged;
    public double Scale { get { return scale; } }
    public double Fade { get { return fade; } }
    bool clear;                    // прозрачное стекло вместо матового: без размытия, фон не уплотняется под мышью
    public bool Clear { get { return clear; } }
    public double Glow { get { return glow; } }
    public double Corner { get { return radius; } }
    public Action Hidden, Quit, Moved;
    public Func<bool> GetAutostart, GetAutoUpdate;
    public Action<bool> SetAutoUpdate;
    public Action CheckUpdates;
    public void Notify(string text, bool ok) { Toast(text, ok); }
    // мышь над виджетом или открыто меню — не время перезапускаться
    public bool InUse { get { return IsMouseOver || (menu != null && menu.IsOpen) || dragEdge != 0; } }
    public Action<bool> SetAutostart;

    public MiniWindow()
    {
        Title = "Resonance Mini";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        /* без тени и полей: окно — это сама карточка. Фон размывает Windows (Glass), поверх — затемнение
           для читаемости текста; его и убавляет «Прозрачность» */
        Grid root = new Grid { LayoutTransform = zoom };
        /* почти невидимый, но не нулевой фон: сквозь полностью прозрачные пиксели мышь уходит в окно под виджетом */
        card = new Grid { Width = CardW, ClipToBounds = true, Background = Ui.Brush(1, 0, 0, 0) };
        /* вокруг обложки — она сама, размытая, и к краям растворяется в стекле; радиус задаётся в меню */
        glowLayer = new Canvas { IsHitTestVisible = false };
        glowA = GlowBox(); glowB = GlowBox();
        glowLayer.Children.Add(glowA); glowLayer.Children.Add(glowB);
        card.Children.Add(glowLayer);
        tint = new Rectangle { Fill = new LinearGradientBrush(Color.FromArgb(0x6E, 0x12, 0x14, 0x1A), Color.FromArgb(0xA8, 0x0C, 0x0E, 0x12), 35) };
        card.Children.Add(tint);
        frame = new Border { BorderThickness = new Thickness(1), BorderBrush = Ui.Brush(0x2E, 255, 255, 255) };
        card.Children.Add(frame);
        root.Children.Add(card);
        card.SizeChanged += (s, e) => ApplyCorners();
        SourceInitialized += (s, e) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            /* без подложки — размытие всего окна силами Windows, а если и его нет — плотный фон, как раньше */
            if ((under == null || !under.Ok) && !Glass.Enable(hwnd))
                tint.Fill = new LinearGradientBrush(Color.FromRgb(0x26, 0x29, 0x34), Color.FromRgb(0x15, 0x17, 0x1D), 90);
            ApplyCorners();
            keeper = new TopKeeper(OnTop);
        };
        Closed += (s, e) => { if (keeper != null) keeper.Dispose(); };

        // ---- плеер ----
        player = new Grid { Margin = new Thickness(Pad) };
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Art) });
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid artBox = art = new Grid { Width = Art, Height = Art };
        artBox.Clip = new RectangleGeometry(new Rect(0, 0, Art, Art), 12, 12);
        artBox.Children.Add(new Border { Background = Ui.Brush(0x24, 255, 255, 255) });
        artGlyph = Ui.Label(Ui.Note, 26, Ui.Faint, FontWeights.Normal, Ui.Icons);
        artGlyph.HorizontalAlignment = HorizontalAlignment.Center; artGlyph.VerticalAlignment = VerticalAlignment.Center;
        artBox.Children.Add(artGlyph);
        artA = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
        artB = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
        RenderOptions.SetBitmapScalingMode(artA, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(artB, BitmapScalingMode.HighQuality);
        artBox.Children.Add(artA); artBox.Children.Add(artB);
        volPill = new Border { CornerRadius = new CornerRadius(12), Background = Ui.Brush(0xB8, 0, 0, 0), Opacity = 0, IsHitTestVisible = false };
        StackPanel vp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        TextBlock vIcon = Ui.Label(Ui.Volume, 18, Ui.White, FontWeights.Normal, Ui.Icons);
        vIcon.HorizontalAlignment = HorizontalAlignment.Center;
        volText = Ui.Label("", 13, Ui.White, FontWeights.SemiBold, Ui.Text);
        volText.HorizontalAlignment = HorizontalAlignment.Center;
        volText.Margin = new Thickness(0, 3, 0, 0);
        vp.Children.Add(vIcon); vp.Children.Add(volText);
        volPill.Child = vp;
        artBox.Children.Add(volPill);
        player.Children.Add(artBox);

        Grid text = textBox = new Grid();
        Grid.SetColumn(text, 2);
        text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        text.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        /* название и сразу за ним значок «открыть в Яндекс Музыке»: сетка прижата влево, поэтому значок стоит
           вплотную к короткому названию, а длинное обрезается и оставляет ему место */
        Grid titleRow = titleBox = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 0) };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title = Ui.Label("", 15, Ui.White, FontWeights.SemiBold, Ui.Display);
        openIcon = Ui.Label(Ui.Open, 11, Ui.Faint, FontWeights.Normal, Ui.Icons);
        openIcon.TextTrimming = TextTrimming.None;
        openIcon.VerticalAlignment = VerticalAlignment.Center;
        openIcon.Padding = new Thickness(4, 3, 2, 2);
        openIcon.Margin = new Thickness(2, 1, 0, 0);
        openIcon.Background = Brushes.Transparent;
        openIcon.Cursor = Cursors.Hand;
        openIcon.Opacity = 0;
        Ui.Tip(openIcon, "Открыть в Яндекс Музыке");
        Grid.SetColumn(openIcon, 1);
        titleRow.Children.Add(title); titleRow.Children.Add(openIcon);
        artist = Ui.Label("", 12.5, Ui.Dim, FontWeights.Normal, Ui.Text);
        artist.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetRow(artist, 1);
        text.Children.Add(titleRow); text.Children.Add(artist);

        progressRow = new Grid();
        Grid.SetRow(progressRow, 3);
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tCur = TimeLabel(); tDur = TimeLabel();
        tCur.Margin = new Thickness(0, 0, 8, 0); tDur.Margin = new Thickness(8, 0, 0, 0);
        seek = new SeekBar();
        Grid.SetColumn(seek, 1); Grid.SetColumn(tDur, 2);
        progressRow.Children.Add(tCur); progressRow.Children.Add(seek); progressRow.Children.Add(tDur);
        text.Children.Add(progressRow);
        player.Children.Add(text);

        /* справа: сверху лайк, дизлайк, «поделиться» и меню, снизу — кнопки плеера */
        rail = new Grid { Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(rail, 3);
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, -3, 0, 0) };
        like = new IconButton(Ui.Heart, 28, 13, false);
        dislike = new IconButton(Ui.Dislike, 28, 13, false);
        share = new IconButton(Ui.Share, 28, 13, false);
        sound = new IconButton(Ui.Volume, 28, 13, false);
        more = new IconButton(Ui.More, 28, 12, false);
        Ui.Tip(sound, "Громкость");
        Ui.Tip(like, "Мне нравится");
        Ui.Tip(dislike, "Не нравится — сразу следующий трек");
        Ui.Tip(share, "Поделиться — скопировать ссылку на трек");
        Ui.Tip(more, "Меню");
        foreach (IconButton b in new[] { like, dislike, share, sound, more }) { b.Opacity = 0; actions.Children.Add(b); }
        rail.Children.Add(actions);
        controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 2, 0) };
        Grid.SetRow(controls, 2);
        prev = new IconButton(Ui.Prev, 34, 14, false);
        play = new IconButton(Ui.Play, 40, 15, true);
        next = new IconButton(Ui.Next, 34, 14, false);
        play.Margin = new Thickness(4, 0, 4, 0);
        controls.Children.Add(prev); controls.Children.Add(play); controls.Children.Add(next);
        rail.Children.Add(controls);
        player.Children.Add(rail);
        card.Children.Add(player);

        // ---- вход по QR ----
        login = new Grid { Margin = new Thickness(Pad), Visibility = Visibility.Collapsed };
        login.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        login.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        login.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Border qrBox = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(12), Width = QrSize, Height = QrSize };
        qr = new Image { Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        qrBox.Child = qr;
        login.Children.Add(qrBox);
        StackPanel lt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(lt, 2);
        TextBlock lTitle = Ui.Label("Вход в Яндекс", 15, Ui.White, FontWeights.SemiBold, Ui.Display);
        lTitle.TextWrapping = TextWrapping.Wrap;
        loginLine = Ui.Label("Наведите камеру телефона на код и подтвердите вход в Яндекс ID", 12.5, Ui.Dim, FontWeights.Normal, Ui.Text);
        loginLine.TextWrapping = TextWrapping.Wrap;
        loginLine.Margin = new Thickness(0, 6, 0, 0);
        loginLink = Ui.Label("Войти в браузере", 12, Ui.Faint, FontWeights.Normal, Ui.Text);
        loginLink.TextDecorations = TextDecorations.Underline;
        loginLink.Margin = new Thickness(0, 8, 0, 0);
        loginLink.Cursor = Cursors.Hand;
        loginLink.MouseEnter += (s, e) => loginLink.Foreground = Ui.White;
        loginLink.MouseLeave += (s, e) => loginLink.Foreground = Ui.Faint;
        loginLink.MouseLeftButtonUp += (s, e) => { e.Handled = true; Task.Run(() => Station.OpenLogin()); };
        loginLink.MouseLeftButtonDown += (s, e) => e.Handled = true;
        loginState = Ui.Label("", 11.5, Ui.Faint, FontWeights.Normal, Ui.Text);
        loginState.TextWrapping = TextWrapping.Wrap;
        loginState.Margin = new Thickness(0, 8, 0, 0);
        lt.Children.Add(lTitle); lt.Children.Add(loginLine); lt.Children.Add(loginLink); lt.Children.Add(loginState);
        login.Children.Add(lt);
        card.Children.Add(login);
        moreLogin = new IconButton(Ui.More, 26, 12, false);
        moreLogin.HorizontalAlignment = HorizontalAlignment.Right;
        moreLogin.VerticalAlignment = VerticalAlignment.Top;
        moreLogin.Margin = new Thickness(0, 5, 6, 0);
        moreLogin.Opacity = 0;
        moreLogin.Visibility = Visibility.Collapsed;
        card.Children.Add(moreLogin);

        // ---- всплывающая подсказка: «ссылка скопирована» и ошибки ----
        toast = new Border
        {
            CornerRadius = new CornerRadius(14), Background = Ui.Brush(0xEB, 0x12, 0x14, 0x19), BorderBrush = Ui.Brush(0x2E, 255, 255, 255),
            BorderThickness = new Thickness(1), Padding = new Thickness(11, 6, 13, 7), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false
        };
        StackPanel tp = new StackPanel { Orientation = Orientation.Horizontal };
        toastGlyph = Ui.Label(Ui.Check, 12, Ui.White, FontWeights.Normal, Ui.Icons);
        toastGlyph.VerticalAlignment = VerticalAlignment.Center;
        toastGlyph.Margin = new Thickness(0, 1, 7, 0);
        toastText = Ui.Label("", 12.5, Ui.White, FontWeights.SemiBold, Ui.Text);
        toastText.TextWrapping = TextWrapping.Wrap;
        tp.Children.Add(toastGlyph); tp.Children.Add(toastText);
        toast.Child = tp;
        card.Children.Add(toast);

        Content = root;

        prev.Click += () => Send("prev", 0);
        next.Click += () => Send("next", 0);
        play.Click += () =>
        {
            last.Playing = !last.Playing;   // сразу меняем значок, колонка подтвердит через мгновение
            play.Glyph = last.Playing ? Ui.Pause : Ui.Play;
            Send(last.HasTrack ? "playpause" : "play", 0);
        };
        like.Click += () => Rate(true);
        dislike.Click += () => Rate(false);
        share.Click += ShowShare;
        sound.Click += ShowVolume;
        more.Click += () => ShowMenu(more);
        moreLogin.Click += () => ShowMenu(moreLogin);
        openIcon.MouseEnter += (s, e) => openIcon.Foreground = Ui.White;
        openIcon.MouseLeave += (s, e) => openIcon.Foreground = Ui.Faint;
        openIcon.MouseLeftButtonDown += (s, e) => e.Handled = true;
        openIcon.MouseLeftButtonUp += (s, e) => { e.Handled = true; OpenTrack(); };
        seek.Moved += () => tCur.Text = Time(seek.Frac * last.Duration);
        seek.Seek += f =>
        {
            double pos = f * last.Duration;
            clockPos = pos; clockAt = DateTime.UtcNow;
            Send("seek", pos);
        };
        card.MouseLeftButtonDown += (s, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            if (taskbar) { DragBar(); if (Moved != null) Moved(); return; }
            dragging = true;
            try { DragMove(); } catch { }
            UpdateSide();
            dragging = false;
            if (docked) Dock(Home);
            if (Moved != null) Moved();
        };
        card.MouseRightButtonUp += (s, e) => { e.Handled = true; ShowMenu(null); };
        card.MouseWheel += (s, e) =>
        {
            if (taskbar) Wheel(e.Delta);
            else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) Zoom(scale + Math.Sign(e.Delta) * 0.1);
            else Wheel(e.Delta);
        };
        card.MouseEnter += (s, e) => { Hover(true); Unfold(true); };
        card.MouseMove += (s, e) => { if (overlay && !open) Unfold(true); };
        card.MouseLeave += (s, e) => Hover(false);
        MouseEnter += (s, e) => { hovered = true; ApplyFade(true); };
        MouseLeave += (s, e) => { hovered = false; ApplyFade(true); };
        SizeChanged += (s, e) => { KeepCorner(); UpdateSide(); };
        LocationChanged += (s, e) => UpdateSide();
        /* место из настроек — это место обложки: ставим оверлей, когда окно уже на экране */
        /* Loaded приходит ещё до того, как программа поставила окно на сохранённое место, — встраиваемся
           чуть позже, иначе запомнится временное место за экраном */
        Loaded += (s, e) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (Folding && !docked) Dock(new Point(Left, Top));
            if (taskbar && !barDocked) { floating = new Point(Left, Top); DockBar(); }
            UpdateSide();
        }), DispatcherPriority.Background);
        /* размер — за края и углы, пропорции сохраняются */
        card.PreviewMouseMove += (s, e) =>
        {
            if (dragEdge != 0) Resize(e);
            else card.Cursor = taskbar || (Folding && !open) ? null : EdgeCursor(EdgeAt(e.GetPosition(card)));
        };
        card.MouseLeave += (s, e) => { if (dragEdge == 0) card.Cursor = null; };
        card.PreviewMouseLeftButtonDown += (s, e) =>
        {
            int edge = taskbar || (Folding && !open) ? 0 : EdgeAt(e.GetPosition(card));
            if (edge == 0) return;
            e.Handled = true;
            dragEdge = edge; dragScale = scale;
            dragFrom = ScreenPoint(e);
            dragRect = new Rect(Left, Top, ActualWidth, ActualHeight);
            card.CaptureMouse();
        };
        card.PreviewMouseLeftButtonUp += (s, e) =>
        {
            if (dragEdge == 0) return;
            e.Handled = true;
            card.ReleaseMouseCapture();
        };
        card.LostMouseCapture += (s, e) =>
        {
            if (dragEdge == 0) return;
            dragEdge = 0;
            Saved();
        };
        /* код устарел — клик по панели входа просит новый (раньше, чем окно начнёт перетаскиваться) */
        login.MouseLeftButtonDown += (s, e) => { if (last.Note == "expired" && last.Link.Length == 0) { e.Handled = true; AskLogin(true); } };
        /* ссылку на Яндекс Музыку можно перетащить прямо на виджет — она заиграет на Станции */
        card.AllowDrop = true;
        card.DragOver += (s, e) =>
        {
            e.Handled = true;
            e.Effects = MusicLink.Parse(DroppedText(e.Data)) != null ? e.AllowedEffects & (DragDropEffects.Copy | DragDropEffects.Link) : DragDropEffects.None;
        };
        card.Drop += (s, e) =>
        {
            e.Handled = true;
            string dropped = DroppedText(e.Data);
            /* сначала отпускаем браузер, из которого тащили */
            Dispatcher.BeginInvoke(new Action(() => { Activate(); PlayFrom(dropped); }), DispatcherPriority.Background);
        };
        KeyDown += (s, e) =>
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl && (e.Key == Key.OemPlus || e.Key == Key.Add)) Zoom(scale + 0.1);
            else if (ctrl && (e.Key == Key.OemMinus || e.Key == Key.Subtract)) Zoom(scale - 0.1);
            else if (ctrl && (e.Key == Key.D0 || e.Key == Key.NumPad0)) Zoom(1);
            else if (ctrl && e.Key == Key.V) PlayClipboard();
            else if (e.Key == Key.Space || e.Key == Key.MediaPlayPause) play.PerformClick();
            else if (e.Key == Key.Right) Send("next", 0);
            else if (e.Key == Key.Left) Send("prev", 0);
            else if (e.Key == Key.Up) Wheel(120);
            else if (e.Key == Key.Down) Wheel(-120);
            else return;
            e.Handled = true;
        };

        /* раз в 200 мс: состояние колонки и позиция (полоса движется на доли пикселя — чаще не нужно) */
        poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        poll.Tick += (s, e) => { Apply(Sources.Snap()); Tick(); };
        volHide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
        volHide.Tick += (s, e) => { volHide.Stop(); Ui.Fade(volPill, 0, 250); };
        toastHide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        toastHide.Tick += (s, e) => { toastHide.Stop(); Ui.Fade(toast, 0, 300); };
        LayoutGlow();
        ShowState(new Snapshot { Phase = "search" });
    }

    public void Start() { poll.Start(); Apply(Sources.Snap()); }

    // ---------- обычный и мини-вид ----------
    public void SetMini(bool on, bool save)
    {
        if (on) { LeaveOverlay(); LeaveTaskbar(); }
        mini = on;
        ShowState(last);
        if (save) Saved();
    }

    public void SetOverlay(bool on, bool save)
    {
        if (on == overlay) return;
        if (on)
        {
            LeaveTaskbar();
            /* обложка остаётся у того угла, ближе к которому стояло окно */
            Point cover = new Point(Left, Top);
            if (IsLoaded)
            {
                Rect area = WorkArea();
                if (Left + ActualWidth / 2 > area.Left + area.Width / 2) cover.X = Left + ActualWidth - Art * scale;
                if (Top + ActualHeight / 2 > area.Top + area.Height / 2) cover.Y = Top + ActualHeight - Art * scale;
            }
            mini = false;
            overlay = true; open = false; docked = false; mirrored = false; reveal = revealTo = 0;
            Topmost = true;   // оверлей без «поверх всех окон» не имеет смысла
            if (TopmostChanged != null && save) TopmostChanged(true);
            ShowState(last);
            if (IsLoaded) Dock(cover);
        }
        else
        {
            LeaveOverlay();
            ShowState(last);
        }
        SyncGlass();
        if (save) Saved();
    }

    void LeaveOverlay()
    {
        if (!overlay) return;
        if (watch != null) watch.Stop();
        StopAnimation();
        bool placed = docked;
        Point cover = Home;
        overlay = false; open = false; docked = false; mirrored = false; reveal = revealTo = 0;
        DrawReveal();
        /* окно оверлея шире обложки на поле — возвращаем обычное окно туда, где стояла обложка */
        if (placed) { Left = cover.X; Top = cover.Y; }
    }

    // место обложки в покое — оно и запоминается
    Point? moving;                 // оверлей переезжает: это место обложки, куда он встаёт
    public Point Home { get { return moving.HasValue ? moving.Value : taskbar && barDocked ? floating : docked ? new Point(Left + CoverX * scale, Top + Pad * scale) : new Point(Left, Top); } }

    double CoverX { get { return mirrored ? MiniW - Pad - Art : Pad; } }

    /* ставит обложку в заданную точку экрана: в правой половине панель раскрывается влево, в левой — вправо.
       У самого края обложка отодвигается на ширину поля, чтобы раскрытая панель не уехала за экран */
    void Dock(Point cover)
    {
        double sx = SystemParameters.VirtualScreenLeft, sy = SystemParameters.VirtualScreenTop;
        cover.X = Clamp(cover.X, sx + Pad * scale, sx + SystemParameters.VirtualScreenWidth - (Art + Pad) * scale);
        cover.Y = Clamp(cover.Y, sy + Pad * scale, sy + SystemParameters.VirtualScreenHeight - (Art + Pad) * scale);
        Rect area = WorkArea();
        bool side = cover.X + Art * scale / 2 > area.Left + area.Width / 2;
        bool flipped = docked && side != mirrored;
        if (side != mirrored) { mirrored = side; ShowState(last); }
        UpdateLayout();
        /* пока окно переезжает, отвечаем местом обложки, куда оно встаёт, — именно это и сохраняется */
        moving = cover;
        Left = cover.X - CoverX * scale; Top = cover.Y - Pad * scale;
        docked = true;
        moving = null;
        if (flipped && open && IsVisible)
        {
            reveal = revealFrom = 0; revealTo = 1;
            clock.Restart();
            if (!animating) { animating = true; CompositionTarget.Rendering += Step; }
        }
        DrawReveal();
    }

    // раскрыть или свернуть оверлей
    public void Unfold(bool on)
    {
        if (!Folding || !docked || open == on) return;
        open = on;
        ShowState(last);
        revealFrom = reveal; revealTo = on ? 1 : 0;
        clock.Restart();
        if (!animating) { animating = true; CompositionTarget.Rendering += Step; }
        if (!on) { cardHover = false; Hover(false); return; }
        Hover(true);
        away = 0;
        if (watch == null)
        {
            watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            watch.Tick += (s, e) => FoldWhenAway();
        }
        watch.Start();
    }

    // кадр анимации — вместе с отрисовкой экрана
    void Step(object sender, EventArgs e)
    {
        /* прерванная на полпути анимация идёт оставшуюся часть пути и за меньшее время */
        double ms = (revealTo > revealFrom ? OpenMs : CloseMs) * Math.Max(0.35, Math.Abs(revealTo - revealFrom));
        double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / ms);
        double ease = 1 - Math.Pow(1 - t, 3);
        reveal = revealFrom + (revealTo - revealFrom) * ease;
        if (t >= 1)
        {
            reveal = revealTo;
            StopAnimation();
            if (!open && watch != null) watch.Stop();
        }
        DrawReveal();
    }

    void StopAnimation()
    {
        if (!animating) return;
        animating = false;
        CompositionTarget.Rendering -= Step;
    }

    static double Mix(double a, double b, double t) { return a + (b - a) * t; }

    // всё, что зависит от того, насколько раскрыта панель: видимая область, рамка, проявление текста и свечения
    void DrawReveal()
    {
        bool part = Folding;
        double t = part ? reveal : 1;
        if (part)
        {
            shown = new Rect(Mix(CoverX, 0, t), Mix(Pad, 0, t), Mix(Art, MiniW, t), Mix(Art, FullH, t));
            shownRadius = Mix(Math.Min(radius, 12), radius, t);
            frame.Margin = new Thickness(shown.X, shown.Y, Math.Max(0, MiniW - shown.Right), Math.Max(0, FullH - shown.Bottom));
        }
        else frame.Margin = new Thickness(0);
        /* текст проявляется, когда панели уже есть где его показать */
        double words = Clamp((t - 0.3) / 0.7, 0, 1);
        textBox.Opacity = words;
        textBox.RenderTransform = part && words < 1 ? new TranslateTransform((mirrored ? 10 : -10) * (1 - words), 0) : Transform.Identity;
        textBox.IsHitTestVisible = !part || open;
        glowLayer.Opacity = t * GlowShare;
        moreLogin.IsHitTestVisible = !part || open;
        ApplyCorners();
    }

    /* сворачиваемся, когда мышь ушла: по MouseLeave нельзя — он приходит и пока окно меняет размер.
       Не сворачиваемся, пока открыто меню, нажата кнопка мыши или видна подсказка */
    void FoldWhenAway()
    {
        bool busy = (menu != null && menu.IsOpen) || System.Windows.Forms.Control.MouseButtons != System.Windows.Forms.MouseButtons.None || toastHide.IsEnabled;
        if (busy || CursorInside()) { away = 0; return; }
        if (++away >= 3) Unfold(false);
    }

    bool CursorInside()
    {
        if (PresentationSource.FromVisual(this) == null) return false;
        System.Drawing.Point p = System.Windows.Forms.Cursor.Position;
        Point a = PointToScreen(new Point(0, 0)), b = PointToScreen(new Point(ActualWidth, ActualHeight));
        return p.X >= a.X && p.X < b.X && p.Y >= a.Y && p.Y < b.Y;
    }

    /* в правой половине экрана обложка встаёт к правому краю, в левой — к левому */
    void UpdateSide()
    {
        if (taskbar || hwnd == IntPtr.Zero || !IsVisible || Left <= -9000 || Top <= -9000 || ActualWidth <= 0) return;
        /* раскрытую панель оверлея тащат — она остаётся под мышью, а обложка и кнопки меняются местами.
           В остальное время сторону оверлея решает Dock */
        if (overlay && !(dragging && open && docked)) return;
        Rect area = WorkArea();
        double middle = area.Left + area.Width / 2, at = Left + ActualWidth / 2;
        bool side = at > middle + (mirrored ? -24 : 24);   // у самой середины не мечемся туда-сюда
        if (side == mirrored) return;
        Point[] before = Spots();
        mirrored = side;
        ShowState(last);
        if (overlay) DrawReveal();
        Slide(before);
    }

    // для снимков без экрана
    public void Mirror() { mirrored = true; ShowState(last); }

    /* кнопки те же самые, они только переезжают. Экран входа с QR-кодом всегда обычной ширины */
    void ApplyView(bool linking)
    {
        bool compact = Compact, flip = mirrored && !linking, fixedSize = overlay && !linking;
        double width = linking ? CardW : compact ? MiniW : CardW;
        if (card.Width != width)
        {
            if (!overlay || linking) KeepEdge();
            card.Width = width;
        }
        card.Height = fixedSize ? FullH : double.NaN;
        toastText.MaxWidth = width - 70;
        if (compact != compactApplied)
        {
            compactApplied = compact;
            actions.Children.Clear(); controls.Children.Clear();
            rail.Children.Remove(controls); textBox.Children.Remove(controls);
            if (compact)
            {
                foreach (IconButton b in new[] { dislike, prev, play, next, like }) controls.Children.Add(b);
                textBox.Children.Add(controls);
                Grid.SetRow(controls, 3);
                controls.HorizontalAlignment = HorizontalAlignment.Center;
                controls.Margin = new Thickness(0, 0, 0, -2);
                controls.LayoutTransform = new ScaleTransform(0.8, 0.8);
            }
            else
            {
                foreach (IconButton b in new[] { like, dislike, share, sound, more }) actions.Children.Add(b);
                foreach (IconButton b in new[] { prev, play, next }) controls.Children.Add(b);
                rail.Children.Add(controls);
                Grid.SetRow(controls, 2);
                controls.HorizontalAlignment = HorizontalAlignment.Right;
                controls.Margin = new Thickness(0, 0, 2, 0);
                controls.LayoutTransform = Transform.Identity;
            }
            rail.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            artist.Margin = new Thickness(0, compact ? 0 : 2, 0, 0);
            /* в мини-виде шрифт чуть меньше, чтобы между исполнителем и кнопками оставался зазор */
            title.FontSize = compact ? 14 : 15;
            artist.FontSize = compact ? 11.5 : 12.5;
            foreach (IconButton b in new[] { like, dislike }) Ui.Show(b, compact || cardHover ? 1 : 0);
            likeShown = compact || cardHover;
        }

        int key = (compact ? 1 : 0) | (fixedSize ? 2 : 0) | (flip ? 4 : 0);
        if (key == layoutKey) return;
        layoutKey = key;
        /* в мини-виде рядом с названием — место под «⋯», а само оно выше, чтобы вместить кнопки */
        titleBox.Margin = new Thickness(compact && flip ? 22 : 0, compact ? -3 : 3, compact && !flip ? 20 : 0, 0);
        /* в зеркальном мини «⋯» слева — исполнитель отступает вместе с названием */
        artist.Margin = new Thickness(compact && flip ? 22 : 0, compact ? 0 : 2, 0, 0);
        moreLogin.HorizontalAlignment = flip ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        moreLogin.Margin = new Thickness(flip ? 6 : 0, 5, flip ? 0 : 6, 0);
        /* обычно: обложка | отступ | текст | кнопки; зеркально: кнопки | текст | отступ | обложка */
        GridLength fill = new GridLength(1, GridUnitType.Star), cover = new GridLength(Art), gap = new GridLength(12), own = GridLength.Auto;
        GridLength[] widths = flip ? new[] { own, fill, gap, cover } : new[] { cover, gap, fill, own };
        for (int i = 0; i < 4; i++) player.ColumnDefinitions[i].Width = widths[i];
        Grid.SetColumn(art, flip ? 3 : 0);
        Grid.SetColumn(textBox, flip ? 1 : 2);
        Grid.SetColumn(rail, flip ? 0 : 3);
        rail.Margin = new Thickness(flip ? 0 : 8, 0, flip ? 8 : 0, 0);
        actions.HorizontalAlignment = flip ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        if (!compact) { controls.HorizontalAlignment = flip ? HorizontalAlignment.Left : HorizontalAlignment.Right; controls.Margin = new Thickness(flip ? 2 : 0, 0, flip ? 0 : 2, 0); }
        LayoutGlow();
        DrawReveal();
    }

    // ---------- свечение обложки ----------
    static Border GlowBox()
    {
        Image i = new Image { Stretch = Stretch.UniformToFill };
        i.Effect = new BlurEffect { Radius = 34, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
        RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.LowQuality);
        return new Border { Child = i, Opacity = 0 };
    }

    // круг с центром в обложке: внутри — размытая обложка, к краю радиуса — прозрачно
    void LayoutGlow()
    {
        glowLayer.Visibility = glow > 0 ? Visibility.Visible : Visibility.Collapsed;
        double size = Art + glow * 2, c = Pad + Art / 2, inner = Art / size;
        double cx = mirrored ? card.Width - c : c;
        RadialGradientBrush mask = new RadialGradientBrush();
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(235, 0, 0, 0), inner));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(105, 0, 0, 0), inner + (1 - inner) * 0.45));
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
        mask.Freeze();
        foreach (Border b in new[] { glowA, glowB })
        {
            b.Width = b.Height = size;
            Canvas.SetLeft(b, cx - size / 2);
            Canvas.SetTop(b, c - size / 2);
            b.OpacityMask = mask;
        }
    }

    void SetGlow(double r, bool save)
    {
        glow = r < 4 ? 0 : Clamp(r, 0, MaxGlow);
        LayoutGlow();
        if (save) Saved();
    }

    static TextBlock TimeLabel()
    {
        TextBlock t = Ui.Label("0:00", 11, Ui.Faint, FontWeights.Normal, Ui.Text);
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        t.VerticalAlignment = VerticalAlignment.Center;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    static string Time(double s)
    {
        if (!(s > 0)) s = 0;
        int t = (int)s;
        return t / 60 + ":" + (t % 60).ToString("00");
    }

    static double Clamp(double v, double lo, double hi) { return Math.Max(lo, Math.Min(hi, v)); }

    // команда уходит тому, что сейчас показано: колонке или плееру на компьютере
    void Send(string c, double v)
    {
        string source = last.Source;
        Task.Run(() => Sources.Command(source, c, v));
    }

    // ---------- состояние ----------
    void Apply(Snapshot s)
    {
        if ((s.Phase == "unlinked" || s.Phase == "login") && s.Link.Length == 0 && s.Note != "expired") AskLogin(false);
        if (s.HasTrack)
        {
            string id = s.Id.Length > 0 ? s.Id : s.Title;
            double cur = ClockNow();
            double diff = s.Progress - cur;
            clockPos = id != clockId || !s.Playing || !clockPlaying || Math.Abs(diff) > 1.5 ? s.Progress : cur + diff * 0.15;
            clockAt = DateTime.UtcNow; clockPlaying = s.Playing; clockId = id;
            if (s.Cover != coverUri) LoadCover(s.Cover);
            /* ссылку на новый трек узнаём заранее — «поделиться» и «открыть» срабатывают сразу */
            if (s.CanRate && s.Id != linkId)
            {
                linkId = s.Id;
                string tid = s.Id, q = s.Artist + " " + s.Title;
                Task.Run(() => Station.Link(tid, q));
            }
        }
        if (s.Source != last.Source) { volAt = DateTime.MinValue; volSent = -1; }   // у нового источника своя громкость
        if (volume < 0 || (DateTime.UtcNow - volAt).TotalSeconds > 1.5) volume = s.Volume;
        ShowState(s);
        last = s;
    }

    void ShowState(Snapshot s)
    {
        bool linking = s.Phase == "unlinked" || s.Phase == "login";
        player.Visibility = linking ? Visibility.Collapsed : Visibility.Visible;
        login.Visibility = linking ? Visibility.Visible : Visibility.Collapsed;
        moreLogin.Visibility = linking || Compact ? Visibility.Visible : Visibility.Collapsed;
        if (ApplyBar(linking, s)) { redock = false; return; }
        ApplyView(linking);
        if (overlay && linking) { redock = true; docked = false; DrawReveal(); }
        else if (redock)
        {
            /* вошли — оверлей снова становится обложкой там, где стояло окно входа */
            redock = false;
            Dispatcher.BeginInvoke(new Action(() => { if (overlay && !docked) Dock(new Point(Left, Top)); }));
        }
        if (linking)
        {
            if (s.Link.Length > 0 && s.Link != qrLink) { qrLink = s.Link; qr.Source = QrImage(s.Link, QrSize - 12, VisualTreeHelper.GetDpi(this).PixelsPerDip * scale); }
            qr.Opacity = s.Link.Length > 0 ? 1 : 0.15;
            loginState.Text = s.Link.Length > 0 ? "Ждём подтверждения…"
                : s.Note == "expired" ? "Код устарел — нажмите здесь, чтобы получить новый"
                : s.Note == "relogin" ? "Вход устарел — войдите ещё раз"
                : s.Note.Length > 0 ? "Не получается: " + s.Note : "Готовлю код для входа…";
            loginLink.Visibility = s.Link.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        bool track = s.HasTrack;
        controls.Visibility = sound.Visibility = s.Phase == "connected" ? Visibility.Visible : Visibility.Collapsed;
        sound.Glyph = volume == 0 ? Ui.Mute : Ui.Volume;
        prev.Visibility = next.Visibility = track ? Visibility.Visible : Visibility.Collapsed;
        progressRow.Visibility = Compact ? Visibility.Collapsed : track && s.Duration > 0 ? Visibility.Visible : Visibility.Hidden;
        if (track)
        {
            title.Text = s.Title;
            artist.Text = s.Artist;
            play.Glyph = s.Playing ? Ui.Pause : Ui.Play;
            tDur.Text = Time(s.Duration);
        }
        else
        {
            if (coverUri.Length > 0) { coverUri = ""; ClearCover(); }
            play.Glyph = Ui.Play;
            if (s.Phase == "idle")
            {
                title.Text = "Включите музыку";
                artist.Text = s.Note == "relogin" ? "Вход в Яндекс устарел — войдите снова из меню" : Compact ? "Spotify, браузер и другие" : "Spotify, Яндекс Браузер или другой плеер";
            }
            else if (s.Phase == "connected")
            {
                title.Text = s.Name.Length > 0 ? s.Name : "Яндекс Станция";
                artist.Text = "Ничего не играет — «Алиса, включи музыку»";
            }
            else
            {
                title.Text = s.Phase == "connecting" ? "Подключаюсь к колонке…" : "Ищу Станцию в сети…";
                artist.Text = s.Note.Length > 0 ? char.ToUpper(s.Note[0]) + s.Note.Substring(1) : "Компьютер и колонка должны быть в одной сети";
            }
        }
        artGlyph.Text = track || s.Phase == "connected" || s.Phase == "idle" ? Ui.Note : Ui.Speaker;
        ShowRate(s);
    }

    // лайк и дизлайк: значок из библиотеки Яндекс Музыки, а сразу после нажатия — то, что нажали
    void ShowRate(Snapshot s)
    {
        bool can = s.HasTrack && s.CanRate;
        liked = s.Liked; disliked = s.Disliked;
        if (s.Id == rateId && (DateTime.UtcNow - rateAt).TotalSeconds < 5) { liked = rateLike; disliked = rateDislike; }
        Visibility v = can ? Visibility.Visible : Visibility.Collapsed;
        share.Visibility = openIcon.Visibility = v;
        /* в мини-виде место под лайк и дизлайк остаётся и без них, чтобы плей не прыгал */
        like.Visibility = dislike.Visibility = !can && Compact ? Visibility.Hidden : v;
        like.Glyph = liked ? Ui.HeartFill : Ui.Heart;
        like.GlyphBrush = liked ? Ui.Love : Ui.White;
        dislike.GlyphBrush = disliked ? Ui.Love : Ui.White;
        /* в покое из всех значков видно только красное сердце у любимого трека */
        bool show = Compact || cardHover || (can && liked);
        if (show != likeShown) { likeShown = show; Ui.Fade(like, show ? 1 : 0, show ? 150 : 300); }
    }

    void Hover(bool on)
    {
        cardHover = on;
        foreach (UIElement el in new UIElement[] { dislike, share, sound, more, moreLogin, openIcon }) Ui.Fade(el, on || (Compact && el == dislike) ? 1 : 0, on ? 150 : 300);
        ShowRate(last);
    }

    void AskLogin(bool force)
    {
        if (!force && (DateTime.UtcNow - loginAsked).TotalSeconds < 10) return;
        loginAsked = DateTime.UtcNow;
        Task.Run(() => { try { Station.StartLogin(); } catch { } });
    }

    double ClockNow() { return clockPos + (clockPlaying ? (DateTime.UtcNow - clockAt).TotalSeconds : 0); }

    // каждый кадр: плавная позиция
    void Tick()
    {
        if (!last.HasTrack || last.Duration <= 0) return;
        double p = Math.Min(ClockNow(), last.Duration);
        seek.Set(p / last.Duration);
        if (!seek.Dragging) tCur.Text = Time(p);
    }

    // ---------- громкость колесом и стрелками ----------
    void Wheel(int delta)
    {
        if (last.Phase != "connected" || volume < 0) return;
        SetVolume(Math.Round((volume + Math.Sign(delta) * 0.1) * 10) / 10);
        volText.Text = Ui.Percent(volume);
        Ui.Fade(volPill, 1, 120);
        volHide.Stop(); volHide.Start();
    }

    void SetVolume(double v)
    {
        volume = Clamp(v, 0, 1);
        volAt = DateTime.UtcNow;
        sound.Glyph = volume == 0 ? Ui.Mute : Ui.Volume;
        if (Math.Abs(volume - volSent) > 0.001) { volSent = volume; Send("volume", volume); }
    }

    // кнопка громкости: шкала. У плеера на компьютере это регулятор приложения в микшере Windows
    void ShowVolume()
    {
        if (last.Phase != "connected" || volume < 0) { Toast("Громкость появится, когда плеер зазвучит", false); return; }
        OpenPopup(MenuBox(VolumeRow()), sound);
    }

    UIElement VolumeRow()
    {
        string source = last.Source;
        StackPanel p = new StackPanel { Width = 220, Margin = new Thickness(12, 6, 12, 6) };
        Grid head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock val = Ui.Label(Ui.Percent(Math.Max(0, volume)), 12.5, Ui.Dim, FontWeights.SemiBold, Ui.Text);
        Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
        Grid.SetColumn(val, 1);
        head.Children.Add(Ui.Label("Громкость", 13, Ui.White, FontWeights.Normal, Ui.Text)); head.Children.Add(val);
        SeekBar bar = new SeekBar { Margin = new Thickness(0, 3, 0, 0) };
        bar.Set(volume);
        DateTime sent = DateTime.MinValue;
        /* пока тянут, шлём не чаще десяти раз в секунду; отпустили — точное значение. Пока открыта
           шкала, источник может смениться — тогда чужую громкость не трогаем */
        bar.Moved += () =>
        {
            val.Text = Ui.Percent(bar.Frac);
            if (last.Source != source || (DateTime.UtcNow - sent).TotalMilliseconds < 100) return;
            sent = DateTime.UtcNow;
            SetVolume(Math.Round(bar.Frac, 2));
        };
        bar.Seek += f => { if (last.Source == source) SetVolume(Math.Round(f, 2)); val.Text = Ui.Percent(f); };
        TextBlock hint = Ui.Label(source.Length > 0 ? Players.Title(source) + " в микшере Windows" : "Яндекс Станция", 11, Ui.Faint, FontWeights.Normal, Ui.Text);
        hint.Margin = new Thickness(0, 1, 0, 0);
        p.Children.Add(head); p.Children.Add(bar); p.Children.Add(hint);
        return p;
    }

    // ---------- лайк, дизлайк, ссылка ----------
    void Rate(bool isLike)
    {
        if (!last.HasTrack || !last.CanRate) return;
        string id = last.Id, source = last.Source;
        /* лайк снимает дизлайк и наоборот — как в самой Музыке */
        bool nl = isLike ? !liked : !disliked ? false : liked;
        bool nd = isLike ? (!liked ? false : disliked) : !disliked;
        bool on = isLike ? nl : nd;
        rateId = id; rateLike = nl; rateDislike = nd; rateAt = DateTime.UtcNow;
        ShowRate(last);
        if (on) (isLike ? like : dislike).Pulse();
        Task.Run(() =>
        {
            bool ok = Station.Rate(id, isLike ? "likes" : "dislikes", on);
            if (ok && on && !isLike) Sources.Command(source, "next", 0);   // дизлайк — сразу следующий трек
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ok)
                {
                    Toast(isLike ? (on ? "Добавлено в «Мне нравится»" : "Убрано из «Мне нравится»")
                                 : (on ? "Не нравится — включаю следующий" : "Дизлайк снят"), true);
                    return;
                }
                rateAt = DateTime.MinValue;
                ShowRate(last);
                Toast("Яндекс Музыка не ответила — попробуйте ещё раз", false);
            }));
        });
    }

    // «Поделиться»: скопировать ссылку или сразу отправить в мессенджер
    void ShowShare()
    {
        if (!last.HasTrack || !last.CanRate) return;
        string id = last.Id, q = last.Artist + " " + last.Title;
        string text = last.Artist.Length > 0 ? last.Artist + " — " + last.Title : last.Title;
        StackPanel items = new StackPanel();
        items.Children.Add(MenuItem("Скопировать ссылку", null, () => WithLink(id, q, Copy)));
        items.Children.Add(MenuItem("Отправить в Telegram", null, () => WithLink(id, q, link =>
            Station.Open("https://t.me/share/url?url=" + Uri.EscapeDataString(link) + "&text=" + Uri.EscapeDataString(text)))));
        items.Children.Add(MenuItem("Отправить во ВКонтакте", null, () => WithLink(id, q, link =>
            Station.Open("https://vk.com/share.php?url=" + Uri.EscapeDataString(link)))));
        items.Children.Add(MenuItem("Отправить в WhatsApp", null, () => WithLink(id, q, link =>
            Station.Open("https://wa.me/?text=" + Uri.EscapeDataString(text + " " + link)))));
        OpenPopup(MenuBox(items), share);
    }

    void WithLink(string id, string q, Action<string> act)
    {
        Task.Run(() =>
        {
            string link = Station.Link(id, q);
            Dispatcher.BeginInvoke(new Action(() => act(link)));
        });
    }

    // буфер обмена бывает занят другой программой — WPF сам повторяет попытки около секунды
    void Copy(string link)
    {
        try
        {
            Clipboard.SetDataObject(link, true);
            Toast("Ссылка на трек скопирована", true);
            Station.Log("поделиться: ссылка скопирована");
        }
        catch (Exception e)
        {
            Toast("Буфер обмена занят — попробуйте ещё раз", false);
            Station.Log("поделиться: " + e.Message);
        }
    }

    void OpenTrack()
    {
        if (!last.HasTrack || !last.CanRate) return;
        string id = last.Id, q = last.Artist + " " + last.Title;
        Task.Run(() => Station.Open(Station.Link(id, q)));
    }

    void Toast(string text, bool ok)
    {
        toastGlyph.Text = ok ? Ui.Check : Ui.Warning;
        toastText.Text = text;
        Ui.Fade(toast, 1, 140);
        toastHide.Stop(); toastHide.Start();
    }

    // ---------- включить по ссылке ----------
    static string DroppedText(IDataObject data)
    {
        try { return data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string ?? ""; }
        catch { return ""; }
    }

    void PlayClipboard()
    {
        string text;
        try { text = Clipboard.GetText(); }
        catch { Toast("Буфер обмена занят — попробуйте ещё раз", false); return; }
        PlayFrom(text);
    }

    // ссылка сразу уходит на колонку
    void PlayFrom(string text)
    {
        MusicLink link = MusicLink.Parse(text);
        if (link == null) { Toast("Нужна ссылка на Яндекс Музыку", false); return; }
        if (Station.Snap().Phase != "connected") { Toast("Для этого нужна Яндекс Станция", false); return; }
        Task.Run(() =>
        {
            string error = Station.PlayLink(link);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (error == null) Sources.FollowStation();
                Toast(error ?? "Включаю " + link.What + " на Станции", error == null);
            }));
        });
    }

    // ---------- размер и прозрачность ----------
    // скругление рамки, затемнения и свечения; подложка с размытием повторяет его в точках экрана
    void ApplyCorners()
    {
        bool square = hwnd != IntPtr.Zero && (under == null || !under.Ok);   // размыт весь прямоугольник — углы прямые
        if (taskbar && login.Visibility != Visibility.Visible) { card.Clip = null; SyncGlass(); return; }
        bool part = Folding;
        double r = square ? 0 : part ? shownRadius : radius;
        frame.CornerRadius = new CornerRadius(r);
        tint.RadiusX = tint.RadiusY = part ? 0 : r;   // у оверлея углы даёт обрезка по видимой области
        card.Clip = part ? new RectangleGeometry(shown, r, r) : r > 0 ? new RectangleGeometry(new Rect(0, 0, card.ActualWidth, card.ActualHeight), r, r) : null;
        SyncGlass();
    }

    void SetRadius(double r, bool save)
    {
        radius = Math.Round(Clamp(r, 0, MaxRadius));
        ApplyCorners();
        if (save) Saved();
    }

    /* что держать наверху: подложка, над ней виджет. Пока открыто меню или мышь на виджете, не трогаем —
       иначе виджет мог бы закрыть собственное меню или подсказку */
    IntPtr[] OnTop()
    {
        if (!Topmost || !IsVisible || IsMouseOver || (menu != null && menu.IsOpen)) return new IntPtr[0];
        IntPtr glass = under != null && under.Ok ? new WindowInteropHelper(under).Handle : IntPtr.Zero;
        return new[] { glass, hwnd };
    }

    // подложка — окно-владелец виджета: Windows всегда держит виджет над ней
    public void AttachGlass()
    {
        under = new Backdrop { Topmost = Topmost, Clear = clear };
        under.Show();
        if (!under.Ok) { under.Close(); under = null; return; }
        Owner = under;
        LocationChanged += (s, e) => SyncGlass();
        SizeChanged += (s, e) => SyncGlass();
        IsVisibleChanged += (s, e) => { if (IsVisible) { under.Show(); SyncGlass(); } else under.Hide(); };
        Closed += (s, e) => under.Close();
    }

    void SyncGlass()
    {
        if (under == null || !under.Ok || !IsLoaded) return;
        under.Topmost = Topmost;
        Rect whole = new Rect(0, 0, ActualWidth, ActualHeight);
        Rect part = Folding ? new Rect(shown.X * scale, shown.Y * scale, shown.Width * scale, shown.Height * scale) : whole;
        under.Place(new Rect(Left, Top, ActualWidth, ActualHeight), part, (Folding ? shownRadius : radius) * scale);
    }

    void Saved() { if (LookChanged != null) LookChanged(); }

    public void SetLook(double k, double t, double g, double r)
    {
        radius = Math.Round(Clamp(r, 0, MaxRadius));
        glow = Clamp(g, 0, MaxGlow);
        LayoutGlow();
        scale = Math.Round(Clamp(k, MinScale, MaxScale) * 100) / 100;
        zoom.ScaleX = zoom.ScaleY = scale;
        ApplyCorners();
        fade = Clamp(t, 0, MaxFade);
        ApplyFade(false);
    }

    void Zoom(double k)
    {
        k = Math.Round(Clamp(k, MinScale, MaxScale) * 10) / 10;
        if (Math.Abs(k - scale) < 0.001) return;
        KeepEdge();
        scale = k;
        zoom.ScaleX = zoom.ScaleY = k;
        ApplyCorners();
        qrLink = "";   // код входа перерисуется под новый масштаб и останется чётким
        Saved();
    }

    /* растём от ближнего к краю экрана угла: у правого нижнего края окно увеличивается влево и вверх */
    void KeepEdge()
    {
        if (!IsVisible) return;
        Rect area = WorkArea();
        anchorRight = Left + ActualWidth / 2 > area.Left + area.Width / 2;
        anchorBottom = Top + ActualHeight / 2 > area.Top + area.Height / 2;
        anchorX = Left + ActualWidth; anchorY = Top + ActualHeight;
        anchorPending = true;
    }

    void KeepCorner()
    {
        if (!anchorPending) return;
        anchorPending = false;
        if (anchorRight) Left = anchorX - ActualWidth;
        if (anchorBottom) Top = anchorY - ActualHeight;
    }

    Rect WorkArea()
    {
        try
        {
            System.Drawing.Rectangle r = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).WorkingArea;
            Matrix m = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
            return new Rect(m.Transform(new Point(r.Left, r.Top)), m.Transform(new Point(r.Right, r.Bottom)));
        }
        catch { return SystemParameters.WorkArea; }
    }

    // на прозрачном стекле свечение и рамка тают вместе с фоном — это тоже фон
    double GlowShare { get { return clear ? 1 - fade : 1; } }

    public void SetClear(bool on, bool save)
    {
        if (clear == on) return;
        clear = on;
        if (clear && save && fade < 0.05) fade = 0.6;   // включили — прозрачность должна быть видна сразу
        /* без фона под буквами нужна тень, иначе на светлом окне они теряются */
        /* два ореола друг в друге — вместе они держат белый текст читаемым даже на белом */
        foreach (UIElement el in new UIElement[] { player, textBox, rail })
            el.Effect = clear ? new DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 1, Color = Colors.Black } : null;
        if (under != null) under.Clear = clear;
        else if (hwnd != IntPtr.Zero) { if (clear) Glass.Disable(hwnd); else Glass.Enable(hwnd); }
        ApplyFade(false);
        ApplyCorners();
        if (save) Saved();
    }

    void SetFade(double t, bool save)
    {
        fade = Clamp(t, 0, MaxFade);
        ApplyFade(false);
        if (save) Saved();
    }

    // прозрачность — это сколько затемнения поверх размытого фона; текст и кнопки всегда чёткие
    void ApplyFade(bool animate)
    {
        /* матовое стекло под мышью снова плотное; прозрачное остаётся прозрачным — сквозь него и смотрят */
        double to = hovered && !clear ? 1 : 1 - fade;
        frame.Opacity = clear ? 1 - fade * 0.7 : 1;
        glowLayer.Opacity = (Folding ? reveal : 1) * GlowShare;
        if (animate) tint.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(hovered ? 160 : 450)) { EasingFunction = new QuadraticEase() });
        else Ui.Show(tint, to);
    }

    // ---------- размер за края и углы ----------
    int EdgeAt(Point p)
    {
        double w = card.ActualWidth, h = card.ActualHeight, c = Grip * 2.5;
        if (p.X < 0 || p.Y < 0 || p.X > w || p.Y > h) return 0;
        int e = 0;
        if (p.X < Grip) e |= 1; else if (p.X > w - Grip) e |= 2;
        if (p.Y < Grip) e |= 4; else if (p.Y > h - Grip) e |= 8;
        /* у угла хватаемся сразу за оба края, даже если мышь чуть дальше от одного из них */
        if ((e & 3) != 0 && (p.Y < c || p.Y > h - c)) e |= p.Y < c ? 4 : 8;
        if ((e & 12) != 0 && (p.X < c || p.X > w - c)) e |= p.X < c ? 1 : 2;
        return e;
    }

    static Cursor EdgeCursor(int e)
    {
        switch (e)
        {
            case 1: case 2: return Cursors.SizeWE;
            case 4: case 8: return Cursors.SizeNS;
            case 5: case 10: return Cursors.SizeNWSE;
            case 6: case 9: return Cursors.SizeNESW;
            default: return null;
        }
    }

    Point ScreenPoint(MouseEventArgs e)
    {
        Point p = PointToScreen(e.GetPosition(this));
        PresentationSource src = PresentationSource.FromVisual(this);
        return src != null ? src.CompositionTarget.TransformFromDevice.Transform(p) : p;
    }

    void Resize(MouseEventArgs e)
    {
        Point p = ScreenPoint(e);
        double dx = p.X - dragFrom.X, dy = p.Y - dragFrom.Y, w = dragRect.Width, h = dragRect.Height;
        double fx = (dragEdge & 2) != 0 ? (w + dx) / w : (dragEdge & 1) != 0 ? (w - dx) / w : 0;
        double fy = (dragEdge & 8) != 0 ? (h + dy) / h : (dragEdge & 4) != 0 ? (h - dy) / h : 0;
        double f = fx != 0 && fy != 0 ? Math.Max(fx, fy) : fx != 0 ? fx : fy;
        double k = Clamp(dragScale * f, MinScale, MaxScale);
        if (Math.Abs(k - scale) < 0.002) return;
        /* противоположный край стоит на месте */
        anchorRight = (dragEdge & 1) != 0; anchorBottom = (dragEdge & 4) != 0;
        anchorX = dragRect.Right; anchorY = dragRect.Bottom;
        anchorPending = anchorRight || anchorBottom;
        scale = k;
        zoom.ScaleX = zoom.ScaleY = k;
        ApplyCorners();
        qrLink = "";
    }

    // ---------- обложка ----------
    void LoadCover(string uri)
    {
        coverUri = uri;
        if (uri.Length == 0) { ClearCover(); return; }
        Task.Run(() =>
        {
            BitmapImage img = null;
            try
            {
                byte[] b = uri.StartsWith("local:") ? Players.Cover(uri) : Station.Cover(uri, "400x400");
                if (b != null)
                {
                    img = new BitmapImage();
                    img.BeginInit();
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.StreamSource = new MemoryStream(b);
                    img.EndInit();
                    img.Freeze();
                }
            }
            catch { img = null; }
            Dispatcher.BeginInvoke(new Action(() => { if (uri == coverUri && img != null) SetCover(img); }));
        });
    }

    public void SetCover(BitmapSource img)
    {
        Image art = artFront ? artB : artA, artOld = artFront ? artA : artB;
        Border g = artFront ? glowB : glowA, gOld = artFront ? glowA : glowB;
        art.Source = img; ((Image)g.Child).Source = img;
        BarCover(img);
        Panel.SetZIndex(art, 2); Panel.SetZIndex(artOld, 1);
        Panel.SetZIndex(g, 2); Panel.SetZIndex(gOld, 1);
        art.Opacity = 0; g.Opacity = 0;
        Ui.Fade(art, 1, 450); Ui.Fade(g, 1, 650);
        artFront = !artFront;
        seek.Accent = AccentOf(img);
    }

    void ClearCover()
    {
        BarCover(null);
        Ui.Fade(artA, 0, 300); Ui.Fade(artB, 0, 300); Ui.Fade(glowA, 0, 400); Ui.Fade(glowB, 0, 400);
        seek.Accent = Colors.White;
    }

    // цвет полосы: средний цвет обложки, насыщенный и светлый
    static Color AccentOf(BitmapSource img)
    {
        try
        {
            BitmapSource small = new FormatConvertedBitmap(new TransformedBitmap(img, new ScaleTransform(16.0 / img.PixelWidth, 16.0 / img.PixelHeight)), PixelFormats.Bgra32, null, 0);
            int w = small.PixelWidth, h = small.PixelHeight;
            byte[] px = new byte[w * h * 4];
            small.CopyPixels(px, w * 4, 0);
            double r = 0, g = 0, b = 0, wsum = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                double B = px[i] / 255.0, G = px[i + 1] / 255.0, R = px[i + 2] / 255.0;
                double mx = Math.Max(R, Math.Max(G, B)), mn = Math.Min(R, Math.Min(G, B));
                double wgt = 0.05 + (mx - mn) * mx;   // насыщенные и светлые пиксели важнее серых
                r += R * wgt; g += G * wgt; b += B * wgt; wsum += wgt;
            }
            r /= wsum; g /= wsum; b /= wsum;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double hue = 0, sat = max > 0 ? (max - min) / max : 0;
            if (max > min)
            {
                if (max == r) hue = (g - b) / (max - min) % 6;
                else if (max == g) hue = (b - r) / (max - min) + 2;
                else hue = (r - g) / (max - min) + 4;
                hue *= 60; if (hue < 0) hue += 360;
            }
            if (sat < 0.12) return Color.FromRgb(240, 240, 245);
            return FromHsv(hue, Math.Max(0.5, Math.Min(0.85, sat * 1.3)), 0.98);
        }
        catch { return Colors.White; }
    }

    static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c, r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    // код с целым числом экранных пикселей на модуль — чётко на любом масштабе экрана и виджета
    static BitmapSource QrImage(string text, double dip, double pixelsPerDip)
    {
        bool[,] m = Qr.Encode(text);
        int n = m.GetLength(0), quiet = 2, cells = n + quiet * 2;
        int k = Math.Max(2, (int)Math.Floor(dip * pixelsPerDip / cells)), size = cells * k;
        byte[] px = new byte[size * size];
        for (int i = 0; i < px.Length; i++) px[i] = 255;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                if (m[y, x])
                    for (int dy = 0; dy < k; dy++)
                        for (int dx = 0; dx < k; dx++) px[((y + quiet) * k + dy) * size + (x + quiet) * k + dx] = 12;
        BitmapSource b = BitmapSource.Create(size, size, 96 * pixelsPerDip, 96 * pixelsPerDip, PixelFormats.Gray8, null, px, size);
        b.Freeze();
        return b;
    }

    // ---------- меню ----------
    Popup menu;    // открытое меню — общее или «Поделиться»
    void ShowMenu(UIElement anchor) { OpenPopup(BuildMenu(""), anchor); }

    void OpenPopup(Border box, UIElement anchor)
    {
        if (menu != null) menu.IsOpen = false;
        menu = new Popup
        {
            Child = box, AllowsTransparency = true, StaysOpen = false, PopupAnimation = PopupAnimation.Fade,
            PlacementTarget = anchor ?? (UIElement)card, Placement = anchor != null ? PlacementMode.Bottom : PlacementMode.MousePoint
        };
        menu.IsOpen = true;
    }

    /* меню: главная страница и разделы. Раздел открывается в том же окошке, «‹» возвращает назад */
    // правый клик по значку в трее — то же меню у курсора
    public void ShowTrayMenu()
    {
        if (menu != null) menu.IsOpen = false;
        menu = new Popup { Child = BuildMenu(""), AllowsTransparency = true, StaysOpen = false, PopupAnimation = PopupAnimation.Fade, Placement = PlacementMode.MousePoint };
        Popup opened = menu;
        opened.Opened += (s, e) =>
        {
            /* без этого меню из трея не закроется по щелчку мимо него */
            HwndSource source = PresentationSource.FromVisual(opened.Child) as HwndSource;
            if (source != null) SetForegroundWindow(source.Handle);
        };
        menu.IsOpen = true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    public Border BuildMenu(string page)
    {
        Border box = MenuBox(null);
        Fill(box, page);
        return box;
    }

    void Fill(Border box, string page)
    {
        StackPanel items = new StackPanel();
        Snapshot station = Station.Snap();
        bool linked = Sources.Linked(station);
        if (page.Length > 0)
        {
            string name = page == Quick.Wave || page == Quick.Liked ? Quick.Name(page) : page == "view" ? "Вид" : page == "look" ? "Оформление" : page == "source" ? "Источник" : "Настройки";
            items.Children.Add(NavItem("‹  " + name, "", () => Fill(box, "")));
            items.Children.Add(Rule());
        }
        if (page == "view")
        {
            items.Children.Add(MenuItem("Классический", !mini && !overlay && !taskbar, () => { SetTaskbar(false, false); SetMini(false, false); SetOverlay(false, false); UpdateSide(); Saved(); }));
            items.Children.Add(MenuItem("Мини — обложка и кнопки", mini, () => { SetTaskbar(false, false); SetOverlay(false, false); SetMini(true, true); }));
            items.Children.Add(MenuItem("Оверлей — обложка, остальное при наведении", overlay, () => { SetTaskbar(false, false); SetOverlay(true, true); }));
            items.Children.Add(MenuItem("Панель задач — кнопки на панели", Taskbar, () => SetTaskbar(true, true)));
            if (Taskbar) AddScreens(items);
            if (Taskbar) items.Children.Add(Note("На весь экран виджет принимает вид: " + (outside == "overlay" ? "оверлей" : outside == "mini" ? "мини" : "классический")));
        }
        else if (page == "look")
        {
            if (taskbar) items.Children.Add(Note("На панели задач фон — сама панель"));
            else
            {
                items.Children.Add(MenuItem("Фон: матовое стекло", !clear, () => SetClear(false, true)));
                items.Children.Add(MenuItem("Фон: прозрачное стекло", clear, () => SetClear(true, true)));
                items.Children.Add(FadeRow());
                items.Children.Add(GlowRow());
                if (under != null || hwnd == IntPtr.Zero) items.Children.Add(RadiusRow());   // без подложки углы всегда прямые; окна нет — снимок для проверки
                if (Math.Abs(scale - 1) > 0.01)
                    items.Children.Add(MenuItem("Обычный размер (сейчас " + Ui.Percent(scale) + ")", null, () => Zoom(1)));
            }
        }
        else if (page == "source") AddSources(items, linked);
        else if (page == Quick.Wave || page == Quick.Liked) AddWhere(items, page, station);
        else if (page == "settings")
        {
            items.Children.Add(MenuItem("Поверх всех окон", Topmost, () => { Topmost = taskbar || !Topmost; SyncGlass(); if (TopmostChanged != null) TopmostChanged(Topmost); }));
            bool auto = GetAutostart != null && GetAutostart();
            items.Children.Add(MenuItem("Запускать вместе с Windows", auto, () => { if (SetAutostart != null) SetAutostart(!auto); }));
            bool autoUpdate = GetAutoUpdate != null && GetAutoUpdate();
            items.Children.Add(MenuItem("Обновлять автоматически", autoUpdate, () => { if (SetAutoUpdate != null) SetAutoUpdate(!autoUpdate); }));
            items.Children.Add(MenuItem("Проверить обновления (версия " + Updater.Current + ")", null, () => { if (CheckUpdates != null) CheckUpdates(); }));
            items.Children.Add(MenuItem("Что нового в версиях", null, () => Updater.ShowChanges(null)));
            items.Children.Add(Rule());
            if (linked) items.Children.Add(MenuItem("Выйти из аккаунта Яндекса", null, () => Task.Run(() => Station.Logout())));
            else if (Sources.Connecting) items.Children.Add(MenuItem("Отменить вход в Яндекс", null, () => ConnectStation(false)));
            else items.Children.Add(MenuItem("Войти в Яндекс — лайки и Станция…", null, () => ConnectStation(true)));
            /* куда уходят лайки — чтобы не искать их в другом аккаунте Музыки */
            if (linked && station.Account.Length > 0) items.Children.Add(Note("Аккаунт Яндекса: " + station.Account));
        }
        else
        {
            string view = Taskbar ? "панель задач" : overlay ? "оверлей" : mini ? "мини" : "классический";
            string choice = Sources.Choice;
            if (!linked && choice == Sources.StationOnly) choice = Sources.Auto;
            string source = choice == Sources.Auto ? "авто" : choice == Sources.StationOnly ? "Станция" : Players.Title(choice);
            AddQuick(items, box, station);
            items.Children.Add(NavItem("Вид", view, () => Fill(box, "view")));
            items.Children.Add(NavItem("Оформление", "", () => Fill(box, "look")));
            items.Children.Add(NavItem("Источник", source, () => Fill(box, "source")));
            items.Children.Add(NavItem("Настройки", "", () => Fill(box, "settings")));
            items.Children.Add(Rule());
            if (station.Phase == "connected") items.Children.Add(MenuItem("Включить на Станции по ссылке (Ctrl+V)", null, PlayClipboard));
            if (!linked && !Sources.Connecting) items.Children.Add(MenuItem("Войти в Яндекс — лайки и Станция…", null, () => ConnectStation(true)));
            if (IsVisible) items.Children.Add(MenuItem("Скрыть (значок в трее)", null, () => { Hide(); if (Hidden != null) Hidden(); }));
            else items.Children.Add(MenuItem("Показать виджет", null, () => { Show(); Activate(); }));
            items.Children.Add(MenuItem("Закрыть", null, () => { if (Quit != null) Quit(); }));
        }
        box.Child = items;
    }

    static TextBlock Note(string text)
    {
        TextBlock t = Ui.Label(text, 11, Ui.Faint, FontWeights.Normal, Ui.Text);
        t.Margin = new Thickness(26, 6, 12, 6);
        t.MaxWidth = 260;
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    // строка раздела: название, текущее значение и «›»; меню не закрывает
    UIElement NavItem(string text, string value, Action act)
    {
        SolidColorBrush bg = Ui.Brush(0, 255, 255, 255);
        Grid row = new Grid { MinWidth = 240, Background = Brushes.Transparent };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bool back = text.StartsWith("‹");
        TextBlock t = Ui.Label(text, 13, Ui.White, back ? FontWeights.SemiBold : FontWeights.Normal, Ui.Text);
        t.Margin = new Thickness(0, 8, 12, 8);
        Grid.SetColumn(t, 1);
        row.Children.Add(t);
        if (!back)
        {
            TextBlock v = Ui.Label((value.Length > 0 ? value + "  " : "") + "›", 12.5, Ui.Dim, FontWeights.Normal, Ui.Text);
            v.Margin = new Thickness(0, 0, 12, 0); v.VerticalAlignment = VerticalAlignment.Center; v.MaxWidth = 150;
            Grid.SetColumn(v, 2);
            row.Children.Add(v);
        }
        Border wrap = new Border { CornerRadius = new CornerRadius(8), Child = row, Background = bg, Cursor = Cursors.Hand };
        wrap.MouseEnter += (s, e) => Ui.Tint(bg, Color.FromArgb(0x1F, 255, 255, 255), 100);
        wrap.MouseLeave += (s, e) => Ui.Tint(bg, Color.FromArgb(0, 255, 255, 255), 150);
        wrap.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); };
        return wrap;
    }

    // «Источник»: само выбирает то, что играет, или всегда одно и то же
    void AddSources(StackPanel items, bool linked)
    {
        string choice = Sources.Choice;
        if (!linked && choice == Sources.StationOnly) choice = Sources.Auto;   // Станцию отключили — работает «Авто»
        List<string> apps = Players.Apps();
        items.Children.Add(SourceItem("Авто — что сейчас играет", Sources.Auto, choice));
        if (linked) items.Children.Add(SourceItem("Яндекс Станция", Sources.StationOnly, choice));
        foreach (string app in apps) items.Children.Add(SourceItem(Players.Title(app), app, choice));
        /* выбранный плеер сейчас закрыт — оставляем его в списке, чтобы выбор было видно */
        if (choice != Sources.Auto && choice != Sources.StationOnly && !apps.Contains(choice))
            items.Children.Add(SourceItem(Players.Title(choice) + " (не запущен)", choice, choice));
    }

    void ConnectStation(bool on)
    {
        Sources.Connecting = on;
        if (on) loginAsked = DateTime.MinValue;   // код нужен сразу
        else Station.CancelLogin();
        Apply(Sources.Snap());
    }

    UIElement SourceItem(string text, string value, string choice)
    {
        return MenuItem(text, choice == value, () =>
        {
            Sources.Choice = value;
            if (SourceChanged != null) SourceChanged(value);
            Apply(Sources.Snap());
        });
    }

    static Border MenuBox(UIElement items)
    {
        Border box = new Border
        {
            Background = Ui.Brush(0xF2, 0x1C, 0x1E, 0x25), CornerRadius = new CornerRadius(12), Padding = new Thickness(4),
            BorderBrush = Ui.Brush(0x26, 255, 255, 255), BorderThickness = new Thickness(1), Child = items, Margin = new Thickness(10)
        };
        box.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45 };
        return box;
    }

    static UIElement Rule() { return new Border { Height = 1, Background = Ui.Brush(0x22, 255, 255, 255), Margin = new Thickness(10, 4, 10, 4) }; }

    // «Прозрачность» с ползунком: фон меняется сразу, пока тянете
    UIElement FadeRow()
    {
        StackPanel p = new StackPanel { Margin = new Thickness(26, 6, 12, 6) };
        Grid head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock t = Ui.Label("Прозрачность", 13, Ui.White, FontWeights.Normal, Ui.Text);
        TextBlock val = Ui.Label(Ui.Percent(fade), 12.5, Ui.Dim, FontWeights.SemiBold, Ui.Text);
        Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
        Grid.SetColumn(val, 1);
        head.Children.Add(t); head.Children.Add(val);
        SeekBar bar = new SeekBar { Margin = new Thickness(0, 3, 0, 0) };
        bar.Set(fade / MaxFade);
        bar.Moved += () => { SetFade(bar.Frac * MaxFade, false); val.Text = Ui.Percent(fade); };
        bar.Seek += f => { SetFade(f * MaxFade, true); val.Text = Ui.Percent(fade); };
        TextBlock hint = Ui.Label(clear ? "Прозрачен только фон, кнопки и текст — нет" : "Под мышью фон снова плотный", 11, Ui.Faint, FontWeights.Normal, Ui.Text);
        hint.Margin = new Thickness(0, 1, 0, 0);
        p.Children.Add(head); p.Children.Add(bar); p.Children.Add(hint);
        return p;
    }

    // «Свечение обложки»: радиус размытой обложки вокруг неё; в начале шкалы — выключено
    UIElement GlowRow()
    {
        StackPanel p = new StackPanel { Margin = new Thickness(26, 2, 12, 6) };
        Grid head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock t = Ui.Label("Свечение обложки", 13, Ui.White, FontWeights.Normal, Ui.Text);
        TextBlock val = Ui.Label(GlowText(), 12.5, Ui.Dim, FontWeights.SemiBold, Ui.Text);
        Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
        Grid.SetColumn(val, 1);
        head.Children.Add(t); head.Children.Add(val);
        SeekBar bar = new SeekBar { Margin = new Thickness(0, 3, 0, 0) };
        bar.Set(glow / MaxGlow);
        bar.Moved += () => { SetGlow(bar.Frac * MaxGlow, false); val.Text = GlowText(); };
        bar.Seek += f => { SetGlow(f * MaxGlow, true); val.Text = GlowText(); };
        TextBlock hint = Ui.Label("Радиус размытой обложки вокруг неё", 11, Ui.Faint, FontWeights.Normal, Ui.Text);
        hint.Margin = new Thickness(0, 1, 0, 0);
        p.Children.Add(head); p.Children.Add(bar); p.Children.Add(hint);
        return p;
    }

    string GlowText() { return glow > 0 ? Ui.Percent(glow / MaxGlow) : "выкл"; }

    // «Скругление углов» — от прямых до 28; 20 — как в первой версии
    UIElement RadiusRow()
    {
        StackPanel p = new StackPanel { Margin = new Thickness(26, 2, 12, 6) };
        Grid head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock t = Ui.Label("Скругление углов", 13, Ui.White, FontWeights.Normal, Ui.Text);
        TextBlock val = Ui.Label(((int)radius).ToString(), 12.5, Ui.Dim, FontWeights.SemiBold, Ui.Text);
        Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
        Grid.SetColumn(val, 1);
        head.Children.Add(t); head.Children.Add(val);
        SeekBar bar = new SeekBar { Margin = new Thickness(0, 3, 0, 0) };
        bar.Set(radius / MaxRadius);
        bar.Moved += () => { SetRadius(bar.Frac * MaxRadius, false); val.Text = ((int)radius).ToString(); };
        bar.Seek += f => { SetRadius(f * MaxRadius, true); val.Text = ((int)radius).ToString(); };
        p.Children.Add(head); p.Children.Add(bar);
        return p;
    }

    UIElement MenuItem(string text, bool? check, Action act)
    {
        SolidColorBrush bg = Ui.Brush(0, 255, 255, 255);
        Grid row = new Grid { Background = bg, MinWidth = 240, Cursor = Cursors.Hand };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (check == true)
        {
            TextBlock c = Ui.Label(Ui.Check, 12, Ui.White, FontWeights.Normal, Ui.Icons);
            c.HorizontalAlignment = HorizontalAlignment.Center; c.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(c);
        }
        TextBlock t = Ui.Label(text, 13, Ui.White, FontWeights.Normal, Ui.Text);
        t.Margin = new Thickness(0, 8, 14, 8);
        Grid.SetColumn(t, 1);
        row.Children.Add(t);
        Border wrap = new Border { CornerRadius = new CornerRadius(8), Child = row, Background = bg };
        row.Background = Brushes.Transparent;
        wrap.MouseEnter += (s, e) => Ui.Tint(bg, Color.FromArgb(0x1F, 255, 255, 255), 100);
        wrap.MouseLeave += (s, e) => Ui.Tint(bg, Color.FromArgb(0, 255, 255, 255), 150);
        wrap.MouseLeftButtonUp += (s, e) => { if (menu != null) menu.IsOpen = false; act(); };
        return wrap;
    }

    // ---------- для проверки вида без колонки ----------
    public void Preview(Snapshot s, BitmapSource cover, bool hover)
    {
        last = s;
        if (s.HasTrack) { clockPos = s.Progress; clockPlaying = false; }
        cardHover = hover;
        if (overlay) { open = hover; reveal = revealTo = hover ? 1 : 0; }
        ShowState(s);
        if (overlay) DrawReveal();
        foreach (UIElement el in new UIElement[] { dislike, share, sound, more, moreLogin, openIcon }) Ui.Show(el, hover || (Compact && el == dislike) ? 1 : 0);
        Ui.Show(like, Compact || hover || (s.CanRate && s.Liked) ? 1 : 0);
        if (cover != null) { SetCover(cover); foreach (UIElement i in new UIElement[] { artA, artB, glowA, glowB }) Ui.Show(i, 1); }
        if (s.HasTrack && s.Duration > 0) { seek.Set(s.Progress / s.Duration); tCur.Text = Time(s.Progress); }
    }
}
