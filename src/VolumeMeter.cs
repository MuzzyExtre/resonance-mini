using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

enum MeterKind { Bar, Wave }

/* Шкала громкости: полоса или волна снизу вверх. Уровень тянет пружина, и скорость при новом щелчке сохраняется —
   поэтому при быстрой прокрутке шкала идёт ровно, а не толчками. Волну каждый щелчок ещё и всплёскивает. */
sealed class VolumeMeter : FrameworkElement
{
    readonly MeterKind kind;
    double level, speed, target, splash, phase, phaseBack = 2.2;
    Color accent = Colors.White, accentTo = Colors.White;
    public Color Track = Color.FromArgb(0x38, 255, 255, 255);

    public double Level { get { return level; } }

    public VolumeMeter(MeterKind kind) { this.kind = kind; IsHitTestVisible = false; }

    public void Jump(double to, Color color)
    {
        level = target = to; speed = splash = 0;
        accent = accentTo = color;
        InvalidateVisual();
    }

    public void Aim(double to, Color color)
    {
        if (to != target) splash = Math.Min(1, splash + 0.3 + Math.Abs(to - target) * 2);
        target = to; accentTo = color;
    }

    // true — ещё движется
    public bool Step(double dt)
    {
        /* полоса останавливается без перелёта, вода чуть качнётся */
        double stiff = kind == MeterKind.Bar ? 26 : 18, damp = kind == MeterKind.Bar ? 1 : 0.78;
        int parts = (int)Math.Ceiling(dt / 0.002);
        double h = dt / parts;
        for (int i = 0; i < parts; i++)
        {
            speed += (stiff * stiff * (target - level) - 2 * damp * stiff * speed) * h;
            level += speed * h;
        }
        bool moving = Math.Abs(target - level) > 0.0005 || Math.Abs(speed) > 0.005;
        if (!moving) { level = target; speed = 0; }
        if (accent != accentTo)
        {
            float k = (float)(1 - Math.Exp(-dt / 0.06));
            accent = accent + (accentTo - accent) * k;
            if (Near(accent.R, accentTo.R) && Near(accent.G, accentTo.G) && Near(accent.B, accentTo.B)) accent = accentTo;
            moving = true;
        }
        if (kind == MeterKind.Wave)
        {
            splash *= Math.Exp(-dt / 0.38);
            phase += dt * (3.6 + 4.5 * splash);
            phaseBack += dt * (2.7 + 3 * splash);
            moving = true;   // вода не замирает, пока её видно
        }
        InvalidateVisual();
        return moving;
    }

    static bool Near(byte a, byte b) { return Math.Abs(a - b) <= 2; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, at = Math.Max(0, Math.Min(1, level));
        if (w <= 0 || h <= 0) return;
        if (kind == MeterKind.Bar)
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Track), null, new Rect(0, 0, w, h), h / 2, h / 2);
            double fill = w * at;
            if (fill < 0.3) return;
            /* у самого нуля полоса короче своего скругления: обрезаем её дорожкой, чтобы не прыгала сразу до кружка */
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), h / 2, h / 2));
            dc.DrawRoundedRectangle(new SolidColorBrush(accent), null, new Rect(Math.Min(0, fill - h), 0, Math.Max(h, fill), h), h / 2, h / 2);
            dc.Pop();
            return;
        }
        double top = h * (1 - at), swing = h / 68 * (1.5 + 2.3 * splash) * Math.Min(1, Math.Min(at, 1 - at) * 10);   // у дна и у края волна стихает
        Color body = Ui.Deep(accent, 0.72);
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x70, accent.R, accent.G, accent.B)), null, Wave(w, h, top - swing * 0.6, swing, phaseBack));
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0xD8, body.R, body.G, body.B)), null, Wave(w, h, top, swing, -phase));
    }

    static Geometry Wave(double w, double h, double top, double swing, double phase)
    {
        StreamGeometry g = new StreamGeometry();
        using (StreamGeometryContext x = g.Open())
        {
            x.BeginFigure(new Point(0, h), true, true);
            for (double i = 0; i <= w + 2; i += 2) x.LineTo(new Point(i, Math.Max(0, Math.Min(h, top + swing * Math.Sin(i / w * Math.PI * 2 + phase)))), false, true);
            x.LineTo(new Point(w + 2, h), false, false);
        }
        g.Freeze();
        return g;
    }
}

/* Одно место, где показывается громкость: появляется вместо того, что там было (instead), и уступает место обратно.
   Всё движение — от одного счётчика part (0 — не видно, 1 — на месте): передумали на полпути — оно разворачивается
   оттуда, где было. carrier — что выезжает; по умолчанию сама шкала. */
sealed class VolumeFace
{
    const double InSec = 0.20, OutSec = 0.26, FlashSec = 0.16;
    public readonly Grid Root = new Grid { IsHitTestVisible = false };
    public readonly VolumeMeter Meter;
    public readonly TextBlock Icon, Number;
    public event Action Gone;   // исчезла совсем
    readonly FrameworkElement instead, carrier;
    readonly MeterKind kind;
    readonly double travel;
    readonly TranslateTransform move = new TranslateTransform(), away = new TranslateTransform();
    readonly SolidColorBrush digitInk = new SolidColorBrush(Colors.White);
    readonly SolidColorBrush unitInk = new SolidColorBrush(Colors.White) { Opacity = 0.80 };
    readonly Run digits;
    Color flashColor;
    double part, flash;
    bool shown, running;
    TimeSpan lastFrame;

