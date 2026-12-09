// Resonance Mini — мини-плеер на рабочем столе: плееры компьютера и, по желанию, Яндекс Станция.
// Запуск, один экземпляр (повторный запуск показывает окно), значок в трее,
// настройки (позиция, поверх окон) и автозапуск вместе с Windows
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

[assembly: AssemblyTitle("Resonance Mini")]

sealed class Settings
{
    public double X = double.NaN, Y = double.NaN;
    public bool Top = true, Mini, Overlay, Clear, Taskbar, AutoUpdate = true;
    public double BarOffset;                      // сдвиг полосы на панели задач
    public double BarWidth = MiniWindow.DefaultBarWidth;
    public string Outside = "classic";            // вид вне панели задач — в него виджет уходит на полный экран
    public string BarScreen = "";                 // на панели какого экрана; "" — основного
    public string Rates = "show";                 // лайк и дизлайк: show | hover | hide
    public string Source = "";                   // что показывать: "" — само, "station" или приложение-плеер
    public double Scale = 1, Fade, Glow = 70;   // размер виджета, прозрачность фона в покое, радиус свечения обложки
    public double Radius = 20;                  // скругление углов, как в первой версии

    static string FilePath { get { return Path.Combine(Station.Dir, "settings.json"); } }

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
                if (d.ContainsKey("taskbar")) s.Taskbar = d["taskbar"] is bool && (bool)d["taskbar"];
                if (d.ContainsKey("barOffset")) s.BarOffset = Convert.ToDouble(d["barOffset"], CultureInfo.InvariantCulture);
                if (d.ContainsKey("barWidth")) s.BarWidth = Convert.ToDouble(d["barWidth"], CultureInfo.InvariantCulture);
                if (d.ContainsKey("barScreen")) s.BarScreen = d["barScreen"] as string ?? "";
                if (d.ContainsKey("outside")) s.Outside = d["outside"] as string ?? "classic";
                if (d.ContainsKey("clear")) s.Clear = d["clear"] is bool && (bool)d["clear"];
                if (d.ContainsKey("autoUpdate")) s.AutoUpdate = !(d["autoUpdate"] is bool) || (bool)d["autoUpdate"];
                if (d.ContainsKey("overlay")) s.Overlay = d["overlay"] is bool && (bool)d["overlay"];
                if (d.ContainsKey("mini")) s.Mini = d["mini"] is bool && (bool)d["mini"];
                if (d.ContainsKey("source")) s.Source = d["source"] as string ?? "";
                if (d.ContainsKey("rates")) s.Rates = d["rates"] as string ?? "show";
                if (d.ContainsKey("scale")) s.Scale = Convert.ToDouble(d["scale"], CultureInfo.InvariantCulture);
                if (d.ContainsKey("fade")) s.Fade = Convert.ToDouble(d["fade"], CultureInfo.InvariantCulture);
                if (d.ContainsKey("glow")) s.Glow = Convert.ToDouble(d["glow"], CultureInfo.InvariantCulture);
                if (d.ContainsKey("radius")) s.Radius = Convert.ToDouble(d["radius"], CultureInfo.InvariantCulture);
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
        d["mini"] = Mini;
        d["overlay"] = Overlay;
        d["clear"] = Clear;
        d["taskbar"] = Taskbar;
        d["barOffset"] = Math.Round(BarOffset);
        d["barWidth"] = Math.Round(BarWidth);
        d["outside"] = Outside;
        d["barScreen"] = BarScreen;
        d["autoUpdate"] = AutoUpdate;
        d["source"] = Source;
        d["rates"] = Rates;
        d["scale"] = Math.Round(Scale, 2);
        d["fade"] = Math.Round(Fade, 2);
        d["glow"] = Math.Round(Glow);
        d["radius"] = Math.Round(Radius);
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
        if (args.Length >= 3 && args[0] == "--live") return Live(args);

        /* запущены обновлением: ждём, пока прежняя копия закроется и освободит место */
        bool updated = args.Length >= 2 && args[0] == "--updated";
        if (updated) WaitExit(args[1]);

