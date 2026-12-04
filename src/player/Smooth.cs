// Плавность: прокрутка колесом докатывается до места, а не прыгает; раздел появляется мягко
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

static class Smooth
{
    sealed class State { public double Target, Pos; public bool Running; public DateTime Last; }

    // колесо над host листает viewer плавно: каждый щелчок добавляет путь, а движение замедляется к концу
    public static void Scroll(UIElement host, Func<ScrollViewer> viewer)
    {
        State st = new State();
        host.PreviewMouseWheel += (s, e) =>
        {
            ScrollViewer v = viewer();
            if (v == null || v.ScrollableHeight <= 0 || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (!st.Running) st.Target = st.Pos = v.VerticalOffset;
            st.Target = Math.Max(0, Math.Min(v.ScrollableHeight, st.Target - e.Delta * 0.95));
            if (st.Running) return;
            st.Running = true;
            st.Last = DateTime.UtcNow;
            EventHandler tick = null;
            tick = (o, a) =>
            {
                DateTime now = DateTime.UtcNow;
                double dt = Math.Min(0.05, (now - st.Last).TotalSeconds);
                st.Last = now;
                st.Target = Math.Min(st.Target, v.ScrollableHeight);
                double diff = st.Target - st.Pos;
                if (Math.Abs(diff) < 0.6 || !v.IsVisible)
                {
                    v.ScrollToVerticalOffset(st.Target);
                    CompositionTarget.Rendering -= tick;
                    st.Running = false;
                    return;
                }
                st.Pos += diff * (1 - Math.Pow(0.002, dt / 0.3));   // почти весь путь — за треть секунды, без рывков при любой частоте кадров
                v.ScrollToVerticalOffset(st.Pos);
            };
            CompositionTarget.Rendering += tick;
        };
    }

    // ширина столбца сетки за ms миллисекунд (0 — сразу); новый вызов подхватывает с того места, где был прошлый
    public static void Column(ColumnDefinition c, double to, int ms)
    {
        double from = c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth;
        if (ms <= 0 || Math.Abs(from - to) < 0.5) { Stop(c); c.Width = new GridLength(to); return; }
        Tween(c, from, to, ms, v => c.Width = new GridLength(v));
    }

    static readonly System.Collections.Generic.Dictionary<object, EventHandler> running = new System.Collections.Generic.Dictionary<object, EventHandler>();

    static void Stop(object key)
    {
        EventHandler old;
        if (running.TryGetValue(key, out old)) { CompositionTarget.Rendering -= old; running.Remove(key); }
    }

    // значение от from до to с замедлением к концу, по кадрам экрана
    public static void Tween(object key, double from, double to, int ms, Action<double> set)
    {
        Stop(key);
        DateTime start = DateTime.UtcNow;
        EventHandler tick = null;
        tick = (s, e) =>
        {
            double t = Math.Min(1, (DateTime.UtcNow - start).TotalMilliseconds / ms);
            set(from + (to - from) * (1 - Math.Pow(1 - t, 3)));
            if (t >= 1) Stop(key);
        };
        running[key] = tick;
        CompositionTarget.Rendering += tick;
    }

    // раздел только что открыли: проступает и чуть поднимается на место
    public static void Arrive(UIElement el)
    {
        TranslateTransform t = el.RenderTransform as TranslateTransform;
        if (t == null) el.RenderTransform = t = new TranslateTransform();
        IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
    }
}
