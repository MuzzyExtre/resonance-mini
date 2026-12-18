// Общее оформление виджета и плеера: шрифты и значки, цвет обложки, круглые кнопки, полоса позиции, QR-код входа
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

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

    // цвет обложки: средний, насыщенный и светлый — полоса позиции, подложка под обложкой
    public static Color AccentOf(BitmapSource img)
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

    public static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c, r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    // тот же цвет темнее: 1 — как есть, 0 — чёрный
    public static Color Deep(Color c, double k) { return Color.FromRgb((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k)); }

    // код с целым числом экранных пикселей на модуль — чётко на любом масштабе экрана и виджета
    public static BitmapSource QrImage(string text, double dip, double pixelsPerDip)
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
}

// круглая кнопка-значок: подсветка при наведении, лёгкое нажатие
sealed class IconButton : Border
{
    readonly TextBlock glyph;
    readonly SolidColorBrush bg, hover;
    readonly ScaleTransform scale = new ScaleTransform(1, 1);
    System.Windows.Shapes.Path vector;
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
    public Brush GlyphBrush { set { glyph.Foreground = value; if (vector != null) vector.Stroke = value; } }
    public FontFamily GlyphFont { set { glyph.FontFamily = value; } }
    public FontWeight GlyphWeight { set { glyph.FontWeight = value; } }

    public void SetVector(string data, double size, double stroke)
    {
        vector = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Stroke = glyph.Foreground,
            StrokeThickness = stroke,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Child = vector;
    }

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

// полоса позиции: клик и перетаскивание — перемотка (она же — ползунок прозрачности и громкости)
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

    public Func<double, int, double> Nudge = (f, direction) => f + direction * .01;
    int remainder;

    internal void WheelDelta(int delta)
    {
        remainder += delta;
        int ticks = remainder / 120;
        remainder %= 120;
        if (ticks != 0) Adjust(ticks);
    }

    void Adjust(int ticks)
    {
        if (Dragging) return;
        double before = frac;
        for (int i = 0; i < Math.Abs(ticks); i++) Set(Nudge(frac, Math.Sign(ticks)));
        if (frac != before && Seek != null) Seek(frac);
    }

    internal void OnWheelInput(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.Handled) return;
        e.Handled = true;
        Focus();
        WheelDelta(e.Delta);
    }

    internal static int Direction(Key key)
    {
        if (key == Key.Left || key == Key.Down) return -1;
        if (key == Key.Right || key == Key.Up) return 1;
        return 0;
    }

    internal void OnArrowInput(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.Handled) return;
        int direction = Direction(e.Key);
        if (direction == 0) return;
        e.Handled = true;
        Adjust(direction);
    }

    public SeekBar()
    {
        Focusable = true;
        PreviewMouseWheel += OnWheelInput;
        PreviewKeyDown += OnArrowInput;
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
        GotKeyboardFocus += (s, e) => Ui.Fade(knob, 1, 100);
        LostKeyboardFocus += (s, e) => { if (!IsMouseOver && !Dragging) Ui.Fade(knob, 0, 100); };
        MouseLeave += (s, e) => { if (!Dragging && !IsKeyboardFocused) { Ui.Fade(knob, 0, 200); track.Height = fill.Height = 3; } };
        MouseLeftButtonDown += (s, e) => { e.Handled = true; Focus(); Dragging = true; CaptureMouse(); Pick(e); };
        MouseMove += (s, e) => { if (Dragging) Pick(e); };
        MouseLeftButtonUp += (s, e) =>
        {
            if (!Dragging) return;
            e.Handled = true;
            Dragging = false;
            ReleaseMouseCapture();
            if (!IsMouseOver && !IsKeyboardFocused) { Ui.Fade(knob, 0, 200); track.Height = fill.Height = 3; }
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
