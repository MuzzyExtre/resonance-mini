// Плееры на самом компьютере: Spotify, Яндекс Браузер и всё остальное, что Windows показывает в своей
// панели управления музыкой (System Media Transport Controls). Оттуда — трек, обложка, позиция и кнопки;
// в сеть за этим программа не ходит. Громкость — того самого приложения в микшере Windows.
// Здесь же выбор источника: один из плееров или Яндекс Станция, если её подключили в меню.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

static class Players
{
    sealed class Player
    {
        public string App = "", Title = "", Artist = "", Cover = "";
        public bool Playing, HasNext, HasPrev;
        public double Duration, Start, Position, Rate = 1, Volume = -1;
        public DateTime At;                 // когда плеер сообщил позицию
        public byte[] Art;
        public DateTime ChangedAt, ArtAt;   // смена трека и последнее чтение обложки
        public GlobalSystemMediaTransportControlsSession Session;
    }

    /* свой собственный проигрыватель Windows тоже показывает в этом списке — берём его напрямую, а не отсюда */
    static readonly string Self = System.IO.Path.GetFileName(Assembly.GetExecutingAssembly().Location);

    static readonly object sync = new object();
    static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static Dictionary<string, Player> players = new Dictionary<string, Player>();
    static string current = "";    // плеер, который Windows считает главным
    static Thread worker;

    public static void Start()
    {
        if (worker != null) return;
        worker = new Thread(Run);
        worker.IsBackground = true;
        worker.Start();
    }

    /* ждём ответа WinRT сами: помощникам из System.Runtime.WindowsRuntime нужен Windows SDK,
       а программа собирается тем, что уже есть в Windows */
    static T Wait<T>(IAsyncOperation<T> op)
    {
        for (int ms = 0; op.Status == AsyncStatus.Started; ms += 5)
        {
            if (ms >= 4000) { op.Cancel(); throw new TimeoutException("плеер не отвечает"); }
            Thread.Sleep(5);
        }
        return op.GetResults();
    }

    static void Run()
    {
        GlobalSystemMediaTransportControlsSessionManager manager = null;
        while (true)
        {
            try
            {
                if (manager == null) manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                Poll(manager);
            }
            catch (Exception e)
            {
                manager = null;
                lock (sync) { players = new Dictionary<string, Player>(); current = ""; }
                Station.Log("плееры Windows: " + e.Message);
                wake.WaitOne(10000);
            }
            wake.WaitOne(500);
        }
    }

    static void Poll(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        Dictionary<string, Player> old, found = new Dictionary<string, Player>();
        lock (sync) old = players;
        foreach (GlobalSystemMediaTransportControlsSession s in manager.GetSessions())
        {
            try
            {
                Player p = Read(s, old);
                if (p == null) continue;
                /* у приложения бывает несколько сеансов — берём играющий */
                Player twin;
                if (!found.TryGetValue(p.App, out twin) || (p.Playing && !twin.Playing)) found[p.App] = p;
            }
            catch { }   // приложение закрылось, пока мы его спрашивали
        }
        GlobalSystemMediaTransportControlsSession main = manager.GetCurrentSession();
        Dictionary<string, double> volumes = Mixer.Read(found.Keys);
        foreach (Player p in found.Values)
        {
            double v;
            /* у плеера Resonance — его собственная громкость (та, что на его ползунке), а не громкость в микшере */
            if (IsResonance(p.App)) p.Volume = ResonanceVolume();
            else p.Volume = volumes.TryGetValue(p.App, out v) ? v : -1;
        }
        lock (sync) { players = found; current = main != null ? main.SourceAppUserModelId : ""; }
    }

