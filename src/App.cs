// Resonance Mini — мини-плеер для Яндекс Станции на рабочем столе.
// Запуск, один экземпляр (повторный запуск показывает окно), значок в трее,
// настройки (позиция, поверх окон) и автозапуск вместе с Windows
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

sealed class Settings
{
    public double X = double.NaN, Y = double.NaN;
    public bool Top = true;

    static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"); } }

    public static Settings Load()
    {
        Settings s = new Settings();
        try
        {
            Dictionary<string, object> d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(FilePath)) as Dictionary<string, object>;
            if (d != null)
            {
                if (d.ContainsKey("x") && d.ContainsKey("y"))
                {
                    s.X = Convert.ToDouble(d["x"], CultureInfo.InvariantCulture);
                    s.Y = Convert.ToDouble(d["y"], CultureInfo.InvariantCulture);
                }
                if (d.ContainsKey("top")) s.Top = (bool)d["top"];
            }
        }
        catch { }
        return s;
    }

    public void Save()
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        if (!double.IsNaN(X)) { d["x"] = Math.Round(X); d["y"] = Math.Round(Y); }
        d["top"] = Top;
        try { File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(d)); } catch { }
    }
}

static class App
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "ResonanceMini";

    static bool Autostart
    {
        get
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null;
        }
        set
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (value) k.SetValue(RunName, "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"");
                else k.DeleteValue(RunName, false);
            }
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--shot") return Shot(args);

        bool created;
        using (Mutex single = new Mutex(true, "Local\\ResonanceMini", out created))
        using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\ResonanceMini.Show"))
        {
            if (!created) { show.Set(); return 0; }   // уже запущен — пусть покажет окно
            Station.Init();
            Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Settings set = Settings.Load();
            MiniWindow w = new MiniWindow { Topmost = set.Top };
            Place(w, set);

            WinForms.NotifyIcon tray = new WinForms.NotifyIcon();
            try { tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location); }
            catch { tray.Icon = System.Drawing.SystemIcons.Application; }
            tray.Text = "Resonance Mini";
            Action toggle = () => { if (w.IsVisible) w.Hide(); else { w.Show(); w.Activate(); } };
            tray.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) toggle(); };
            WinForms.ContextMenuStrip cm = new WinForms.ContextMenuStrip();
            cm.Items.Add("Показать / скрыть", null, (s, e) => toggle());
            cm.Items.Add("Закрыть", null, (s, e) => app.Shutdown());
            tray.ContextMenuStrip = cm;
            tray.Visible = true;

            w.TopmostChanged = top => { set.Top = top; set.Save(); };
            w.LocationChanged += (s, e) => { set.X = w.Left; set.Y = w.Top; };
            w.GetAutostart = () => { try { return Autostart; } catch { return false; } };
            w.SetAutostart = on => { try { Autostart = on; } catch { } };
            w.Quit = () => app.Shutdown();
            w.Hidden = () => tray.ShowBalloonTip(2500, "Resonance Mini", "Плеер в трее — нажмите на значок, чтобы вернуть", WinForms.ToolTipIcon.None);
            app.Exit += (s, e) => { set.Save(); tray.Visible = false; tray.Dispose(); };

            /* повторный запуск программы (например, из меню «Пуск») — показать окно */
            Thread waiter = new Thread(() =>
            {
                while (show.WaitOne())
                    w.Dispatcher.BeginInvoke(new Action(() => { w.Show(); w.Activate(); }));
            });
            waiter.IsBackground = true;
            waiter.Start();

            w.Show();
            w.Start();
            Station.Touch();
            app.Run();
        }
        return 0;
    }

    // окно на прежнем месте, если оно ещё на экране; иначе — справа внизу над панелью задач
    static void Place(MiniWindow w, Settings s)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -10000; w.Top = -10000;
        w.SourceInitialized += (o, e) =>
        {
            Rect area = SystemParameters.WorkArea, all = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            w.UpdateLayout();
            double width = w.ActualWidth > 0 ? w.ActualWidth : 428, height = w.ActualHeight > 0 ? w.ActualHeight : 128;
            if (!double.IsNaN(s.X) && all.Contains(new Point(s.X + 40, s.Y + 40))) { w.Left = s.X; w.Top = s.Y; }
            else { w.Left = area.Right - width - 4; w.Top = area.Bottom - height - 4; }
        };
    }

    // --shot файл.png состояние [обложка] — снимок окна без колонки (для проверки вида)
    static int Shot(string[] args)
    {
        Application app = new Application();
        MiniWindow w = new MiniWindow();
        Snapshot s = new Snapshot { Phase = "connected", Name = "Станция Мини", Volume = 0.4 };
        string state = args.Length > 2 ? args[2] : "playing";
        if (state == "playing" || state == "paused")
        {
            s.HasTrack = true; s.Playing = state == "playing"; s.Title = "Are You With Me"; s.Artist = "Lost Frequencies";
            s.Duration = 138; s.Progress = 47; s.HasNext = s.HasPrev = true;
        }
        else if (state == "long")
        {
            s.HasTrack = true; s.Playing = true; s.Title = "Очень длинное название трека, которое не помещается целиком";
            s.Artist = "Исполнитель с длинным именем, feat. Ещё Один Исполнитель"; s.Duration = 245; s.Progress = 200;
        }
        else if (state == "login") { s.Phase = "login"; s.Link = "https://passport.yandex.ru/am/push/qrsecure?track_id=0123456789abcdef0123456789abcdef&magic=preview"; }
        else if (state == "search") { s.Phase = "search"; }
        else if (state == "notfound") { s.Phase = "search"; s.Note = "колонка не найдена в домашней сети"; }
        BitmapSource cover = null;
        if (args.Length > 3 && File.Exists(args[3]))
        {
            BitmapImage b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.UriSource = new Uri(Path.GetFullPath(args[3])); b.EndInit(); b.Freeze();
            cover = b;
        }
        w.Preview(s, s.HasTrack ? cover : null);
        /* окно не показываем: содержимое — на цветную подложку, чтобы видеть тень и прозрачность */
        FrameworkElement root = (FrameworkElement)w.Content;
        w.Content = null;
        System.Windows.Controls.Grid stage = new System.Windows.Controls.Grid { Background = new SolidColorBrush(Color.FromRgb(0x5A, 0x6B, 0x86)) };
        stage.Children.Add(root);
        stage.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        stage.Arrange(new Rect(stage.DesiredSize));
        stage.UpdateLayout();
        w.Preview(s, s.HasTrack ? cover : null);   // повторно — когда размеры уже известны
        stage.UpdateLayout();
        double k = 2;
        RenderTargetBitmap rtb = new RenderTargetBitmap((int)Math.Ceiling(stage.ActualWidth * k), (int)Math.Ceiling(stage.ActualHeight * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
        rtb.Render(stage);
        PngBitmapEncoder enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using (FileStream f = File.Create(args[1])) enc.Save(f);
        return 0;
    }
}
