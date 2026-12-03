// Размытый фон под виджетом. Основной способ — композиция Windows (Windows 10 1903+ и 11): отдельное
// окно-подложка под виджетом с «живым» размытием того, что под ним (HostBackdropBrush), обрезанным
// скруглённым прямоугольником любого радиуса — без тени и без системного скругления.
// Если композиция недоступна — старое размытие всего прямоугольника окна (SetWindowCompositionAttribute)
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WC = Windows.UI.Composition;

[ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICompositorDesktopInterop
{
    void CreateDesktopWindowTarget(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool isTopmost, out IntPtr target);
}

static class Glass
{
    [StructLayout(LayoutKind.Sequential)]
    struct AccentPolicy { public int State, Flags; public uint Color; public int Animation; }

    [StructLayout(LayoutKind.Sequential)]
    struct CompositionData { public int Attribute; public IntPtr Data; public int Size; }

    [DllImport("user32.dll")]
    static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionData data);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // запасной вариант: Windows размывает весь прямоугольник окна (углы при этом прямые)
    public static bool Enable(IntPtr hwnd) { return Accent(hwnd, 3); }
    public static void Disable(IntPtr hwnd) { Accent(hwnd, 0); }

    static bool Accent(IntPtr hwnd, int state)
    {
        try
        {
            AccentPolicy a = new AccentPolicy { State = state };
            int size = Marshal.SizeOf(a);
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(a, p, false);
                CompositionData d = new CompositionData { Attribute = 19, Data = p, Size = size };
                return SetWindowCompositionAttribute(hwnd, ref d) != 0;
            }
            finally { Marshal.FreeHGlobal(p); }
        }
        catch { return false; }
    }
}

// окно-подложка: только размытый фон со скруглёнными углами; мышь проходит насквозь, фокус не берёт
sealed class Backdrop : Window
{
    [StructLayout(LayoutKind.Sequential)] struct DQOptions { public int Size, Type, Apartment; }
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(DQOptions o, out IntPtr ctrl);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

    static IntPtr queue;
    WC.Compositor compositor;
    WC.Desktop.DesktopWindowTarget target;
    WC.SpriteVisual visual;
    WC.CompositionRoundedRectangleGeometry shape;
    public bool Ok { get; private set; }
    public double Alpha { set { if (Ok) visual.Opacity = (float)value; } }   // для плавной смены вида
    public bool Clear = false;   // прозрачное стекло: размытия нет, сквозь виджет видно всё как есть

    public Backdrop()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000; Top = -10000; Width = 10; Height = 10;
        SourceInitialized += (s, e) => Init(new WindowInteropHelper(this).Handle);
    }

    void Init(IntPtr h)
    {
        try
        {
            /* сквозь мышь, без фокуса, не в Alt+Tab */
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x08000000 | 0x80);
            int on = 1;
            Glass.DwmSetWindowAttribute(h, 17, ref on, 4);   // DWMWA_USE_HOSTBACKDROPBRUSH
            if (queue == IntPtr.Zero && CreateDispatcherQueueController(new DQOptions { Size = 12, Type = 2, Apartment = 2 }, out queue) != 0) return;
            compositor = new WC.Compositor();
            IntPtr t;
            ((ICompositorDesktopInterop)(object)compositor).CreateDesktopWindowTarget(h, false, out t);
            target = (WC.Desktop.DesktopWindowTarget)Marshal.GetObjectForIUnknown(t);
            Marshal.Release(t);
            visual = compositor.CreateSpriteVisual();
            visual.Brush = compositor.CreateHostBackdropBrush();
            shape = compositor.CreateRoundedRectangleGeometry();
            visual.Clip = compositor.CreateGeometricClip(shape);
            target.Root = visual;
            Ok = true;
        }
        catch { Ok = false; }
    }

    // место и размер — как у виджета (в точках WPF), радиус — в точках экрана WPF. show — какая часть окна
    // сейчас видна: при раскрытии оверлея окно подложки стоит на месте, растёт только эта область
    public void Place(Rect r, Rect show, double radius)
    {
        if (!Ok) return;
        if (Left != r.Left) Left = r.Left;
        if (Top != r.Top) Top = r.Top;
        double w = Math.Max(1, r.Width), h = Math.Max(1, r.Height);
        if (Width != w) Width = w;
        if (Height != h) Height = h;
        PresentationSource src = PresentationSource.FromVisual(this);
        double kx = src != null ? src.CompositionTarget.TransformToDevice.M11 : 1, ky = src != null ? src.CompositionTarget.TransformToDevice.M22 : 1;
        visual.IsVisible = !Clear;
        visual.Size = new System.Numerics.Vector2((float)(r.Width * kx), (float)(r.Height * ky));
        shape.Offset = new System.Numerics.Vector2((float)(show.X * kx), (float)(show.Y * ky));
        shape.Size = new System.Numerics.Vector2((float)(show.Width * kx), (float)(show.Height * ky));
        shape.CornerRadius = new System.Numerics.Vector2((float)(radius * kx), (float)(radius * ky));
    }
}