    static Player Read(GlobalSystemMediaTransportControlsSession s, Dictionary<string, Player> old)
    {
        if (string.Equals(s.SourceAppUserModelId, Self, StringComparison.OrdinalIgnoreCase)) return null;
        GlobalSystemMediaTransportControlsSessionMediaProperties m = Wait(s.TryGetMediaPropertiesAsync());
        if (m == null || string.IsNullOrEmpty(m.Title)) return null;
        GlobalSystemMediaTransportControlsSessionPlaybackInfo info = s.GetPlaybackInfo();
        GlobalSystemMediaTransportControlsSessionTimelineProperties line = s.GetTimelineProperties();
        Player p = new Player { App = s.SourceAppUserModelId, Session = s, Title = m.Title, Artist = m.Artist ?? "" };
        p.Playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        p.HasNext = info.Controls.IsNextEnabled;
        p.HasPrev = info.Controls.IsPreviousEnabled;
        p.Rate = info.PlaybackRate ?? 1;
        p.Start = line.StartTime.TotalSeconds;
        p.Duration = Math.Max(0, (line.EndTime - line.StartTime).TotalSeconds);
        p.Position = Math.Max(0, line.Position.TotalSeconds - p.Start);
        p.At = line.LastUpdatedTime.UtcDateTime;
        if (p.At.Year < 2000) p.At = DateTime.UtcNow;   // плеер не сообщил время — считаем позицию свежей

        Player was;
        bool same = old.TryGetValue(p.App, out was) && was.Title == p.Title && was.Artist == p.Artist;
        p.ChangedAt = same ? was.ChangedAt : DateTime.UtcNow;
        if (same) { p.Art = was.Art; p.Cover = was.Cover; p.ArtAt = was.ArtAt; }
        /* обложка часто приходит позже названия, а сначала бывает от прошлого трека —
           первые секунды перечитываем каждый раз, потом изредка */
        if ((DateTime.UtcNow - p.ChangedAt).TotalSeconds < 5 || (DateTime.UtcNow - p.ArtAt).TotalSeconds > 5)
        {
            p.ArtAt = DateTime.UtcNow;
            byte[] art = ReadArt(m.Thumbnail);
            if (art != null) { p.Art = art; p.Cover = "local:" + Hash(art) + ":" + p.App; }
        }
        return p;
    }

    static byte[] ReadArt(IRandomAccessStreamReference thumbnail)
    {
        if (thumbnail == null) return null;
        try
        {
            using (IRandomAccessStreamWithContentType stream = Wait(thumbnail.OpenReadAsync()))
            {
                ulong size = stream.Size;
                if (size == 0 || size > 8 << 20) return null;
                using (DataReader reader = new DataReader(stream.GetInputStreamAt(0)))
                {
                    DataReaderLoadOperation load = reader.LoadAsync((uint)size);
                    uint got = Wait<uint>(load);
                    if (got == 0) return null;
                    byte[] b = new byte[got];
                    reader.ReadBytes(b);
                    return b;
                }
            }
        }
        catch { return null; }
    }

    static string Hash(byte[] b)
    {
        uint h = 2166136261;
        unchecked { foreach (byte x in b) h = (h ^ x) * 16777619; }
        return h.ToString("x8") + "-" + b.Length;
    }

    // ---------- что видит окно ----------
    // идентификаторы приложений, у которых сейчас есть трек
    public static List<string> Apps()
    {
        lock (sync)
        {
            List<string> list = new List<string>(players.Keys);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }
    }

    // играющий плеер; если никто не играет — null. Из нескольких — тот, что Windows считает главным
    public static string PlayingApp()
    {
        lock (sync)
        {
            Player p;
            if (players.TryGetValue(current, out p) && p.Playing) return current;
            foreach (Player x in players.Values) if (x.Playing) return x.App;
            return null;
        }
    }

    public static string MainApp()
    {
        lock (sync)
        {
            if (players.ContainsKey(current)) return current;
            foreach (string k in players.Keys) return k;
            return null;
        }
    }

    public static Snapshot Snap(string app)
    {
        lock (sync)
        {
            Player p;
            if (app == null || !players.TryGetValue(app, out p)) return null;
            double pos = p.Position + (p.Playing ? Math.Max(0, (DateTime.UtcNow - p.At).TotalSeconds) * p.Rate : 0);
            if (p.Duration > 0) pos = Math.Min(pos, p.Duration);
            return new Snapshot
            {
                Source = p.App, Phase = "connected", Name = Title(p.App), HasTrack = true, Playing = p.Playing,
                Id = "local:" + p.App + ":" + p.Artist + ":" + p.Title, Title = p.Title,
                Artist = p.Artist.Length > 0 ? p.Artist : Title(p.App), Cover = p.Cover,
                Duration = p.Duration, Progress = pos, Volume = p.Volume, HasNext = p.HasNext, HasPrev = p.HasPrev
            };
        }
    }