    public Color NumberColor
    {
        set
        {
            if (unitInk.Color == value) return;
            flash = 0;
            digitInk.Color = unitInk.Color = value;
        }
    }

    public VolumeFace(MeterKind kind, double size, FrameworkElement instead, FrameworkElement carrier = null, double travel = 9)
    {
        this.kind = kind;
        this.instead = instead;
        this.carrier = carrier ?? Root;
        this.travel = kind == MeterKind.Bar ? travel : 0;
        Meter = new VolumeMeter(kind);
        Number = Ui.Label("", size, Ui.White, FontWeights.SemiBold, Ui.Text);
        Number.TextTrimming = TextTrimming.None;
        Number.VerticalAlignment = VerticalAlignment.Center;
        // Постоянная ширина и центральная ось для любого числа цифр.
        Number.Width = size * 3.1;
        Number.TextAlignment = TextAlignment.Center;
        Typography.SetNumeralAlignment(Number, FontNumeralAlignment.Tabular);
        digits = new Run { Foreground = digitInk };
        Number.Inlines.Add(digits);
        Number.Inlines.Add(new Run("\u2009%") { FontSize = size * 0.8, FontWeight = FontWeights.Medium, Foreground = unitInk });
        if (kind == MeterKind.Bar)
        {
            Icon = Ui.Label(Ui.Volume, size + 2, Ui.White, FontWeights.Normal, Ui.Icons);
            Icon.TextTrimming = TextTrimming.None;
            Icon.VerticalAlignment = VerticalAlignment.Center;
            Icon.Margin = new Thickness(0, 0, 9, 0);
            Meter.Height = 5;
            Meter.VerticalAlignment = VerticalAlignment.Center;
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(Meter, 1); Grid.SetColumn(Number, 2);
            Root.Children.Add(Icon); Root.Children.Add(Meter); Root.Children.Add(Number);
        }
        else
        {
            Root.Background = Ui.Brush(0x8C, 8, 9, 13);
            Number.HorizontalAlignment = HorizontalAlignment.Center;
            Root.Children.Add(Meter); Root.Children.Add(Number);
        }
        this.carrier.RenderTransform = move;
        if (instead != null) instead.RenderTransform = away;
        Draw();
    }

    static double Clamp(double v) { return Math.Max(0, Math.Min(1, v)); }
    static double Out(double t) { return 1 - Math.Pow(1 - t, 3); }

    // from — громкость до щелчка: полоса трогается с неё
    public void Show(double from, double volume, Color accent)
    {
        double level = VolumeScale.Position(volume);   // как на ползунке
        if (Icon != null) Icon.Text = volume <= 0 ? Ui.Mute : level < 0.34 ? "\uE993" : level < 0.67 ? "\uE994" : "\uE995";
        string text = VolumeScale.Text(volume), amount = text.Substring(0, text.Length - 1);
        if (digits.Text != amount)
        {
            digits.Text = amount;
            /* вспыхивают только цифры; при быстрой прокрутке вспышка не начинается заново */
            if (part > 0 && flash <= 0 && accent != unitInk.Color) { flash = 1; flashColor = unitInk.Color + (accent - unitInk.Color) * 0.42f; }
        }
        bool still = !SystemParameters.ClientAreaAnimation;   // в Windows выключены анимации
        /* волна поднимается со дна; если прошлая ещё не исчезла — продолжаем с неё */
        if (part <= 0) Meter.Jump(kind == MeterKind.Bar ? VolumeScale.Position(from) : 0, accent);
        shown = true;
        if (still) { Meter.Jump(level, accent); part = 1; flash = 0; Draw(); return; }
        Meter.Aim(level, accent);
        Wake();
    }

    public void Hide()
    {
        if (!shown) return;
        shown = false;
        if (SystemParameters.ClientAreaAnimation) { Wake(); return; }
        part = 0;
        Draw();
        if (Gone != null) Gone();
    }

    void Wake()
    {
        if (running) return;
        running = true;
        lastFrame = TimeSpan.Zero;
        Step(1 / 60.0);   // откликаемся сразу, не дожидаясь кадра
        CompositionTarget.Rendering += Frame;
    }

    void Frame(object sender, EventArgs e)
    {
        TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
        if (now == lastFrame) return;   // WPF иногда зовёт дважды за кадр
        double dt = lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Min(0.1, (now - lastFrame).TotalSeconds);
        lastFrame = now;
        if (Step(dt)) return;
        running = false;
        CompositionTarget.Rendering -= Frame;
        if (part <= 0 && Gone != null) Gone();
    }

    // false — всё остановилось, кадры больше не нужны
    bool Step(double dt)
    {
        part = Clamp(part + (shown ? dt / InSec : -dt / OutSec));
        flash = Math.Max(0, flash - dt / FlashSec);
        bool moving = Meter.Step(dt);
        Draw();
        return part > 0 && (moving || flash > 0 || part < 1 || !shown);
    }

    void Draw()
    {
        /* прежнее почти успевает уйти, прежде чем появится шкала: они не просвечивают друг сквозь друга */
        double start = instead != null ? 0.12 : 0;
        carrier.Opacity = Clamp((part - start) / 0.35);
        move.Y = travel * (1 - Out(Clamp((part - start) / (1 - start))));
        Color ink = unitInk.Color;
        digitInk.Color = flash > 0 ? ink + (flashColor - ink) * (float)Math.Pow(flash, 3) : ink;
        if (instead == null) return;
        instead.Opacity = 1 - Clamp(part / 0.2);
        instead.IsHitTestVisible = !shown;
        away.Y = -8 * Out(part);
    }
}
