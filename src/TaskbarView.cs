// Вид «Панель задач»: узкая прозрачная полоса прямо на панели задач — обложка, название и кнопки.
// Своих кнопок внутрь панели Windows 11 программам добавлять не даёт, поэтому это отдельное окно, которое
// стоит на панели слева от значков у часов и держится поверх неё. По горизонтали его можно передвинуть
// мышью; на весь экран (игра, видео) — прячется.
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
    const double BarW = 300;

    bool taskbar, barDocked;
    double barOffset;              // на сколько правый край полосы отодвинут влево от значков у часов
    double barH = 48;
    Point floating;                // где стояло окно в обычном виде — туда и вернётся
    Grid bar;
    Border barHover;
    ImageBrush barArt;
    TextBlock barNote, barTitle, barArtist;
    IconButton barPrev, barPlay, barNext, barLike;
    DispatcherTimer barWatch;
    bool barLight;                 // светлая панель задач — тёмный текст

    public bool Taskbar { get { return taskbar; } }
    public double BarOffset { get { return barOffset; } set { barOffset = Math.Max(0, value); } }

    public void SetTaskbar(bool on, bool save)
    {
        if (on == taskbar) return;
        if (on)
        {
            LeaveOverlay();
            mini = false;
            floating = new Point(Left, Top);
            taskbar = true; barDocked = false;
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
        tint.Visibility = frame.Visibility = Visibility.Visible;
        zoom.ScaleX = zoom.ScaleY = scale;
        if (under != null) under.Clear = clear;
        layoutKey = -1;
        if (docked) { Left = floating.X; Top = floating.Y; }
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
        words.Children.Add(barTitle); words.Children.Add(barArtist);
        Grid.SetColumn(words, 1);
        row.Children.Add(words);

        StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        barPrev = new IconButton(Ui.Prev, 28, 12, false);
        barPlay = new IconButton(Ui.Play, 30, 13, false);
        barNext = new IconButton(Ui.Next, 28, 12, false);
        barLike = new IconButton(Ui.Heart, 28, 12, false);
        barPrev.Click += () => prev.PerformClick();
        barPlay.Click += () => play.PerformClick();
        barNext.Click += () => next.PerformClick();
        barLike.Click += () => { Rate(true); barLike.Pulse(); };
        buttons.Children.Add(barPrev); buttons.Children.Add(barPlay); buttons.Children.Add(barNext); buttons.Children.Add(barLike);
        Grid.SetColumn(buttons, 2);
        row.Children.Add(buttons);
        bar.Children.Add(row);

        bar.MouseEnter += (s, e) => barHover.Background = Ui.Brush(0x22, 128, 128, 128);
        bar.MouseLeave += (s, e) => barHover.Background = Brushes.Transparent;
        card.Children.Insert(card.Children.IndexOf(toast), bar);   // подсказки остаются поверх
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
        card.Width = BarW; card.Height = barH;
        card.Clip = null;
        player.Visibility = moreLogin.Visibility = Visibility.Collapsed;
        glowLayer.Visibility = Visibility.Collapsed;
        tint.Visibility = frame.Visibility = Visibility.Collapsed;
        bar.Visibility = Visibility.Visible;
        toastText.MaxWidth = BarW - 60;
        toast.Padding = new Thickness(11, 3, 13, 4);
        if (under != null) under.Clear = true;   // фон — сама панель задач

        bool track = s.HasTrack;
        barTitle.Text = track ? s.Title : "Включите музыку";
        barArtist.Text = track ? s.Artist : s.Name.Length > 0 ? s.Name : "Resonance Mini";
        bool controlsOn = s.Phase == "connected";
        barPlay.Visibility = controlsOn ? Visibility.Visible : Visibility.Collapsed;
        barPrev.Visibility = barNext.Visibility = controlsOn && track ? Visibility.Visible : Visibility.Collapsed;
        barPlay.Glyph = track && s.Playing ? Ui.Pause : Ui.Play;
        bool can = track && s.CanRate;
        bool loved = can && (s.Id == rateId && (DateTime.UtcNow - rateAt).TotalSeconds < 5 ? rateLike : s.Liked);
        barLike.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
        barLike.Glyph = loved ? Ui.HeartFill : Ui.Heart;
        if (!track) { barArt.ImageSource = null; barNote.Visibility = Visibility.Visible; }
        PaintBar(loved);
        return true;
    }

    // цвета под тему панели задач
    void PaintBar(bool loved)
    {
        Brush text = barLight ? Ui.Brush(255, 0x14, 0x16, 0x1C) : Ui.White;
        barTitle.Foreground = text;
        barArtist.Foreground = barLight ? Ui.Brush(0xB0, 0x14, 0x16, 0x1C) : Ui.Dim;
        barPrev.GlyphBrush = barPlay.GlyphBrush = barNext.GlyphBrush = text;
        barLike.GlyphBrush = loved ? Ui.Love : text;
    }

    void BarCover(BitmapSource img)
    {
        if (barArt == null) return;
        barArt.ImageSource = img;
        barNote.Visibility = img != null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- место на панели задач ----------
    [StructLayout(LayoutKind.Sequential)] struct Area { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Screenful { public int Size; public Area Monitor, Work; public int Flags; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Area r);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref Screenful info);

    // панель задач и левый край значков у часов — в точках WPF
    bool FindTaskbar(out Rect panel, out double trayLeft)
    {
        panel = Rect.Empty; trayLeft = 0;
        PresentationSource src = PresentationSource.FromVisual(this);
        IntPtr shell = FindWindow("Shell_TrayWnd", null);
        Area r, t;
        if (src == null || shell == IntPtr.Zero || !GetWindowRect(shell, out r)) return false;
        Matrix m = src.CompositionTarget.TransformFromDevice;
        panel = new Rect(m.Transform(new Point(r.Left, r.Top)), m.Transform(new Point(r.Right, r.Bottom)));
        if (panel.Width < panel.Height) return false;   // вертикальная панель задач — не поддерживается
        IntPtr tray = FindWindowEx(shell, IntPtr.Zero, "TrayNotifyWnd", null);
        trayLeft = tray != IntPtr.Zero && GetWindowRect(tray, out t) && t.Left > r.Left + (r.Right - r.Left) / 3
            ? m.Transform(new Point(t.Left, t.Top)).X : panel.Right - 260;
        return true;
    }

    // на мониторе с панелью задач кто-то развернулся на весь экран
    static bool FullScreen()
    {
        IntPtr front = GetForegroundWindow(), shell = FindWindow("Shell_TrayWnd", null);
        if (front == IntPtr.Zero || shell == IntPtr.Zero) return false;
        StringBuilder cls = new StringBuilder(64);
        GetClassName(front, cls, 64);
        string c = cls.ToString();
        if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c.StartsWith("Windows.UI.Core")) return false;
        Area w;
        Screenful s = new Screenful(); s.Size = Marshal.SizeOf(s);
        IntPtr monitor = MonitorFromWindow(shell, 2);
        if (MonitorFromWindow(front, 2) != monitor || !GetWindowRect(front, out w) || !GetMonitorInfo(monitor, ref s)) return false;
        return w.Left <= s.Monitor.Left && w.Top <= s.Monitor.Top && w.Right >= s.Monitor.Right && w.Bottom >= s.Monitor.Bottom;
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
            barWatch.Tick += (s, e) => PlaceBar();
        }
        barDocked = true;
        barWatch.Start();
        PlaceBar();
    }

    /* следим за панелью задач: сменили разрешение, тему, значков у часов стало больше, кто-то на весь экран */
    void PlaceBar()
    {
        if (!taskbar || !barDocked || Mouse.LeftButton == MouseButtonState.Pressed) return;
        Rect panel; double trayLeft;
        if (!FindTaskbar(out panel, out trayLeft)) return;
        bool away = FullScreen() && !(menu != null && menu.IsOpen);
        Opacity = away ? 0 : 1; IsHitTestVisible = !away;
        barLight = LightTaskbar();
        double h = Math.Max(32, Math.Min(64, panel.Height));
        if (Math.Abs(h - barH) > 0.5) { barH = h; ShowState(last); }
        bool linking = login.Visibility == Visibility.Visible;
        double x = Clamp(trayLeft - BarW - 4 - barOffset, panel.Left, Math.Max(panel.Left, trayLeft - BarW));
        double y = linking ? panel.Top - ActualHeight - 4 : panel.Top + (panel.Height - barH) / 2;
        if (Math.Abs(Left - x) > 0.5) Left = x;
        if (Math.Abs(Top - y) > 0.5) Top = y;
    }

    // перетаскивание — только вдоль панели; новое место запоминается
    void DragBar()
    {
        double before = Left;
        try { DragMove(); } catch { }
        Rect panel; double trayLeft;
        if (Math.Abs(Left - before) > 1 && FindTaskbar(out panel, out trayLeft)) barOffset = Math.Max(0, trayLeft - 4 - BarW - Left);
        PlaceBar();
    }
}
