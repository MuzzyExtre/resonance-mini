// Resonance Плеер — отдельная программа: своя музыка и плейлисты Яндекс Музыки. Виджет видит его через
// Windows, как Spotify. Здесь — запуск (один экземпляр), значок в трее и обновление
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

[assembly: AssemblyTitle("Resonance Плеер")]

static class PlayerApp
{
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

    static string Inbox { get { return Path.Combine(Station.Dir, "player-open.txt"); } }   // файлы от повторного запуска

    [STAThread]
    static int Main(string[] args)
    {
        // Ранее установленное расширение может ещё попытаться запустить свой хост.
        if (args.Length > 0 && args[0].StartsWith("chrome-extension://", StringComparison.Ordinal)) return 1;
        EmbeddedWebRuntime.Register();
        return Run(args);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static int Run(string[] args)
    {
        Updater.Asset = "ResonancePlayer.exe";
        if (args.Length >= 3 && args[0] == "--shot") return Shot(args);
        bool updated = args.Length >= 2 && args[0] == "--updated";
        string was = updated && args.Length >= 3 ? args[2] : "front";   // каким было окно до обновления
        if (updated) WaitExit(args[1]);

        bool hidden = Array.IndexOf(args, "--tray") >= 0;   // автозапуск с Windows: только значок в трее
        if (hidden) was = "tray";
        List<string> files = new List<string>();
        if (!updated) foreach (string a in args) if (!a.StartsWith("--")) try { files.Add(Path.GetFullPath(a)); } catch { }

        bool created;
        using (Mutex single = new Mutex(true, "Local\\ResonancePlayer", out created))
        using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\ResonancePlayer.Show"))
        {
            if (!created)
            {
                /* уже открыт: передаём ему файлы и просим выйти вперёд */
                if (files.Count > 0) try { File.WriteAllLines(Inbox, files.ToArray()); } catch { }
                AllowSetForegroundWindow(-1);
                show.Set();
                return 0;
            }
            Station.Init();
            Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Library.Load();
            Sources.Load("player", Sources.Own);   // открыли плеер — на виду его собственная музыка
            Engine.Init(app.Dispatcher);
            PlayerWindow w = new PlayerWindow();
            Hotkeys.Start(w.Hotkey);   // сочетания клавиш для музыки — общие с виджетом
            Sources.YouTubeSnap = w.YouTubeSnapshot;
            Sources.YouTubeCommand = w.YouTubeCommand;
            w.Quit = () => { w.ReleaseYouTubePlayer(); app.Shutdown(); };
            if (!Engine.ResumeLast()) w.Resume();   // где остановились в прошлый раз — на паузе
            if (updated) Engine.TakeHandoff();   // после обновления — ровно то, что играло, и играет дальше

            WinForms.NotifyIcon tray = new WinForms.NotifyIcon();
            try { tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); }
            catch { tray.Icon = System.Drawing.SystemIcons.Application; }
            tray.Text = "Resonance Плеер";
            tray.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) w.Open(); };
            tray.MouseUp += (s, e) => { if (e.Button == WinForms.MouseButtons.Right) w.TrayMenu(w.Quit); };
            tray.Visible = true;

            bool told = false;
            w.CloseRequested = () =>
            {
                /* музыка играет или идёт скачивание — прячемся в трей, иначе крестик закрывает программу */
                bool loading = Downloads.Busy;
                if (!Engine.Playing && !loading) { w.Quit(); return; }
                w.Hide();
                if (told && !loading) return;
                told = true;
                tray.ShowBalloonTip(3000, "Resonance Плеер", loading ? "Скачивание идёт дальше. Выйти можно из меню значка" : "Музыка играет дальше. Выйти можно из меню значка", WinForms.ToolTipIcon.None);
            };
            app.Exit += (s, e) => { Hotkeys.Stop(); YouTubeAudio.Stop(); Engine.Remember(); Engine.SaveLast(true); Library.Save(); Engine.Stop(); tray.Visible = false; tray.Dispose(); };
            /* место в треке запоминаем и по ходу — на случай, если компьютер выключат, не закрыв плеер */
            DispatcherTimer keep = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            keep.Tick += (s, e) => { if (Engine.Current != null) { Engine.Remember(); Engine.SaveLast(false); Library.Save(); } };
            keep.Start();

            Thread waiter = new Thread(() =>
            {
                while (show.WaitOne())
                    w.Dispatcher.BeginInvoke(new Action(() => { w.Open(); OpenFiles(w, TakeInbox()); }));
            });
            waiter.IsBackground = true;
            waiter.Start();

            string self = Assembly.GetExecutingAssembly().Location;
            Updater.CleanUp(self);
            Autostart.Follow(PlayerWindow.RunName, self, "--tray");
            if (updated) tray.ShowBalloonTip(3000, "Resonance Плеер", "Обновлено до версии " + Updater.Current, WinForms.ToolTipIcon.None);
            StartUpdates(app, w, self);