        bool created;
        using (Mutex single = new Mutex(true, "Local\\ResonanceMini", out created))
        using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\ResonanceMini.Show"))
        {
            if (!created) { show.Set(); return 0; }   // уже запущен — пусть покажет окно
            Station.Init();
            Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Settings set = Settings.Load();
            MiniWindow w = new MiniWindow { Topmost = set.Top, ShowActivated = Array.IndexOf(args, "--no-activate") < 0 };
            w.SetLook(set.Scale, set.Fade, set.Glow, set.Radius);
            w.SetMini(set.Mini, false);
            w.SetClear(set.Clear, false);
            if (set.Overlay) w.SetOverlay(true, false);
            w.BarOffset = set.BarOffset;
            w.BarWidth = set.BarWidth;
            w.BarScreen = set.BarScreen;
            w.Outside = set.Outside;
            w.Rates = set.Rates;
            if (set.Taskbar) w.SetTaskbar(true, false);
            Place(w, set);

            WinForms.NotifyIcon tray = new WinForms.NotifyIcon();
            try { tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location); }
            catch { tray.Icon = System.Drawing.SystemIcons.Application; }
            tray.Text = "Resonance Mini";
            Action toggle = () => { if (w.IsVisible) w.Hide(); else { w.Show(); w.Activate(); } };
            tray.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) toggle(); };
            tray.MouseUp += (s, e) => { if (e.Button == WinForms.MouseButtons.Right) w.ShowTrayMenu(); };
            tray.Visible = true;

            Sources.Choice = set.Source;
            Sources.Load("widget", null);   // «Авто» начинает с того, что показывали в прошлый раз
            Hotkeys.Start(w.Hotkey);         // сочетания клавиш для музыки — общие с плеером
            Sources.YouTubeSnap = PlayerLink.YouTubeSnapshot;
            Sources.YouTubeCommand = PlayerLink.SendYouTubeControl;
            PlayerLink.TrackYouTube();
            w.SourceChanged = source => { set.Source = source; set.Save(); };
            w.TopmostChanged = top => { set.Top = top; set.Save(); };
            w.LookChanged = () => { set.Scale = w.Scale; set.Fade = w.Fade; set.Glow = w.Glow; set.Radius = w.Corner; set.Mini = w.Mini; set.Overlay = w.Overlay; set.Clear = w.Clear; set.Taskbar = w.Taskbar; set.Outside = w.Outside; set.Rates = w.Rates; set.BarWidth = w.BarWidth; set.BarOffset = w.BarOffset; set.Save(); };
            /* место пишется на диск сразу после перемещения (через секунду покоя), а не только при выходе:
               так оно не теряется ни при обновлении, ни при выключении компьютера */
            System.Windows.Threading.DispatcherTimer keep = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            keep.Tick += (s, e) => { keep.Stop(); set.Save(); };
            w.LocationChanged += (s, e) =>
            {
                Point at = w.Home;
                if (at.X <= -9000 || at.Y <= -9000 || double.IsNaN(at.X) || double.IsNaN(at.Y)) return;   // окно ещё не поставили на место
                set.X = at.X; set.Y = at.Y;
                keep.Stop(); keep.Start();
            };
            w.Moved = () => { Point at = w.Home; set.X = at.X; set.Y = at.Y; set.BarOffset = w.BarOffset; set.BarScreen = w.BarScreen; set.Save(); };   // место сохраняется сразу, а не только при выходе
            w.GetAutoUpdate = () => set.AutoUpdate;
            w.SetAutoUpdate = on => { set.AutoUpdate = on; set.Save(); };
            w.GetAutostart = () => { try { return Autostart; } catch { return false; } };
            w.SetAutostart = on => { try { Autostart = on; } catch { } };
            w.Quit = () => app.Shutdown();
            w.Hidden = () => tray.ShowBalloonTip(2500, "Resonance Mini", "Плеер в трее — нажмите на значок, чтобы вернуть", WinForms.ToolTipIcon.None);
            app.Exit += (s, e) => { Hotkeys.Stop(); set.Save(); tray.Visible = false; tray.Dispose(); };

            /* повторный запуск программы (например, из меню «Пуск») — показать окно */
            Thread waiter = new Thread(() =>
            {
                while (show.WaitOne())
                    w.Dispatcher.BeginInvoke(new Action(() => { w.Show(); w.Activate(); }));
            });
            waiter.IsBackground = true;
            waiter.Start();

            w.AttachGlass();
            w.Show();
            w.Start();
            Station.Touch();
            Players.Start();
            string self = Assembly.GetExecutingAssembly().Location;
            w.OpenPlayer = () => OpenPlayer(w, self);
            w.PlayerExe = Path.Combine(Path.GetDirectoryName(self), PlayerExe);
            w.ToPlayer = line => ToPlayer(Path.Combine(Path.GetDirectoryName(self), PlayerExe), line);
            Updater.CleanUp(self);
            if (updated)
            {
                /* по нажатию на уведомление — что изменилось в этой версии */
                EventHandler changes = (s, e) => Updater.ShowChanges(Updater.Current);
                tray.BalloonTipClicked += changes;
                tray.BalloonTipClosed += (s, e) => tray.BalloonTipClicked -= changes;
                tray.ShowBalloonTip(5000, "Resonance Mini", "Обновлено до версии " + Updater.Current + ". Нажмите, чтобы посмотреть, что нового", WinForms.ToolTipIcon.None);
            }
            StartUpdates(app, w, tray, set, self);
            app.Run();
        }
        return 0;
    }

    /* плеер — отдельная программа рядом с виджетом; нет её — берём из того же релиза на GitHub */
    const string PlayerExe = "ResonancePlayer.exe";

    static void OpenPlayer(MiniWindow w, string self)
    {
        string exe = Path.Combine(Path.GetDirectoryName(self), PlayerExe);
        if (File.Exists(exe)) { Launch(w, exe); return; }
        if (!Updater.TryBegin()) { w.Notify("Подождите, идёт загрузка", false); return; }
        w.Notify("Скачиваю плеер…", true);
        Task.Run(() =>
        {
            string error = null;
            try { Updater.Fetch(PlayerExe, exe); }
            catch (Exception e) { error = e.Message; Station.Log("плеер не скачался: " + e.Message); }
            Updater.End();
            w.Dispatcher.BeginInvoke(new Action(() => { if (error == null) Launch(w, exe); else w.Notify("Не получилось скачать плеер", false); }));
        });
    }

    /* команда плееру (из фонового потока): не открыт — запускаем его в трее и ждём, пока он начнёт слушать.
       null — плеер так и не ответил */
    static string ToPlayer(string exe, string line)
    {
        string answer = PlayerLink.Send(line, 800);
        if (answer != null || !File.Exists(exe)) return answer;
        try { Process.Start(exe, "--tray"); }
        catch (Exception e) { Station.Log("плеер не запустился: " + e.Message); return null; }
        for (int i = 0; i < 40; i++)
        {
            System.Threading.Thread.Sleep(300);
            answer = PlayerLink.Send(line, 500);
            if (answer != null) return answer;
        }
        return null;
    }

    static void Launch(MiniWindow w, string exe)
    {
        try { Process.Start(exe); }
        catch (Exception e) { Station.Log("плеер не открылся: " + e.Message); w.Notify("Плеер не открылся", false); }
    }

    static void WaitExit(string pid)
    {
        try
        {
            using (Process old = Process.GetProcessById(int.Parse(pid, CultureInfo.InvariantCulture))) old.WaitForExit(20000);
        }
        catch { }   // уже закрылась
    }

    /* автообновление: первая проверка через 20 секунд после запуска, дальше раз в 6 часов. Выключено в меню —
       сами не проверяем; «Проверить обновления» работает всегда */
    static void StartUpdates(Application app, MiniWindow w, WinForms.NotifyIcon tray, Settings set, string self)
    {
        DateTime next = DateTime.UtcNow.AddSeconds(20);
        Action<bool> check = byHand =>
        {
            if (!Updater.TryBegin()) return;
            if (byHand) w.Notify("Проверяю обновления…", true);
            System.Threading.Tasks.Task.Run(() =>
            {
                Release found = null;
                byte[] file = null;
                string error = null;
                Version player = null;
                /* плеер рядом обновляем вместе с виджетом (если он закрыт; открытый обновится сам) */
                bool open = false;
                try { player = Updater.Sibling(PlayerExe, Path.Combine(Path.GetDirectoryName(self), PlayerExe), out open); }
                catch (Exception e) { Station.Log("обновление плеера: " + e.Message); }
                /* плеер открыт и старее релиза — просим его обновиться: он поставит новую версию на стыке треков
                   и продолжит с того же места */
                if (open) Station.Log("обновление: плеер открыт, прошу его обновиться — " + (PlayerLink.Send("update", 800) ?? "не ответил"));
                if (player != null) Station.Log("обновление: плеер обновлён до версии " + player);
                try
                {
                    found = Updater.Check();
                    if (found != null) file = Updater.Download(found);
                }
                catch (Exception e) { error = e.Message; Station.Log("обновление: " + e.Message); }
                w.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (file == null)
                    {
                        Updater.End();
                        if (byHand) w.Notify(error != null ? "Не удалось проверить обновления" : player != null ? "Плеер обновлён до версии " + player.ToString(3) : "У вас последняя версия", error == null);
                        return;
                    }
                    /* пока пользуются виджетом, не перезапускаемся; выключили автообновление — не ставим */
                    System.Windows.Threading.DispatcherTimer wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    wait.Tick += (s, e) =>
                    {
                        if (!byHand && !set.AutoUpdate) { wait.Stop(); Updater.End(); return; }
                        if (!byHand && w.InUse) return;
                        wait.Stop();
                        Install(app, w, tray, self, found, file);
                    };
                    wait.Start();
                }));
            });
        };
        w.CheckUpdates = () => check(true);
        System.Windows.Threading.DispatcherTimer timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (s, e) =>
        {
            if (!set.AutoUpdate || DateTime.UtcNow < next) return;
            next = DateTime.UtcNow.AddHours(6);
            check(false);
        };
        timer.Start();
    }

    static void Install(Application app, MiniWindow w, WinForms.NotifyIcon tray, string self, Release release, byte[] file)
    {
        try
        {
            Updater.Replace(file, self, release.Version);
            try { Process.Start(self, "--updated " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture)); }
            catch { Updater.Restore(self); throw; }
            Station.Log("обновление: поставлена версия " + release.Version);
            app.Shutdown();
        }
        catch (Exception e)
        {
            Updater.End();
            Station.Log("обновление: " + e.Message);
            w.Notify("Не удалось обновиться", false);
            tray.ShowBalloonTip(4000, "Resonance Mini", "Вышла версия " + release.Version + ", но установить её не получилось. Скачайте с GitHub.", WinForms.ToolTipIcon.Warning);
        }
    }

    /* хотя бы краешек виджета на экране — оставляем как было: его могли нарочно прижать к самому краю */
    static bool OnScreen(Settings s, Rect screens, double width)
    {
        if (double.IsNaN(s.X) || double.IsNaN(s.Y)) return false;
        Rect seen = Rect.Intersect(screens, new Rect(s.X, s.Y, width, 68));   // у оверлея на экране видна только обложка
        return !seen.IsEmpty && seen.Width >= 20 && seen.Height >= 20;
    }

    // окно на прежнем месте, если оно ещё на экране; иначе — справа внизу над панелью задач
    static void Place(MiniWindow w, Settings s)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -10000; w.Top = -10000;
        /* место запоминаем сразу: пока ставим окно по горизонтали, сохранение места уже срабатывает
           и переписало бы вертикаль в настройках временным значением */
        Settings saved = new Settings { X = s.X, Y = s.Y };
        w.SourceInitialized += (o, e) =>
        {
            Rect area = SystemParameters.WorkArea, all = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            w.UpdateLayout();
            double width = w.ActualWidth > 0 ? w.ActualWidth : 428, height = w.ActualHeight > 0 ? w.ActualHeight : 128;
            if (OnScreen(saved, all, w.Overlay ? 68 : width)) { w.Left = saved.X; w.Top = saved.Y; }
            else { w.Left = area.Right - width - 4; w.Top = area.Bottom - height - 4; }
        };
    }

    // состояние для проверки вида: playing | paused | long | idle | login | search | notfound | menu (+liked, +hover, +mini, +overlay)
    static Snapshot Sample(string full)
    {
        Snapshot s = new Snapshot { Phase = "connected", Name = "Станция Мини", Volume = 0.4, Account = "example.login" };
        string state = full.Split('+')[0];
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
        else if (state == "idle") { s.Phase = "idle"; }
        else if (state == "search") { s.Phase = "search"; }
        else if (state == "notfound") { s.Phase = "search"; s.Note = "колонка не найдена в домашней сети"; }
        if (s.HasTrack) { s.Id = "33311009"; s.CanRate = true; s.Liked = full.Contains("+liked"); }
        return s;
    }

    static BitmapSource Picture(string path)
    {
        if (path == null || !File.Exists(path)) return null;
        BitmapImage b = new BitmapImage();
        b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.UriSource = new Uri(Path.GetFullPath(path)); b.EndInit(); b.Freeze();
        return b;
    }

    // --shot файл.png состояние [обложка] [масштаб] — снимок окна без колонки и без показа на экране
    static int Shot(string[] args)
    {
        Application app = new Application();
        MiniWindow w = new MiniWindow();
        string full = args.Length > 2 ? args[2] : "playing", state = full.Split('+')[0];
        bool hover = full.Contains("+hover");
        Snapshot s = Sample(full);
        w.SetLook(args.Length > 4 ? double.Parse(args[4], CultureInfo.InvariantCulture) : 1, 0, args.Length > 5 ? double.Parse(args[5], CultureInfo.InvariantCulture) : 70, 20);
        BitmapSource cover = Picture(args.Length > 3 ? args[3] : null);
        if (full.Contains("+mini")) w.SetMini(true, false);
        if (full.Contains("+nohearts")) w.Rates = "hide";
        if (full.Contains("+hearthover")) w.Rates = "hover";
        if (full.Contains("+overlay")) w.SetOverlay(true, false);
        if (full.Contains("+mirror")) w.Mirror();
        if (full.Contains("+player"))
        {
            /* снимок меню с настоящим входом и плеером рядом: команды никуда не уходят */
            Station.Init();
            w.PlayerExe = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), PlayerExe);
            w.ToPlayer = line => null;
            w.PreloadPlaylists();
        }
        w.Preview(s, s.HasTrack ? cover : null, hover);
        FrameworkElement root;
        if (state == "menu") root = w.BuildMenu(args.Length > 3 && args[3].StartsWith("page:") ? args[3].Substring(5) : "");
        else
        {
            root = (FrameworkElement)w.Content;
            w.Content = null;
        }
        /* под плеером — размытая обложка: так выглядит размытый Windows фон */
        System.Windows.Controls.Grid stage = new System.Windows.Controls.Grid { Background = new SolidColorBrush(Color.FromRgb(0x5A, 0x6B, 0x86)) };
        if (cover != null && state != "menu")
        {
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            System.Windows.Controls.Image under = new System.Windows.Controls.Image
            {
                Source = cover, Stretch = Stretch.UniformToFill, Width = root.DesiredSize.Width, Height = root.DesiredSize.Height,
                Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 30 }
            };
            stage.Children.Add(under);
            stage.ClipToBounds = true;
        }
        stage.Children.Add(root);
        stage.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        stage.Arrange(new Rect(stage.DesiredSize));
        stage.UpdateLayout();
        if (state != "menu") w.Preview(s, s.HasTrack ? cover : null, hover);   // повторно — когда размеры уже известны
        stage.UpdateLayout();
        double k = 2;
        RenderTargetBitmap rtb = new RenderTargetBitmap((int)Math.Ceiling(stage.ActualWidth * k), (int)Math.Ceiling(stage.ActualHeight * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
        rtb.Render(stage);
        PngBitmapEncoder enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using (FileStream f = File.Create(args[1])) enc.Save(f);
        return 0;
    }

    // --live файл.png состояние [картинка] — настоящее окно на экране поверх картинки и снимок экрана:
    // проверка размытого Windows фона. К колонке не подключается
    static int Live(string[] args)
    {
        Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Snapshot s = Sample(args[2]);
        BitmapSource picture = Picture(args.Length > 3 ? args[3] : null);
        Window under = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, Left = 40, Top = 40, Width = 560, Height = 210 };
        if (picture != null) under.Content = new System.Windows.Controls.Image { Source = picture, Stretch = Stretch.UniformToFill };
        under.Show();
        MiniWindow w = new MiniWindow { Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual, Left = 70, Top = 80, ShowActivated = false };
        w.SetLook(1, 0, args.Length > 4 ? double.Parse(args[4], CultureInfo.InvariantCulture) : 70, args.Length > 6 ? double.Parse(args[6], CultureInfo.InvariantCulture) : 20);
        if (args[2].Contains("+clear")) { w.SetClear(true, false); w.SetLook(1, args[2].Contains("+full") ? 1 : 0.7, 70, 20); }
        w.AttachGlass();
        w.Show();
        BitmapSource cover = args.Length > 5 ? Picture(args[5]) : picture;
        w.Preview(s, s.HasTrack ? cover : null, args[2].Contains("+hover"));
        System.Windows.Threading.DispatcherTimer t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        t.Tick += (o, e) =>
        {
            t.Stop();
            Point a = w.PointToScreen(new Point(0, 0)), b = w.PointToScreen(new Point(w.ActualWidth, w.ActualHeight));
            int pad = 20;
            using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap((int)(b.X - a.X) + pad * 2, (int)(b.Y - a.Y) + pad * 2))
            {
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
                    g.CopyFromScreen((int)a.X - pad, (int)a.Y - pad, 0, 0, bmp.Size);
                bmp.Save(args[1]);
            }
            w.Close(); under.Close(); app.Shutdown();
        };
        t.Start();
        app.Run();
        return 0;
    }
}
