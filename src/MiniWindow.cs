// Окно-виджет: обложка, название, исполнитель, позиция и кнопки. Фон карточки — размытая обложка,
// цвет полосы — из обложки. Перетаскивается мышью, колесо меняет громкость колонки,
// правый клик или «⋯» — меню. Пока не выполнен вход — показывает QR-код
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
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
        Volume = "", Mute = "", Speaker = "", Note = "", Check = "";

    public static SolidColorBrush Brush(byte a, byte r, byte g, byte b) { return new SolidColorBrush(Color.FromArgb(a, r, g, b)); }
    public static readonly Brush White = Brushes.White;
    public static readonly Brush Dim = Brush(0xB8, 255, 255, 255);
    public static readonly Brush Faint = Brush(0x80, 255, 255, 255);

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

    public static void Tint(SolidColorBrush b, Color to, double ms)
    {
        b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(ms)));
    }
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

    public void PerformClick() { if (Click != null) Click(); }

    void Zoom(double k)
    {
        DoubleAnimation a = new DoubleAnimation(k, TimeSpan.FromMilliseconds(120)) { EasingFunction = new QuadraticEase() };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }
}

// полоса позиции: клик и перетаскивание — перемотка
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

sealed class MiniWindow : Window
{
    const double CardW = 392, Pad = 12, Art = 68, Margin0 = 18, Radius = 20, QrSize = 176;

    readonly Grid card, player, login;
    readonly Image bgA, bgB, artA, artB, qr;
    readonly TextBlock title, artist, tCur, tDur, loginLine, loginLink, loginState, artGlyph, volText;
    readonly IconButton prev, play, next, more;
    readonly SeekBar seek;
    readonly StackPanel controls;
    readonly Grid progressRow;
    readonly Border volPill;
    readonly DispatcherTimer poll, volHide;

    bool artFront = true;          // какой из двух слоёв обложки сейчас сверху
    string coverUri = "", qrLink = "";
    Snapshot last = new Snapshot();
    double clockPos, volume = -1, volSent = -1;
    DateTime clockAt = DateTime.UtcNow, loginAsked = DateTime.MinValue, volAt = DateTime.MinValue;
    bool clockPlaying;
    string clockId = "";

    public Action<bool> TopmostChanged;
    public Action Hidden, Quit;
    public Func<bool> GetAutostart;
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