    public static byte[] Cover(string key)
    {
        lock (sync)
        {
            foreach (Player p in players.Values) if (p.Cover == key) return p.Art;
            return null;
        }
    }

    // понятное имя вместо идентификатора приложения
    public static string Title(string app)
    {
        if (app == Sources.Own) return "Этот плеер";
        if (YouTubeMusic.IsApp(app)) return YouTubeMusic.Name;
        string a = app.ToLowerInvariant();
        if (a.Contains("resonanceplayer")) return "Плеер Resonance";
        if (a.Contains("spotify")) return "Spotify";
        if (a.Contains("yandex"))
            return a.Contains("music") ? "Яндекс Музыка (приложение)" : "Яндекс Браузер";
        if (a.Contains("msedge") || a.Contains("microsoftedge")) return "Microsoft Edge";
        if (a.Contains("chrome")) return "Google Chrome";
        if (a.Contains("firefox") || a == "308046b0af4a39cb") return "Firefox";
        if (a.Contains("opera")) return "Opera";
        if (a.Contains("vivaldi")) return "Vivaldi";
        if (a.Contains("brave")) return "Brave";
        if (a.Contains("zunemusic")) return "Медиаплеер Windows";
        if (a.Contains("applemusic")) return "Apple Music";
        if (a.Contains("aimp")) return "AIMP";
        if (a.Contains("vlc")) return "VLC";
        string name = app;
        int bang = name.LastIndexOf('!');
        if (bang >= 0) name = name.Substring(bang + 1);
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
        return name;
    }

    public static bool IsResonance(string app) { return (app ?? "").ToLowerInvariant().Contains("resonanceplayer"); }

    static double ResonanceVolume()
    {
        string r = PlayerLink.Send("volume?", 300);
        double v;
        return r != null && double.TryParse(r, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v >= 0 && v <= 1 ? v : -1;
    }

    // где может играть Яндекс Музыка: браузеры и её приложение
    public static bool MayPlayYandexMusic(string app)
    {
        string t = Title(app);
        return t.StartsWith("Яндекс") || t == "Google Chrome" || t == "Microsoft Edge" || t == "Firefox" || t == "Opera"
            || t == "Vivaldi" || t == "Brave" || t == "Плеер Resonance";
    }

    // ---------- управление ----------
    // команды те же, что у колонки: play | pause | playpause | next | prev | seek (секунды) | volume (0..1)
    public static bool Command(string app, string c, double v)
    {
        Player p;
        lock (sync) if (!players.TryGetValue(app, out p)) return false;
        if (c == "volume")
        {
            if (v < 0 || v > 1) return false;
            if (IsResonance(app) ? PlayerLink.Send("volume " + v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), 600) != "ok" : !Mixer.Set(app, v)) return false;
            lock (sync) p.Volume = v;
            return true;
        }
        try
        {
            GlobalSystemMediaTransportControlsSession s = p.Session;
            bool ok;
            switch (c)
            {
                case "play": ok = Wait(s.TryPlayAsync()); break;
                case "pause": ok = Wait(s.TryPauseAsync()); break;
                case "playpause": ok = Wait(s.TryTogglePlayPauseAsync()); break;
                case "next": ok = Wait(s.TrySkipNextAsync()); break;
                case "prev": ok = Wait(s.TrySkipPreviousAsync()); break;
                case "seek":
                    if (v < 0) return false;
                    ok = Wait(s.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(p.Start + v).Ticks));
                    break;
                default: return false;
            }
            wake.Set();
            return ok;
        }
        catch (Exception e) { Station.Log(Title(app) + ": " + e.Message); return false; }
    }
}

// выбор источника: что показывать в окне
static class Sources
{
    public const string Auto = "", StationOnly = "station";
    public static volatile string Choice = Auto;   // "" — само, "station" или идентификатор приложения
    public static volatile bool Connecting;       // из меню попросили подключить Станцию — показываем вход
    static string shown = StationOnly;

    // Станция — дополнительная: пока в Яндекс не вошли, это обычный плеер без QR-кода
    public static bool Linked(Snapshot station) { return station.Phase != "unlinked" && station.Phase != "login"; }

    // на колонку отправили музыку — в «Авто» показываем её, даже если на компьютере ещё что-то играет
    public static void FollowStation() { shown = StationOnly; }

    // включили музыку в своём плеере — показываем её
    public static void Follow(string source) { shown = source; }