            Station.Touch();
            Players.Start();
            PlayerLink.Serve(w.Remote);   // виджет просит включить музыку здесь и меняет громкость
            Come(w, was);
            w.StartNet();   // управление с телефона, если включено в настройках
            OpenFiles(w, files.ToArray());
            app.Run();
        }
        return 0;
    }

    static void OpenFiles(PlayerWindow w, string[] paths) { if (paths.Length > 0) w.Dropped(paths); }

    /* обычный запуск — окно вперёд. После обновления — как было: из трея не выскакиваем, чужое окно не заслоняем */
    static void Come(PlayerWindow w, string was)
    {
        if (was == "tray") return;
        if (was == "front") { w.Open(); return; }
        w.ShowActivated = false;
        if (was == "min") w.WindowState = WindowState.Minimized;
        w.Show();
        w.Refresh();
    }

    static string State(PlayerWindow w)
    {
        if (!w.IsVisible) return "tray";
        if (w.WindowState == WindowState.Minimized) return "min";
        return w.IsActive ? "front" : "back";
    }

    static string[] TakeInbox()
    {
        try
        {
            if (!File.Exists(Inbox)) return new string[0];
            string[] lines = File.ReadAllLines(Inbox);
            File.Delete(Inbox);
            return lines;
        }
        catch { return new string[0]; }
    }

    static void WaitExit(string pid)
    {
        try
        {
            using (Process old = Process.GetProcessById(int.Parse(pid, CultureInfo.InvariantCulture))) old.WaitForExit(20000);
        }
        catch { }   // уже закрылась
    }

    // ---------- обновление ----------
    // свой переключатель «Обновлять автоматически» — в настройках плеера (у виджета — свой)
    static bool AutoUpdate { get { return Library.AutoUpdate; } }

    static void StartUpdates(Application app, PlayerWindow w, string self)
    {
        DateTime next = DateTime.UtcNow.AddSeconds(25);
        Release found = null;
        byte[] file = null;
        bool byHand = false;
        Action<bool> check = hand =>
        {
            if (hand)
            {
                byHand = true;   // что уже скачивается или ждёт установки — доводим как по просьбе
                w.Notify(file != null ? "Устанавливаю обновление…" : "Проверяю обновления…", true);
            }
            if (!Updater.TryBegin()) return;
            byHand = hand;
            Task.Run(() =>
            {
                Release r = null;
                byte[] b = null;
                string error = null;
                try { r = Updater.Check(); if (r != null) b = Updater.Download(r); }
                catch (Exception e) { error = e.Message; Station.Log("плеер: обновление — " + e.Message); }
                w.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (error != null) next = DateTime.UtcNow + Updater.Retry;
                    found = r;
                    file = b;
                    if (b != null) return;
                    Updater.End();
                    if (byHand) w.Notify(error != null ? "Не удалось проверить обновления" : "У вас последняя версия", error == null);
                }));
            });
        };
        w.CheckUpdates = () => check(true);
        /* виджет увидел новую версию — проверяем сейчас, не дожидаясь своих шести часов */
        w.UpdateRequested = () => { if (AutoUpdate && file == null) { next = DateTime.UtcNow; } };
        DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (s, e) =>
        {
            if (file != null)
            {
                if (!byHand && !AutoUpdate) { file = null; Updater.End(); return; }
                /* пока в окне работают и посреди скачивания — не перезапускаемся. Играет музыка — ждём стыка
                   треков: новая версия продолжит тот же трек с того же места */
                bool seam = Engine.Playing && (DateTime.UtcNow - Engine.StartedAt).TotalSeconds < 2.5;
                if (!byHand && (w.IsActive || Downloads.Busy || (Engine.Playing && !seam))) return;
                byte[] data = file;
                file = null;
                Install(w, self, found, data);
                return;
            }
            if (!AutoUpdate || DateTime.UtcNow < next) return;
            next = DateTime.UtcNow.AddHours(6);
            check(false);
        };
        timer.Start();
    }

    static void Install(PlayerWindow w, string self, Release release, byte[] data)
    {
        try
        {
            Updater.Replace(data, self, release.Version);
            Engine.Remember();
            Library.Save();
            Engine.SaveHandoff();
            try { Process.Start(self, "--updated " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + " " + State(w)); }
            catch { Updater.Restore(self); Engine.TakeHandoff(); throw; }
            Station.Log("плеер: поставлена версия " + release.Version);
            w.Quit();
        }
        catch (Exception e)
        {
            Updater.End();
            Station.Log("плеер: обновление — " + e.Message);
            w.Notify("Не удалось обновиться", false);
        }
    }

    // --shot файл.png раздел [папка настроек] — снимок окна без показа на экране
    static int Shot(string[] args)
    {
        if (args.Length > 3) Library.Home = args[3];
        Station.Init();
        Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Library.Load();
        Engine.Init(app.Dispatcher);
        new PlayerWindow().Render(args[2], args[1]);
        return 0;
    }
}