        Grid root = new Grid { Margin = new Thickness(Margin0) };
        Border shadow = new Border { CornerRadius = new CornerRadius(Radius), Background = Ui.Brush(255, 12, 13, 17) };
        shadow.Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 9, Direction = 270, Opacity = 0.5, Color = Colors.Black };
        root.Children.Add(shadow);

        card = new Grid { Width = CardW };
        LinearGradientBrush baseFill = new LinearGradientBrush(Color.FromRgb(0x26, 0x29, 0x34), Color.FromRgb(0x15, 0x17, 0x1D), 90);
        card.Children.Add(new Rectangle { Fill = baseFill });
        /* размытая обложка лежит на холсте: на размер карточки она не влияет, а края размытия уходят за скругление */
        bgA = Blurred(); bgB = Blurred();
        Canvas bgLayer = new Canvas();
        bgLayer.Children.Add(bgA); bgLayer.Children.Add(bgB);
        card.Children.Add(bgLayer);
        card.SizeChanged += (s, e) =>
        {
            double w = card.ActualWidth, h = card.ActualHeight, side = Math.Max(w, h) + 120;
            card.Clip = new RectangleGeometry(new Rect(0, 0, w, h), Radius, Radius);
            foreach (Image i in new[] { bgA, bgB })
            {
                i.Width = i.Height = side;
                Canvas.SetLeft(i, (w - side) / 2);
                Canvas.SetTop(i, (h - side) / 2);
            }
        };
        LinearGradientBrush shade = new LinearGradientBrush(Color.FromArgb(0x8C, 0x10, 0x12, 0x17), Color.FromArgb(0xD6, 0x10, 0x12, 0x17), 0);
        card.Children.Add(new Rectangle { Fill = shade });
        card.Children.Add(new Border { CornerRadius = new CornerRadius(Radius), BorderThickness = new Thickness(1), BorderBrush = Ui.Brush(0x26, 255, 255, 255) });
        root.Children.Add(card);

        // ---- плеер ----
        player = new Grid { Margin = new Thickness(Pad) };
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Art) });
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid artBox = new Grid { Width = Art, Height = Art };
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

        Grid text = new Grid();
        Grid.SetColumn(text, 2);
        text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        text.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        title = Ui.Label("", 15, Ui.White, FontWeights.SemiBold, Ui.Display);
        title.Margin = new Thickness(0, 3, 0, 0);
        artist = Ui.Label("", 12.5, Ui.Dim, FontWeights.Normal, Ui.Text);
        artist.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetRow(artist, 1);
        text.Children.Add(title); text.Children.Add(artist);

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

        controls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
        Grid.SetColumn(controls, 3);
        prev = new IconButton(Ui.Prev, 34, 14, false);
        play = new IconButton(Ui.Play, 40, 15, true);
        next = new IconButton(Ui.Next, 34, 14, false);
        play.Margin = new Thickness(4, 0, 4, 0);
        controls.Children.Add(prev); controls.Children.Add(play); controls.Children.Add(next);
        player.Children.Add(controls);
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
        TextBlock lTitle = Ui.Label("Подключите Яндекс Станцию", 15, Ui.White, FontWeights.SemiBold, Ui.Display);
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

        // ---- меню ----
        more = new IconButton(Ui.More, 26, 12, false);
        more.HorizontalAlignment = HorizontalAlignment.Right;
        more.VerticalAlignment = VerticalAlignment.Top;
        more.Margin = new Thickness(0, 5, 6, 0);
        more.Opacity = 0;
        card.Children.Add(more);
        card.MouseEnter += (s, e) => Ui.Fade(more, 1, 150);
        card.MouseLeave += (s, e) => Ui.Fade(more, 0, 300);

        Content = root;

        prev.Click += () => Send("prev", 0);
        next.Click += () => Send("next", 0);
        play.Click += () =>
        {
            last.Playing = !last.Playing;   // сразу меняем значок, колонка подтвердит через мгновение
            play.Glyph = last.Playing ? Ui.Pause : Ui.Play;
            Send(last.HasTrack ? "playpause" : "play", 0);
        };
        more.Click += () => ShowMenu(more);
        seek.Moved += () => tCur.Text = Time(seek.Frac * last.Duration);
        seek.Seek += f =>
        {
            double pos = f * last.Duration;
            clockPos = pos; clockAt = DateTime.UtcNow;
            Send("seek", pos);
        };
        card.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };
        card.MouseRightButtonUp += (s, e) => { e.Handled = true; ShowMenu(null); };
        card.MouseWheel += (s, e) => Wheel(e.Delta);
        /* код устарел — клик по панели входа просит новый (раньше, чем окно начнёт перетаскиваться) */
        login.MouseLeftButtonDown += (s, e) => { if (last.Note == "expired" && last.Link.Length == 0) { e.Handled = true; AskLogin(true); } };
        KeyDown += (s, e) =>
        {
            if (e.Key == Key.Space || e.Key == Key.MediaPlayPause) play.PerformClick();
            else if (e.Key == Key.Right) Send("next", 0);
            else if (e.Key == Key.Left) Send("prev", 0);
        };

        /* раз в 200 мс: состояние колонки и позиция (полоса движется на доли пикселя — чаще не нужно) */
        poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        poll.Tick += (s, e) => { Apply(Station.Snap()); Tick(); };
        volHide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
        volHide.Tick += (s, e) => { volHide.Stop(); Ui.Fade(volPill, 0, 250); };
        ShowState(new Snapshot { Phase = "search" });
    }

    public void Start() { poll.Start(); Apply(Station.Snap()); }

    static Image Blurred()
    {
        Image i = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
        i.Effect = new BlurEffect { Radius = 46, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
        return i;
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

    static void Send(string c, double v) { Task.Run(() => Station.Command(c, v)); }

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
        }
        if (volume < 0 || (DateTime.UtcNow - volAt).TotalSeconds > 1.5) volume = s.Volume;
        ShowState(s);
        last = s;
    }

    void ShowState(Snapshot s)
    {
        bool linking = s.Phase == "unlinked" || s.Phase == "login";
        player.Visibility = linking ? Visibility.Collapsed : Visibility.Visible;
        login.Visibility = linking ? Visibility.Visible : Visibility.Collapsed;
        if (linking)
        {
            if (s.Link.Length > 0 && s.Link != qrLink) { qrLink = s.Link; qr.Source = QrImage(s.Link, QrSize - 12, VisualTreeHelper.GetDpi(this).PixelsPerDip); }
            qr.Opacity = s.Link.Length > 0 ? 1 : 0.15;
            loginState.Text = s.Link.Length > 0 ? "Ждём подтверждения…"
                : s.Note == "expired" ? "Код устарел — нажмите здесь, чтобы получить новый"
                : s.Note == "relogin" ? "Вход устарел — войдите ещё раз"
                : s.Note.Length > 0 ? "Не получается: " + s.Note : "Готовлю код для входа…";
            loginLink.Visibility = s.Link.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        bool track = s.HasTrack;
        controls.Visibility = s.Phase == "connected" ? Visibility.Visible : Visibility.Collapsed;
        prev.Visibility = next.Visibility = track ? Visibility.Visible : Visibility.Collapsed;
        progressRow.Visibility = track && s.Duration > 0 ? Visibility.Visible : Visibility.Hidden;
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
            if (s.Phase == "connected")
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
        artGlyph.Text = track || s.Phase == "connected" ? Ui.Note : Ui.Speaker;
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

    // ---------- громкость колесом ----------
    void Wheel(int delta)
    {
        if (last.Phase != "connected" || volume < 0) return;
        volume = Math.Max(0, Math.Min(1, Math.Round((volume + Math.Sign(delta) * 0.1) * 10) / 10));
        volAt = DateTime.UtcNow;
        volText.Text = (int)Math.Round(volume * 100) + "%";
        Ui.Fade(volPill, 1, 120);
        volHide.Stop(); volHide.Start();
        if (Math.Abs(volume - volSent) > 0.001) { volSent = volume; Send("volume", volume); }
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
                byte[] b = Station.Cover(uri, "400x400");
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
        Image bg = artFront ? bgB : bgA, bgOld = artFront ? bgA : bgB;
        art.Source = img; bg.Source = img;
        Panel.SetZIndex(art, 2); Panel.SetZIndex(artOld, 1);
        Panel.SetZIndex(bg, 2); Panel.SetZIndex(bgOld, 1);
        art.Opacity = 0; bg.Opacity = 0;
        Ui.Fade(art, 1, 450); Ui.Fade(bg, 1, 600);
        artFront = !artFront;
        seek.Accent = AccentOf(img);
    }

    void ClearCover()
    {
        Ui.Fade(artA, 0, 300); Ui.Fade(artB, 0, 300); Ui.Fade(bgA, 0, 400); Ui.Fade(bgB, 0, 400);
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

    // код с целым числом экранных пикселей на модуль — чётко на любом масштабе экрана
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
    Popup menu;
    void ShowMenu(UIElement anchor)
    {
        if (menu != null) menu.IsOpen = false;
        StackPanel items = new StackPanel();
        items.Children.Add(MenuItem("Поверх всех окон", Topmost, () => { Topmost = !Topmost; if (TopmostChanged != null) TopmostChanged(Topmost); }));
        bool auto = GetAutostart != null && GetAutostart();
        items.Children.Add(MenuItem("Запускать вместе с Windows", auto, () => { if (SetAutostart != null) SetAutostart(!auto); }));
        items.Children.Add(MenuItem("Скрыть (значок в трее)", null, () => { Hide(); if (Hidden != null) Hidden(); }));
        items.Children.Add(new Border { Height = 1, Background = Ui.Brush(0x22, 255, 255, 255), Margin = new Thickness(10, 4, 10, 4) });
        if (last.Phase != "unlinked" && last.Phase != "login")
            items.Children.Add(MenuItem("Выйти из аккаунта Яндекса", null, () => Task.Run(() => Station.Logout())));
        items.Children.Add(MenuItem("Закрыть", null, () => { if (Quit != null) Quit(); }));
        Border box = new Border
        {
            Background = Ui.Brush(0xF2, 0x1C, 0x1E, 0x25), CornerRadius = new CornerRadius(12), Padding = new Thickness(4),
            BorderBrush = Ui.Brush(0x26, 255, 255, 255), BorderThickness = new Thickness(1), Child = items, Margin = new Thickness(10)
        };
        box.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45 };
        menu = new Popup
        {
            Child = box, AllowsTransparency = true, StaysOpen = false, PopupAnimation = PopupAnimation.Fade,
            PlacementTarget = anchor ?? (UIElement)card, Placement = anchor != null ? PlacementMode.Bottom : PlacementMode.MousePoint
        };
        menu.IsOpen = true;
    }

    UIElement MenuItem(string text, bool? check, Action act)
    {
        SolidColorBrush bg = Ui.Brush(0, 255, 255, 255);
        Grid row = new Grid { Background = bg, MinWidth = 230, Cursor = Cursors.Hand };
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
        wrap.MouseLeftButtonUp += (s, e) => { menu.IsOpen = false; act(); };
        return wrap;
    }

    // ---------- для проверки вида без колонки ----------
    public void Preview(Snapshot s, BitmapSource cover)
    {
        last = s;
        if (s.HasTrack) { clockPos = s.Progress; clockPlaying = false; }
        ShowState(s);
        if (cover != null) { SetCover(cover); artA.Opacity = artB.Opacity = 1; bgA.Opacity = bgB.Opacity = 1; artA.BeginAnimation(UIElement.OpacityProperty, null); artB.BeginAnimation(UIElement.OpacityProperty, null); bgA.BeginAnimation(UIElement.OpacityProperty, null); bgB.BeginAnimation(UIElement.OpacityProperty, null); }
        if (s.HasTrack && s.Duration > 0) { seek.Set(s.Progress / s.Duration); tCur.Text = Time(s.Progress); }
    }
}
