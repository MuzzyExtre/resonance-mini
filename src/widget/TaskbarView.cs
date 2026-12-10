// Вид «Панель задач»: узкая прозрачная полоса прямо на панели задач — обложка, название и кнопки.
// Своих кнопок внутрь панели Windows 11 программам добавлять не даёт, поэтому это отдельное окно, которое
// стоит на панели слева от значков у часов и держится поверх неё. Мышью его можно передвинуть вдоль панели
// и на панель другого экрана. Когда что-то развёрнуто на весь экран, виджет на это время принимает тот вид,
// которым пользовались вне панели задач, а потом возвращается на панель.
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

sealed partial class MiniWindow
{
    internal const double DefaultBarWidth = 328;
    const double MinBarWidth = 240, MaxBarWidth = 640, BarTrayGap = 4;

    bool taskbar, barDocked;
    double barOffset;              // на сколько правый край полосы отодвинут влево от значков у часов
    double barH = 48;
    double barWidth = DefaultBarWidth, barLayoutWidth = DefaultBarWidth;
    TaskPanel resizePanel;
    Area resizeBarRect;
    double resizeBarX;
    Point floating;                // где стояло окно в обычном виде — туда и вернётся
    Grid bar;
    Border barHover;
    Grid barSecond;                // вторая строка: исполнитель, а пока меняют громкость — она
    ImageBrush barArt;
    TextBlock barNote, barTitle, barArtist;
    IconButton barPrev, barPlay, barNext, barLike, barDislike;
    bool barButtonsHover;

    // «при наведении»: место под лайк и дизлайк остаётся, сами значки проявляются, когда мышь на кнопках
    void ShowBarRates()
    {
        if (barLike == null) return;
        bool on = rates != "hover" || barButtonsHover;
        foreach (IconButton b in new[] { barLike, barDislike }) { b.IsHitTestVisible = on; Ui.Fade(b, on ? 1 : 0, on ? 150 : 300); }
    }
    DispatcherTimer barWatch;
    bool barLight;                 // светлая панель задач — тёмный текст

    bool suspended;                // на время полного экрана полоса уступила обычному виду
    Point restSpot, shownSpot;     // место вне панели и куда виджет встал на время полного экрана
    int fullTicks;
    string outside = "classic";    // вид вне панели задач: classic | mini | overlay
    public bool Taskbar { get { return taskbar || suspended; } }
    public string Outside { get { return outside; } set { outside = value == "mini" || value == "overlay" ? value : "classic"; } }
    public double BarOffset { get { return barOffset; } set { barOffset = Math.Max(0, value); } }
    public double BarWidth
    {
        get { return barWidth; }
        set { barWidth = double.IsNaN(value) || double.IsInfinity(value) ? DefaultBarWidth : Clamp(value, MinBarWidth, MaxBarWidth); }
    }

    void SetBarWidth(double width, bool save)
    {
        BarWidth = Math.Round(width);
        PlaceBar(true);
        if (save) Saved();
    }

    public void SetTaskbar(bool on, bool save)
    {
        if (suspended)
        {
            /* вид выбрали сами, пока шёл полный экран, — на панель он больше не вернётся сам */
            suspended = false;
            if (barWatch != null) barWatch.Stop();
            if (!on) { if (save) Saved(); return; }
        }
        if (on == taskbar) return;
        if (on)
        {
            if (save || overlay || mini) outside = overlay ? "overlay" : mini ? "mini" : "classic";
            LeaveOverlay();
            mini = false;
            floating = new Point(Left, Top);
            taskbar = true; barDocked = false;
            barLayoutWidth = barWidth;
            Topmost = true;        // под панелью задач полосы не видно
            if (TopmostChanged != null && save) TopmostChanged(true);
            ShowState(last);
            if (IsLoaded) DockBar();
        }
        else
        {
            LeaveTaskbar();
            ShowState(last);
        }
        ApplyFade(false);
        ApplyCorners();
        if (save) Saved();
    }

