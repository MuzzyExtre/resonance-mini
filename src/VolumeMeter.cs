using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

enum MeterKind { Bar, Wave, Ring }

// шкала громкости: полоса, волна снизу вверх или кольцо. Уровень и цвет меняются плавно
sealed class VolumeMeter : FrameworkElement
{
    static DependencyProperty Make(string name, object start, Type type)
    {
        return DependencyProperty.Register(name, type, typeof(VolumeMeter), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender));
    }
    static readonly DependencyProperty LevelProperty = Make("Level", 0.0, typeof(double));
    static readonly DependencyProperty PhaseProperty = Make("Phase", 0.0, typeof(double));
    static readonly DependencyProperty AccentProperty = Make("Accent", Colors.White, typeof(Color));

    readonly MeterKind kind;
    public Color Track = Color.FromArgb(0x38, 255, 255, 255);

    public VolumeMeter(MeterKind kind) { this.kind = kind; IsHitTestVisible = false; }

    public void Set(double level, Color accent, bool smooth)
    {
        if (!smooth)
        {
            BeginAnimation(LevelProperty, null); BeginAnimation(AccentProperty, null);
            SetValue(LevelProperty, level); SetValue(AccentProperty, accent);
            return;
        }
        BeginAnimation(LevelProperty, new DoubleAnimation(level, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        BeginAnimation(AccentProperty, new ColorAnimation(accent, TimeSpan.FromMilliseconds(200)));
    }

    // волна качается, только пока её видно
    public void Sway(bool on)
    {
        if (kind != MeterKind.Wave) return;
        BeginAnimation(PhaseProperty, on ? new DoubleAnimation(0, Math.PI * 2, TimeSpan.FromMilliseconds(1500)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, level = Math.Max(0, Math.Min(1, (double)GetValue(LevelProperty)));
        if (w <= 0 || h <= 0) return;
        Color accent = (Color)GetValue(AccentProperty);
        if (kind == MeterKind.Bar)
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Track), null, new Rect(0, 0, w, h), h / 2, h / 2);
            if (level > 0) dc.DrawRoundedRectangle(new SolidColorBrush(accent), null, new Rect(0, 0, Math.Max(h, w * level), h), h / 2, h / 2);
        }
        else if (kind == MeterKind.Ring)
        {
            const double thick = 4.5;
            double r = Math.Min(w, h) / 2 - thick / 2;
            Point c = new Point(w / 2, h / 2);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Track), thick), c, r, r);
            Pen pen = new Pen(new SolidColorBrush(accent), thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (level >= 0.999) dc.DrawEllipse(null, pen, c, r, r);
            else if (level > 0)
            {
                double a = level * Math.PI * 2;
                StreamGeometry g = new StreamGeometry();
                using (StreamGeometryContext x = g.Open())
                {
                    x.BeginFigure(new Point(c.X, c.Y - r), false, false);
                    x.ArcTo(new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a)), new Size(r, r), 0, level > 0.5, SweepDirection.Clockwise, true, false);
                }
                dc.DrawGeometry(null, pen, g);
            }
        }
        else
        {
            double phase = (double)GetValue(PhaseProperty), top = h * (1 - level);
            double swing = 2.4 * Math.Min(1, Math.Min(level, 1 - level) * 10);   // у дна и у края волна стихает
            Color body = Ui.Deep(accent, 0.72);
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x70, accent.R, accent.G, accent.B)), null, Wave(w, h, top - swing * 0.6, swing, phase + 2.2));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0xD8, body.R, body.G, body.B)), null, Wave(w, h, top, swing, -phase));
        }
    }

    static Geometry Wave(double w, double h, double top, double swing, double phase)
    {
        StreamGeometry g = new StreamGeometry();
        using (StreamGeometryContext x = g.Open())
        {
            x.BeginFigure(new Point(0, h), true, true);
            for (double i = 0; i <= w + 2; i += 3) x.LineTo(new Point(i, Math.Max(0, Math.Min(h, top + swing * Math.Sin(i / w * Math.PI * 2 + phase)))), false, true);
            x.LineTo(new Point(w + 3, h), false, false);
        }
        return g;
    }
}

/* Одно место, где показывается громкость: появляется вместо того, что там было (instead), и уступает место обратно.
   Полоса выезжает снизу, круглая и «волна» раскрываются на обложке */
sealed class VolumeFace
{
    public readonly Grid Root = new Grid { IsHitTestVisible = false, Opacity = 0 };
    public readonly VolumeMeter Meter;
    public readonly TextBlock Icon, Number;
    readonly FrameworkElement instead;
    readonly MeterKind kind;
    readonly ScaleTransform zoom = new ScaleTransform(1, 1), beat = new ScaleTransform(1, 1);
    readonly TranslateTransform move = new TranslateTransform(), away = new TranslateTransform();
    bool shown;
    double value = -1;

