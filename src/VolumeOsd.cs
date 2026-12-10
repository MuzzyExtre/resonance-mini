using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

/* Громкость на экране: внизу по центру, пока её меняют, и ещё немного после. Нужна там, где самого регулятора
   не видно: горячие клавиши, вид «Панель задач», плеер. Фокус не забирает и клики пропускает — в игре не мешает. */
static class VolumeOsd
{
    const double BarWidth = 150;
    static Window window;
    static Border box, fill;
    static TextBlock icon, text;
    static DispatcherTimer hide, gone;

    internal static Border Build()
    {
        StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        icon = Ui.Label(Ui.Volume, 17, Ui.White, FontWeights.Normal, Ui.Icons);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.TextTrimming = TextTrimming.None;
        fill = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Ui.White, HorizontalAlignment = HorizontalAlignment.Left };
        Border track = new Border { Width = BarWidth, Height = 4, CornerRadius = new CornerRadius(2), Background = Ui.Brush(0x40, 255, 255, 255), Child = fill, Margin = new Thickness(13, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        text = Ui.Label("", 13.5, Ui.White, FontWeights.SemiBold, Ui.Text);
        text.Width = 46;   // «100%» и «4,8%» — шкала не прыгает
        text.TextAlignment = TextAlignment.Right;
        text.VerticalAlignment = VerticalAlignment.Center;
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        row.Children.Add(icon); row.Children.Add(track); row.Children.Add(text);
        return box = new Border
        {
            Width = 272, Height = 48, CornerRadius = new CornerRadius(12), Background = Ui.Brush(0xF2, 0x1C, 0x1E, 0x25),
            BorderBrush = Ui.Brush(0x30, 255, 255, 255), BorderThickness = new Thickness(1), Child = row
        };
    }

    internal static void Paint(double volume)
    {
        icon.Text = volume <= 0 ? Ui.Mute : Ui.Volume;
        fill.Width = BarWidth * VolumeScale.Position(volume);   // как на ползунке
        text.Text = VolumeScale.Text(volume);
    }

    // в потоке окна
    public static void Show(double volume)
    {
        if (window == null) Create();
        Paint(volume);
        hide.Stop(); gone.Stop();
        Place();
        if (!window.IsVisible) window.Show();
        Place();   // и поверх того, что успело встать выше
        Ui.Fade(box, 1, 100);
        hide.Start();
    }

    static void Create()
    {
        window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false, IsHitTestVisible = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Width = 272, Height = 48, Title = "Громкость", Content = Build()
        };
        box.Opacity = 0;
        IntPtr h = new WindowInteropHelper(window).EnsureHandle();
        const int ExStyle = -20, ClickThrough = 0x20, NoAltTab = 0x80, NoActivate = 0x08000000;
        SetWindowLong(h, ExStyle, GetWindowLong(h, ExStyle) | ClickThrough | NoAltTab | NoActivate);
        hide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
        gone = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        hide.Tick += (s, e) => { hide.Stop(); Ui.Fade(box, 0, 250); gone.Start(); };
        gone.Tick += (s, e) => { gone.Stop(); window.Hide(); };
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
            SetWindowPos(h, new IntPtr(-1), area.Left + (area.Width - w) / 2, area.Bottom - t * 3 / 2, 0, 0, NoSize | NoActivate);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Box box);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
}