    void LeaveTaskbar()
    {
        if (!taskbar) return;
        bool docked = barDocked;
        taskbar = false; barDocked = false;
        if (barWatch != null) barWatch.Stop();
        Opacity = 1; IsHitTestVisible = true;
        if (bar != null) bar.Visibility = Visibility.Collapsed;
        card.Height = double.NaN;
        card.Width = mini ? MiniW : CardW;
        anchorPending = false;
        tint.Visibility = frame.Visibility = Visibility.Visible;
        zoom.ScaleX = zoom.ScaleY = scale;
        if (under != null) under.Clear = clear;
        layoutKey = -1;
        if (docked) { Left = floating.X; Top = floating.Y; }
    }

    // ---------- полный экран ----------
    // раз в 400 мс: стоим на панели или, пока что-то на весь экран, показываемся обычным виджетом
    void WatchBar()
    {
        if ((!taskbar && !suspended) || changing) return;
        TaskPanel p = Chosen(Panels());
        if (p != null && !SettingsOpen && !(menu != null && menu.IsOpen) && Mouse.LeftButton != MouseButtonState.Pressed)
        {
            bool full = FullScreen(p.Monitor);
            /* несколько раз подряд — чтобы не дёргаться, пока приложение разворачивается и расставляет окна */
            fullTicks = full == suspended ? 0 : fullTicks + 1;
            if (fullTicks >= (full ? 2 : 3))
            {
                fullTicks = 0;
                if (full) Morph(Suspend); else Morph(Resume);
                return;
            }
        }
        PlaceBar();
    }

    public void Suspend()
    {
        if (!taskbar || !barDocked) return;
        restSpot = floating;
        LeaveTaskbar();
        suspended = true;
        mini = outside == "mini";
        card.Width = mini ? MiniW : CardW;
        ShowState(last);
        UpdateLayout();
        if (outside == "overlay") { SetOverlay(true, false); Dock(restSpot); }
        else
        {
            /* место могли запомнить у самого низа, под панелью задач — на время полного экрана целиком на экране */
            double w = card.Width * scale, h = ActualHeight;
            Left = Clamp(restSpot.X, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - w);
            Top = Clamp(restSpot.Y, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - h);
        }
        UpdateLayout();
        UpdateSide();
        shownSpot = Home;
        ApplyFade(false);
        ApplyCorners();
        barWatch.Start();
    }

    public void Resume()
    {
        if (!suspended) return;
        /* перетащили во время полного экрана — запоминаем новое место, иначе остаётся прежнее */
        Point now = Home;
        Point rest = Math.Abs(now.X - shownSpot.X) > 1 || Math.Abs(now.Y - shownSpot.Y) > 1 ? now : restSpot;
        LeaveOverlay();
        mini = false;
        suspended = false;
        anchorPending = false;
        SetTaskbar(true, false);
        floating = rest;
        anchorPending = false;
        PlaceBar();
        if (keeper != null) keeper.Nudge();
        Saved();
    }