    /* Локальные треки виджет видит через Windows, а встроенный YouTube получает через канал плеера. */
    public const string Own = "resonance";
    public static Func<Snapshot> OwnSnap = null;              // null — своего проигрывания нет
    public static Action<string, double> OwnCommand = null;

    public static Func<Snapshot> YouTubeSnap = null;
    public static Action<string, double> YouTubeCommand = null;

    static Snapshot Mine() { return OwnSnap != null ? OwnSnap() : null; }
    static Snapshot YouTube() { return YouTubeSnap != null ? YouTubeSnap() : null; }
    static Snapshot Of(string source)
    {
        if (source == Own) return Mine();
        if (source == YouTubeMusic.Source) return YouTube();
        return Players.Snap(source);
    }

    // вызывается только из потока окна
    public static Snapshot Snap()
    {
        Snapshot s = Pick();
        /* трек в браузере нашёлся в Яндекс Музыке — его можно лайкнуть и им поделиться */
        if (s.Source.Length > 0 && Players.MayPlayYandexMusic(s.Source))
        {
            string id = Station.Match(s.Title, s.Artist == s.Name ? "" : s.Artist, s.Duration);
            if (id != null) Station.Mark(s, id);
        }
        return s;
    }

    static Snapshot Pick()
    {
        Snapshot station = Station.Snap();
        string choice = Choice;
        bool linked = Linked(station);
        if (linked) Connecting = false;
        else if (Connecting) return station;
        if (choice == StationOnly && linked) return station;
        Snapshot chosen = Of(choice);
        if (chosen != null) return chosen;
        /* авто (или выбранный плеер закрыт): показываем то, что играет. Пока показанный играет, не
           перескакиваем; на паузе остаётся последнее, что играло */
        Snapshot kept = shown == StationOnly ? station : Of(shown);
        if (kept != null && kept.HasTrack && kept.Playing) return kept;
        if (station.HasTrack && station.Playing) { shown = StationOnly; return station; }
        Snapshot mine = Mine();
        if (mine != null && mine.Playing) { shown = Own; return mine; }
        Snapshot youtube = YouTube();
        if (youtube != null && youtube.Playing) { shown = YouTubeMusic.Source; return youtube; }
        string playing = Players.PlayingApp();
        Snapshot local = Players.Snap(playing);
        if (local != null) { shown = playing; return local; }
        if (kept != null && kept.HasTrack) return kept;
        if (station.HasTrack) { shown = StationOnly; return station; }
        if (mine != null) { shown = Own; return mine; }
        string main = Players.MainApp();
        local = Players.Snap(main);
        if (local != null) { shown = main; return local; }
        if (youtube != null) { shown = YouTubeMusic.Source; return youtube; }
        shown = StationOnly;
        /* колонки рядом нет (или вход нужен только для лайков) — не пишем «Ищу Станцию», пока её не выбрали */
        return linked && station.Phase == "connected" ? station : new Snapshot { Phase = "idle", Note = station.Note == "relogin" ? station.Note : "" };
    }

    public static void Command(string source, string c, double v)
    {
        if (source == Own) { if (OwnCommand != null) OwnCommand(c, v); }
        else if (source == YouTubeMusic.Source) { if (YouTubeCommand != null) YouTubeCommand(c, v); }
        else if (source.Length > 0) Players.Command(source, c, v);
        else Station.Command(c, v);
    }
}