    public VolumeFace(MeterKind kind, double size, FrameworkElement instead)
    {
        this.kind = kind;
        this.instead = instead;
        Meter = new VolumeMeter(kind);
        Number = Ui.Label("", size, Ui.White, FontWeights.SemiBold, Ui.Text);
        Number.TextTrimming = TextTrimming.None;
        Number.VerticalAlignment = VerticalAlignment.Center;
        Number.RenderTransformOrigin = new Point(0.5, 0.5);
        Number.RenderTransform = beat;
        Typography.SetNumeralAlignment(Number, FontNumeralAlignment.Tabular);
        Root.RenderTransformOrigin = new Point(0.5, 0.5);
        if (kind == MeterKind.Bar)
        {
            Root.RenderTransform = move;
            Icon = Ui.Label(Ui.Volume, size + 2, Ui.White, FontWeights.Normal, Ui.Icons);
            Icon.TextTrimming = TextTrimming.None;
            Icon.VerticalAlignment = VerticalAlignment.Center;
            Icon.Margin = new Thickness(0, 0, 9, 0);
            Meter.Height = 5;
            Meter.VerticalAlignment = VerticalAlignment.Center;
            Number.TextAlignment = TextAlignment.Right;
            Number.Width = size * 3.1;   // «100%» — шкала не прыгает
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(Meter, 1); Grid.SetColumn(Number, 2);
            Root.Children.Add(Icon); Root.Children.Add(Meter); Root.Children.Add(Number);
        }
        else
        {
            Root.Background = Ui.Brush((byte)(kind == MeterKind.Ring ? 0xB0 : 0x8C), 8, 9, 13);
            Number.HorizontalAlignment = HorizontalAlignment.Center;
            if (kind == MeterKind.Ring) { Meter.Width = Meter.Height = 54; Meter.RenderTransformOrigin = new Point(0.5, 0.5); Meter.RenderTransform = zoom; }
            Root.Children.Add(Meter); Root.Children.Add(Number);
        }
        if (instead != null) instead.RenderTransform = away;
    }

    static DoubleAnimation To(double to, double ms, IEasingFunction ease) { return new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease }; }
    static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    public void Show(double volume, Color accent)
    {
        double level = VolumeScale.Position(volume);   // как на ползунке
        if (Icon != null) Icon.Text = volume <= 0 ? Ui.Mute : level < 0.34 ? "\uE993" : level < 0.67 ? "\uE994" : "\uE995";
        Number.Text = VolumeScale.Text(volume);
        if (!shown)
        {
            shown = true;
            /* волна поднимается со дна, кольцо замыкается с нуля, полоса сразу на своём месте */
            Meter.Set(kind == MeterKind.Bar ? VolumeScale.Position(value < 0 ? volume : value) : 0, accent, false);
            Meter.Sway(true);
            Ui.Fade(Root, 1, 160);
            if (kind == MeterKind.Bar) move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = Out });
            if (kind == MeterKind.Ring)
            {
                DoubleAnimation open = new DoubleAnimation(0.7, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
                zoom.BeginAnimation(ScaleTransform.ScaleXProperty, open); zoom.BeginAnimation(ScaleTransform.ScaleYProperty, open);
            }
            if (instead != null)
            {
                instead.IsHitTestVisible = false;
                Ui.Fade(instead, 0, 130);
                away.BeginAnimation(TranslateTransform.YProperty, To(-8, 200, Out));
            }
        }
        else if (volume != value)
        {
            DoubleAnimation hit = new DoubleAnimation(volume > value ? 1.12 : 0.9, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = Out };
            beat.BeginAnimation(ScaleTransform.ScaleXProperty, hit); beat.BeginAnimation(ScaleTransform.ScaleYProperty, hit);
        }
        Meter.Set(level, accent, true);
        value = volume;
    }

    public void Hide()
    {
        if (!shown) return;
        shown = false;
        DoubleAnimation fade = To(0, 240, Out);
        fade.Completed += (s, e) => { if (!shown) Meter.Sway(false); };
        Root.BeginAnimation(UIElement.OpacityProperty, fade);
        if (kind == MeterKind.Bar) move.BeginAnimation(TranslateTransform.YProperty, To(9, 240, Out));
        if (instead == null) return;
        instead.IsHitTestVisible = true;
        Ui.Fade(instead, 1, 260);
        away.BeginAnimation(TranslateTransform.YProperty, To(0, 260, Out));
    }
}
