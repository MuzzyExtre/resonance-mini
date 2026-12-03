// Плавность: переезд обложки к другому краю и смена вида на время полного экрана
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

sealed partial class MiniWindow
{
    const double SlideMs = 340, FadeOutMs = 160, FadeInMs = 280;
    bool changing;                 // идёт растворение при смене вида

    // ---------- обложка меняет сторону ----------
    FrameworkElement[] Moving { get { return new FrameworkElement[] { art, textBox, rail, glowLayer }; } }

    // где сейчас на экране обложка, текст и кнопки; null — показывать переезд нечему
    Point[] Spots()
    {
        if (!IsVisible || !IsLoaded || changing || PresentationSource.FromVisual(this) == null) return null;
        FrameworkElement[] all = Moving;
        Point[] at = new Point[all.Length];
        for (int i = 0; i < all.Length; i++) at[i] = all[i].PointToScreen(new Point(0, 0));
        /* свечение — холст во всю карточку: он «стоит» вместе с обложкой */
        at[3] = at[0];
        return at;
    }

    // раскладка уже новая: пускаем каждую часть с прежнего места на новое
    void Slide(Point[] before)
    {
        if (before == null) return;
        foreach (FrameworkElement el in Moving) el.RenderTransform = Transform.Identity;
        UpdateLayout();
        Point[] after = Spots();
        if (after == null) return;
        Matrix device = PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice;
        double kx = device.M11 * zoom.ScaleX, ky = device.M22 * zoom.ScaleY;
        FrameworkElement[] all = Moving;
        Panel.SetZIndex(art, 3);   // обложка проезжает над текстом
        for (int i = 0; i < all.Length; i++)
        {
            double dx = (before[i].X - after[i].X) / kx, dy = (before[i].Y - after[i].Y) / ky;
            if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5) continue;
            TranslateTransform move = new TranslateTransform();
            all[i].RenderTransform = move;
            move.BeginAnimation(TranslateTransform.XProperty, Glide(dx, 0, SlideMs));
            move.BeginAnimation(TranslateTransform.YProperty, Glide(dy, 0, SlideMs));
        }
        /* текст и кнопки по дороге чуть гаснут, чтобы не мельтешить под обложкой */
        foreach (FrameworkElement el in new FrameworkElement[] { textBox, rail })
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0.15, el.Opacity, TimeSpan.FromMilliseconds(SlideMs)) { FillBehavior = FillBehavior.Stop });
    }

    static DoubleAnimation Glide(double from, double to, double ms)
    {
        return new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }, FillBehavior = FillBehavior.Stop };
    }

    // ---------- смена вида: растворились, переоделись, проявились ----------
    public void Morph(Action change)
    {
        if (changing) return;
        if (!IsVisible) { change(); return; }
        changing = true;
        Ease(FadeOutMs, 1, 0, () =>
        {
            try { change(); UpdateLayout(); }
            catch (Exception e) { Station.Log("смена вида: " + e.Message); }
            /* новому окну нужен кадр, чтобы встать на место, — проявляемся после него */
            Dispatcher.BeginInvoke(new Action(() => Ease(FadeInMs, 0, 1, () => changing = false)), System.Windows.Threading.DispatcherPriority.Loaded);
        });
    }

    // кадр за кадром вместе с отрисовкой экрана: виджет, подложка с размытием и лёгкое «приближение»
    void Ease(double ms, double from, double to, Action done)
    {
        Stopwatch time = Stopwatch.StartNew();
        ScaleTransform pop = new ScaleTransform(1, 1);
        card.RenderTransformOrigin = new Point(0.5, 0.5);
        card.RenderTransform = pop;
        EventHandler frame = null;
        Action<double> draw = v =>
        {
            card.Opacity = v;
            pop.ScaleX = pop.ScaleY = 0.94 + 0.06 * v;
            if (under != null) under.Alpha = v;
        };
        draw(from);
        frame = (s, e) =>
        {
            double t = Math.Min(1, time.Elapsed.TotalMilliseconds / ms);
            double smooth = to > from ? 1 - Math.Pow(1 - t, 3) : t * t;
            draw(from + (to - from) * smooth);
            if (t < 1) return;
            CompositionTarget.Rendering -= frame;
            if (to >= 1) card.RenderTransform = Transform.Identity;
            done();
        };
        CompositionTarget.Rendering += frame;
    }
}
