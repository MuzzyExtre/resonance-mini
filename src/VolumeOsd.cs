using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

/* Громкость на экране: внизу по центру, пока её меняют, и ещё немного после. Нужна для горячих клавиш,
   когда ни виджета, ни плеера перед глазами нет. Фокус не забирает и клики пропускает — в игре не мешает. */
static class VolumeOsd
{
    const double Width = 272, Height = 48, Room = 12;   // вокруг — место, чтобы выезжать и для тени
    static Window window;
    static VolumeFace face;
    static Border box;
    static TranslateTransform rise;
    static DispatcherTimer hide, gone;

    static void Build()
    {
        face = new VolumeFace(MeterKind.Bar, 13.5, null);
        face.Root.Margin = new Thickness(17, 0, 17, 0);
        rise = new TranslateTransform();
        box = new Border
        {
            Width = Width, Height = Height, CornerRadius = new CornerRadius(Height / 2), Background = Ui.Brush(0xF2, 0x1C, 0x1E, 0x25), Margin = new Thickness(Room), Opacity = 0,
            BorderThickness = new Thickness(1), Child = face.Root, RenderTransform = rise
        };
    }

    // в потоке окна
    public static void Show(double volume, Color accent)
    {
        if (window == null) Create();
        bool fresh = !hide.IsEnabled;
        hide.Stop(); gone.Stop();
        box.BorderBrush = Ui.Brush(0x66, accent.R, accent.G, accent.B);
        Place();
        if (!window.IsVisible) window.Show();
        Place();   // и поверх того, что успело встать выше
        face.Show(volume, accent);
        Ui.Fade(box, 1, 140);
        if (fresh) rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)) { From = Room, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        hide.Start();
    }

    static void Create()
    {
        Build();
        window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false, IsHitTestVisible = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Width = Width + Room * 2, Height = Height + Room * 2, Title = "Громкость", Content = box
        };
        IntPtr h = new WindowInteropHelper(window).EnsureHandle();
        const int ExStyle = -20, ClickThrough = 0x20, NoAltTab = 0x80, NoActivate = 0x08000000;
        SetWindowLong(h, ExStyle, GetWindowLong(h, ExStyle) | ClickThrough | NoAltTab | NoActivate);
        hide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
        gone = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        hide.Tick += (s, e) => { hide.Stop(); Ui.Fade(box, 0, 250); rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Room, TimeSpan.FromMilliseconds(280))); gone.Start(); };
        gone.Tick += (s, e) => { gone.Stop(); window.Hide(); face.Hide(); };
    }

    // на экране, где мышь. Считаем в пикселях: у экранов бывает разный масштаб
    static void Place()
    {
        IntPtr h = new WindowInteropHelper(window).Handle;
        System.Drawing.Rectangle area = WinForms.Screen.FromPoint(WinForms.Cursor.Position).WorkingArea;
        const uint NoSize = 1, NoActivate = 0x10;
        /* сначала на нужный экран — там окно примет его масштаб, — потом по центру уже в новом размере */
        for (int i = 0; i < 2; i++)
        {
            Box r;
            if (!GetWindowRect(h, out r)) return;
            int w = r.Right - r.Left, t = r.Bottom - r.Top;
            SetWindowPos(h, new IntPtr(-1), area.Left + (area.Width - w) / 2, area.Bottom - t * 5 / 4, 0, 0, NoSize | NoActivate);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Box box);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
}