// громкость приложения в микшере Windows (Core Audio)
static class Mixer
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class Enumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        int NotImpl1();
        int NotImpl2();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        int NotImpl1(); int NotImpl2(); int NotImpl3(); int NotImpl4(); int NotImpl5(); int NotImpl6();
        int NotImpl7(); int NotImpl8(); int NotImpl9(); int NotImpl10();
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
    }

    // имя процесса, который играет звук этого приложения
    static string ProcessName(string app)
    {
        string a = app.ToLowerInvariant();
        if (a.Contains("spotify")) return "spotify";
        if (a.Contains("yandex")) return a.Contains("music") ? "яндекс музыка" : "browser";
        if (a.Contains("msedge") || a.Contains("microsoftedge")) return "msedge";
        if (a.Contains("chrome")) return "chrome";
        if (a.Contains("firefox") || a == "308046b0af4a39cb") return "firefox";
        if (a.Contains("opera")) return "opera";
        if (a.Contains("vivaldi")) return "vivaldi";
        if (a.Contains("brave")) return "brave";
        if (a.Contains("zunemusic")) return "microsoft.media.player";
        if (a.Contains("applemusic")) return "applemusic";
        int bang = a.LastIndexOf('!');
        if (bang >= 0) a = a.Substring(bang + 1);
        return a.EndsWith(".exe") ? a.Substring(0, a.Length - 4) : a;
    }

    static void EachSession(Action<uint, IAudioSessionControl2, ISimpleAudioVolume> act)
    {
        IMMDeviceEnumerator en = (IMMDeviceEnumerator)new Enumerator();
        IMMDeviceCollection devices;
        int count;
        if (en.EnumAudioEndpoints(0 /* вывод */, 1 /* активные */, out devices) != 0 || devices.GetCount(out count) != 0) return;
        for (int d = 0; d < count; d++)
        {
            IMMDevice device;
            object o;
            Guid iid = typeof(IAudioSessionManager2).GUID;
            if (devices.Item(d, out device) != 0 || device.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) continue;
            IAudioSessionEnumerator sessions;
            int n;
            if (((IAudioSessionManager2)o).GetSessionEnumerator(out sessions) != 0 || sessions.GetCount(out n) != 0) continue;
            for (int i = 0; i < n; i++)
            {
                object session;
                uint pid;
                if (sessions.GetSession(i, out session) != 0) continue;
                var control = (IAudioSessionControl2)session;
                if (control.GetProcessId(out pid) < 0 || pid == 0) continue;
                act(pid, control, (ISimpleAudioVolume)session);
            }
        }
    }

    static void Each(Action<string, ISimpleAudioVolume> act)
    {
        EachSession((pid, control, volume) =>
        {
            try { using (Process p = Process.GetProcessById((int)pid)) act(p.ProcessName.ToLowerInvariant(), volume); }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        });
    }

    // Учитываем уровень, который пользователь выставил в Windows, и возвращаем его при выходе из тихого режима.
    public sealed class SessionGain
    {
        sealed class Level { public float Original, Applied; }
        readonly Dictionary<string, Level> levels = new Dictionary<string, Level>();

        public bool Set(ISet<uint> processes, double multiplier)
        {
            if (multiplier == 1 && levels.Count == 0) return true;
            bool done = false;
            var live = new HashSet<string>();
            try
            {
                EachSession((pid, control, volume) =>
                {
                    string id;
                    float current;
                    if (!processes.Contains(pid) || control.GetSessionInstanceIdentifier(out id) != 0 ||
                        string.IsNullOrEmpty(id) || volume.GetMasterVolume(out current) != 0) return;
                    live.Add(id);
                    Level level;
                    bool held = levels.TryGetValue(id, out level) && Math.Abs(level.Applied - current) < 0.0001;
                    if (multiplier == 1 && !held) { levels.Remove(id); return; }
                    float original = held ? level.Original : current;
                    float target = original * (float)multiplier;
                    Guid context = Guid.Empty;
                    if (Math.Abs(current - target) >= 0.0001 && volume.SetMasterVolume(target, ref context) != 0) return;
                    if (multiplier == 1) levels.Remove(id);
                    else levels[id] = new Level { Original = original, Applied = target };
                    done = true;
                });
                foreach (string id in new List<string>(levels.Keys)) if (!live.Contains(id)) levels.Remove(id);
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            return done;
        }
    }

    public static Dictionary<string, double> Read(ICollection<string> apps)
    {
        Dictionary<string, double> res = new Dictionary<string, double>();
        if (apps.Count == 0) return res;
        try
        {
            Each((name, vol) =>
            {
                float level;
                foreach (string app in apps)
                    if (ProcessName(app) == name && vol.GetMasterVolume(out level) == 0)
                    {
                        double was;
                        res[app] = res.TryGetValue(app, out was) ? Math.Max(was, level) : level;
                    }
            });
        }
        catch { }
        return res;
    }

    public static bool Set(string app, double level)
    {
        bool done = false;
        try
        {
            string want = ProcessName(app);
            Each((name, vol) =>
            {
                Guid context = Guid.Empty;
                if (name == want && vol.SetMasterVolume((float)level, ref context) == 0) done = true;
            });
        }
        catch { }
        return done;
    }
}