    // ---------- сама полоса ----------
    void BuildBar()
    {
        bar = new Grid { Margin = new Thickness(4, 0, 4, 0) };
        barHover = new Border { CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Margin = new Thickness(0, 4, 0, 4) };
        bar.Children.Add(barHover);
        Grid row = new Grid { Margin = new Thickness(6, 0, 2, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid art = new Grid { Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center };
        art.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = Ui.Brush(0x30, 128, 128, 128) });
        barNote = Ui.Label(Ui.Note, 15, Ui.Faint, FontWeights.Normal, Ui.Icons);
        barNote.HorizontalAlignment = HorizontalAlignment.Center; barNote.VerticalAlignment = VerticalAlignment.Center;
        art.Children.Add(barNote);
        barArt = new ImageBrush { Stretch = Stretch.UniformToFill };
        art.Children.Add(new Rectangle { RadiusX = 6, RadiusY = 6, Fill = barArt });
        row.Children.Add(art);

        StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 1) };
        barTitle = Ui.Label("", 12, Ui.White, FontWeights.SemiBold, Ui.Text);
        barArtist = Ui.Label("", 11, Ui.Dim, FontWeights.Normal, Ui.Text);
        barSecond = new Grid();
        barSecond.Children.Add(barArtist);
        words.Children.Add(barTitle); words.Children.Add(barSecond);
        Grid.SetColumn(words, 1);
        row.Children.Add(words);

        StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
        buttons.MouseEnter += (s, e) => { barButtonsHover = true; ShowBarRates(); };
        buttons.MouseLeave += (s, e) => { barButtonsHover = false; ShowBarRates(); };
        barPrev = new IconButton(Ui.Prev, 28, 12, false);
        barPlay = new IconButton(Ui.Play, 30, 13, false);
        barNext = new IconButton(Ui.Next, 28, 12, false);
        barLike = new IconButton(Ui.Heart, 28, 12, false);
        barDislike = new IconButton(Ui.Dislike, 28, 12, false);
        barPrev.Click += () => prev.PerformClick();
        barPlay.Click += () => play.PerformClick();
        barNext.Click += () => next.PerformClick();
        barLike.Click += () => Rate(true);
        barDislike.Click += () => Rate(false);
        Ui.Tip(barDislike, "Не нравится — сразу следующий трек");
        Ui.Tip(barLike, "Мне нравится");
        foreach (IconButton b in new[] { barDislike, barPrev, barPlay, barNext, barLike }) buttons.Children.Add(b);
        Grid.SetColumn(buttons, 2);
        row.Children.Add(buttons);
        bar.Children.Add(row);

        bar.MouseEnter += (s, e) => barHover.Background = Ui.Brush(0x22, 128, 128, 128);
        bar.MouseLeave += (s, e) => barHover.Background = Brushes.Transparent;
        card.Children.Insert(card.Children.IndexOf(toast), bar);   // подсказки остаются поверх
        if (coverUri.Length > 0) BarCover((artFront ? artA : artB).Source as BitmapSource);
    }

    /* вызывается из ShowState: true — раскладку сделали здесь. На экране входа полоса уступает обычному окну */
    bool ApplyBar(bool linking, Snapshot s)
    {
        if (!taskbar) return false;
        if (bar == null) BuildBar();
        if (linking)
        {
            bar.Visibility = Visibility.Collapsed;
            tint.Visibility = frame.Visibility = Visibility.Visible;
            card.Height = double.NaN;
            return false;
        }
        zoom.ScaleX = zoom.ScaleY = 1;   // размер задаёт высота панели задач
        card.Width = barLayoutWidth; card.Height = barH;
        card.Clip = null;
        player.Visibility = moreLogin.Visibility = Visibility.Collapsed;
        glowLayer.Visibility = Visibility.Collapsed;
        tint.Visibility = frame.Visibility = Visibility.Collapsed;
        bar.Visibility = Visibility.Visible;
        toastText.MaxWidth = Math.Max(0, barLayoutWidth - 60);
        toast.Padding = new Thickness(11, 3, 13, 4);
        if (under != null) under.Clear = true;   // фон — сама панель задач

        bool track = s.HasTrack;
        barTitle.Text = track ? s.Title : "Включите музыку";
        barArtist.Text = track ? s.Artist : s.Name.Length > 0 ? s.Name : "Resonance Mini";
        bool controlsOn = s.Phase == "connected";
        barPlay.Visibility = controlsOn ? Visibility.Visible : Visibility.Collapsed;
        bool youtube = s.Source == YouTubeMusic.Source;
        barPrev.Visibility = controlsOn && track && (!youtube || s.HasPrev) ? Visibility.Visible : Visibility.Collapsed;
        barNext.Visibility = controlsOn && track && (!youtube || s.HasNext) ? Visibility.Visible : Visibility.Collapsed;
        barPlay.Glyph = track && s.Playing ? Ui.Pause : Ui.Play;
        bool can = track && s.CanRate;
        bool fresh = s.Id == rateId && (DateTime.UtcNow - rateAt).TotalSeconds < 5;
        bool loved = fresh ? rateLike : can && s.Liked, hated = fresh ? rateDislike : can && s.Disliked;
        liked = loved; disliked = hated;   // по ним Rate решает, поставить оценку или снять
        barLike.Visibility = barDislike.Visibility = (can || track && s.RatePending) && rates != "hide" ? Visibility.Visible : Visibility.Collapsed;
        ShowBarRates();
        barLike.Glyph = loved ? Ui.HeartFill : Ui.Heart;
        if (!track) { barArt.ImageSource = null; barNote.Visibility = Visibility.Visible; }
        PaintBar(loved, hated);
        return true;
    }

    // цвета под тему панели задач
    void PaintBar(bool loved, bool hated)
    {
        Brush text = barLight ? Ui.Brush(255, 0x14, 0x16, 0x1C) : Ui.White;
        barTitle.Foreground = text;
        barArtist.Foreground = barLight ? Ui.Brush(0xB0, 0x14, 0x16, 0x1C) : Ui.Dim;
        barPrev.GlyphBrush = barPlay.GlyphBrush = barNext.GlyphBrush = text;
        barLike.GlyphBrush = loved ? Ui.Love : text;
        barDislike.GlyphBrush = hated ? Ui.Love : text;
    }

    void BarCover(BitmapSource img)
    {
        if (barArt == null) return;
        barArt.ImageSource = img;
        barNote.Visibility = img != null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- место на панели задач ----------
    /* всё — в пикселях экрана: у мониторов бывает разный масштаб, и точки WPF между ними не сравнить */
    [StructLayout(LayoutKind.Sequential)] public struct Area
    {
        public int Left, Top, Right, Bottom;
        public bool Holds(int x, int y) { return x >= Left && x < Right && y >= Top && y < Bottom; }
    }
    [StructLayout(LayoutKind.Sequential)] struct Screenful { public int Size; public Area Monitor, Work; public int Flags; }
    delegate bool EachWindow(IntPtr h, IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumWindows(EachWindow each, IntPtr arg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Area r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref Screenful info);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    // панель задач одного экрана
    public sealed class TaskPanel
    {
        public string Id = "";         // по месту экрана: переживает перезапуск
        public Area Rect, Monitor;
        public int Anchor;             // правее полоса не заходит: там значки и часы
        public double Scale = 1;
        public bool Primary;
    }

    public static Func<System.Collections.Generic.List<TaskPanel>> Panels = FindPanels;   // подменяется в проверках

    string barScreen = "";         // "" — основной экран
    public string BarScreen { get { return barScreen; } set { barScreen = value ?? ""; } }

    static string ClassOf(IntPtr h)
    {
        StringBuilder cls = new StringBuilder(64);
        GetClassName(h, cls, 64);
        return cls.ToString();
    }

    // основная панель задач и панели остальных экранов (горизонтальные); основная — первой
    static System.Collections.Generic.List<TaskPanel> FindPanels()
    {
        System.Collections.Generic.List<TaskPanel> list = new System.Collections.Generic.List<TaskPanel>();
        EnumWindows((h, arg) =>
        {
            string c = ClassOf(h);
            bool primary = c == "Shell_TrayWnd";
            if (!primary && c != "Shell_SecondaryTrayWnd") return true;
            TaskPanel p = new TaskPanel { Primary = primary };
            IntPtr monitor = MonitorFromWindow(h, 2);
            Screenful s = new Screenful(); s.Size = Marshal.SizeOf(s);
            if (!GetWindowRect(h, out p.Rect) || !GetMonitorInfo(monitor, ref s)) return true;
            if (p.Rect.Right - p.Rect.Left < p.Rect.Bottom - p.Rect.Top) return true;   // вертикальная — не поддерживается
            p.Monitor = s.Monitor;
            try { uint x, y; if (GetDpiForMonitor(monitor, 0, out x, out y) == 0 && x > 0) p.Scale = x / 96.0; } catch { }
            p.Id = s.Monitor.Left + "," + s.Monitor.Top;
            Area t;
            IntPtr tray = FindWindowEx(h, IntPtr.Zero, "TrayNotifyWnd", null);
            bool known = tray != IntPtr.Zero && GetWindowRect(tray, out t) && t.Left > p.Rect.Left + (p.Rect.Right - p.Rect.Left) / 3;
            /* на дополнительных экранах значков нет, только часы — оставляем под них место */
            p.Anchor = known ? TrayLeft(tray) : p.Rect.Right - (int)((primary ? 260 : 130) * p.Scale);
            if (primary) list.Insert(0, p); else list.Add(p);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    static int TrayLeft(IntPtr tray) { Area t; GetWindowRect(tray, out t); return t.Left; }

    // панель выбранного экрана; его отключили — основная
    TaskPanel Chosen(System.Collections.Generic.List<TaskPanel> panels)
    {
        foreach (TaskPanel p in panels) if (p.Id == barScreen) return p;
        return panels.Count > 0 ? panels[0] : null;
    }

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);

    /* есть ли на этом экране приложение на весь экран. Смотрим окна сверху вниз, а не только активное: поверх
       полноэкранного браузера то и дело всплывают его подсказки и меню, и по активному окну виджет дёргался бы.
       Небольшие окна пропускаем; первым попалось большое обычное — значит, полный экран закрыт им */
    static bool FullScreen(Area monitor)
    {
        bool full = false;
        uint self = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        long screen = (long)(monitor.Right - monitor.Left) * (monitor.Bottom - monitor.Top);
        EnumWindows((h, arg) =>
        {
            const int ClickThrough = 0x20, Cloaked = 14;
            if (!IsWindowVisible(h) || IsIconic(h) || (GetWindowLong(h, -20) & ClickThrough) != 0) return true;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            int cloaked;
            if (pid == self || (DwmGetWindowAttribute(h, Cloaked, out cloaked, 4) == 0 && cloaked != 0)) return true;
            string c = ClassOf(h);
            if (c == "Progman" || c == "WorkerW" || c.StartsWith("Shell_") || c.StartsWith("Windows.UI.Core")) return true;
            Area w;
            if (!GetWindowRect(h, out w)) return true;
            if (w.Left <= monitor.Left && w.Top <= monitor.Top && w.Right >= monitor.Right && w.Bottom >= monitor.Bottom) { full = true; return false; }
            long seen = (long)Math.Max(0, Math.Min(w.Right, monitor.Right) - Math.Max(w.Left, monitor.Left))
                      * Math.Max(0, Math.Min(w.Bottom, monitor.Bottom) - Math.Max(w.Top, monitor.Top));
            return seen < screen / 2;
        }, IntPtr.Zero);
        return full;
    }

    static bool LightTaskbar()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                return k != null && Equals(k.GetValue("SystemUsesLightTheme"), 1);
        }
        catch { return false; }
    }

    void DockBar()
    {
        if (!taskbar) return;
        if (barWatch == null)
        {
            barWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            barWatch.Tick += (s, e) => WatchBar();
        }
        barDocked = true;
        barWatch.Start();
        PlaceBar();
    }

    /* следим за панелью задач: сменили разрешение, тему, значков у часов стало больше, кто-то на весь экран */
    void PlaceBar(bool resizing = false)
    {
        if (!taskbar || !barDocked || hwnd == IntPtr.Zero || (!resizing && Mouse.LeftButton == MouseButtonState.Pressed)) return;
        TaskPanel p = resizePanel ?? Chosen(Panels());
        if (p == null) return;
        barLight = LightTaskbar();
        double s = p.Scale, h = Math.Max(32, Math.Min(64, (p.Rect.Bottom - p.Rect.Top) / s));
        double layoutWidth = BarWidthOn(p);
        if (Math.Abs(h - barH) > 0.5 || layoutWidth != barLayoutWidth)
        {
            barH = h;
            barLayoutWidth = layoutWidth;
            ShowState(last);
        }
        bool linking = login.Visibility == Visibility.Visible;
        int width = (int)Math.Round((linking ? CardW * scale : barLayoutWidth) * s);
        int x = (int)Math.Round(Math.Max(p.Rect.Left, p.Anchor - width - (BarTrayGap + barOffset) * s));
        int y = linking ? p.Rect.Top - (int)Math.Round((ActualHeight + 4) * s) : p.Rect.Top + (int)Math.Round((p.Rect.Bottom - p.Rect.Top - barH * s) / 2);
        Area now;
        if (GetWindowRect(hwnd, out now) && (now.Left != x || now.Top != y))
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);   // только переместить
    }

    double BarWidthOn(TaskPanel panel)
    {
        return Math.Min(barWidth, Math.Max(1, (panel.Anchor - panel.Rect.Left) / panel.Scale - BarTrayGap));
    }

    bool BeginBarResize(MouseEventArgs e)
    {
        TaskPanel panel = Chosen(Panels());
        if (panel == null || !GetWindowRect(hwnd, out resizeBarRect)) return false;
        resizePanel = panel;
        resizeBarX = PointToScreen(e.GetPosition(this)).X;
        return true;
    }

    void ResizeBar(double x, int edge)
    {
        TaskPanel panel = resizePanel;
        double scale = panel.Scale;
        double right = panel.Anchor - BarTrayGap * scale;
        bool moveLeft = edge == 1;
        double delta = (x - resizeBarX) / scale;
        double initialWidth = (resizeBarRect.Right - resizeBarRect.Left) / scale;
        double available = (moveLeft ? resizeBarRect.Right - panel.Rect.Left : right - resizeBarRect.Left) / scale;
        double width = Clamp(initialWidth + (moveLeft ? -delta : delta), MinBarWidth, Math.Max(MinBarWidth, Math.Min(MaxBarWidth, available)));
        BarWidth = width;
        double fixedRight = moveLeft ? resizeBarRect.Right : resizeBarRect.Left + BarWidthOn(panel) * scale;
        BarOffset = (right - fixedRight) / scale;
        PlaceBar(true);
    }

    // перетаскивание: вдоль панели или на панель другого экрана; место запоминается
    void DragBar()
    {
        Area before, after;
        GetWindowRect(hwnd, out before);
        try { DragMove(); } catch { }
        if (GetWindowRect(hwnd, out after) && (Math.Abs(after.Left - before.Left) > 1 || Math.Abs(after.Top - before.Top) > 1))
            DropBar(after);
        PlaceBar();
    }

    // куда отпустили: берём панель того экрана, где оказалась середина полосы
    public void DropBar(Area window)
    {
        System.Collections.Generic.List<TaskPanel> panels = Panels();
        int cx = (window.Left + window.Right) / 2, cy = (window.Top + window.Bottom) / 2;
        TaskPanel target = null;
        foreach (TaskPanel p in panels) if (p.Monitor.Holds(cx, cy)) target = p;
        if (target == null) { Toast("Там нет панели задач", false); return; }
        barScreen = target.Primary ? "" : target.Id;
        int width = (int)Math.Round(BarWidthOn(target) * target.Scale);
        /* ширина окна на экране с другим масштабом уже другая — считаем от левого края */
        barOffset = Math.Max(0, (target.Anchor - width - window.Left) / target.Scale - BarTrayGap);
    }

    // выбор экрана из меню — полоса встаёт у часов
    void MoveBar(TaskPanel p)
    {
        barScreen = p.Primary ? "" : p.Id;
        barOffset = 0;
        PlaceBar();
        if (Moved != null) Moved();
    }

    void AddScreens(StackPanel items)
    {
        System.Collections.Generic.List<TaskPanel> panels = Panels();
        items.Children.Add(Rule());
        if (panels.Count < 2) { items.Children.Add(Note("Для другого экрана включите в параметрах панели задач Windows показ на всех экранах")); return; }
        TaskPanel chosen = Chosen(panels);
        int n = 1;
        foreach (TaskPanel p in panels)
        {
            TaskPanel panel = p;
            string name = "Экран " + n++ + (p.Primary ? " (основной)" : "") + " — " + (p.Monitor.Right - p.Monitor.Left) + "×" + (p.Monitor.Bottom - p.Monitor.Top);
            items.Children.Add(MenuItem(name, chosen != null && chosen.Id == p.Id, () => MoveBar(panel)));
        }
    }
}
