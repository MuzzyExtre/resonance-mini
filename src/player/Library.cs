// Локальная музыка плеера: папки, теги (читает сама Windows), свои плейлисты и настройки.
// Всё лежит в %LOCALAPPDATA%\ResonanceMini: player.json — настройки и плейлисты, library.json — уже прочитанные теги
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

// один трек: файл на компьютере или трек Яндекс Музыки
sealed class Song
{
    public string Location = "";             // путь к файлу; у треков Яндекс Музыки пусто
    public string QueueToken = "";
    public string Id = "", AlbumId = "";     // номера трека и альбома в Яндекс Музыке
    public string Title = "", Artist = "", Album = "", CoverUri = "";
    public double Duration;
    public bool Available = true;
    public long Stamp;                       // размер и время изменения файла: изменился — теги читаем заново
    public bool Local { get { return Location.Length > 0; } }
    public bool Remote { get { return Location.StartsWith("http://", StringComparison.Ordinal); } }   // трек с другого устройства
    public string Key { get { return Local ? "f:" + Location.ToLowerInvariant() : "y:" + Id; } }
}

sealed class LocalList
{
    public string Name = "";
    public List<string> Files = new List<string>();
}

static class WinRt
{
    /* ждём ответа WinRT сами: помощникам из System.Runtime.WindowsRuntime нужен Windows SDK */
    public static T Wait<T>(IAsyncOperation<T> op)
    {
        for (int ms = 0; op.Status == AsyncStatus.Started; ms += 3)
        {
            if (ms >= 15000) { op.Cancel(); throw new TimeoutException("Windows не ответила"); }
            Thread.Sleep(3);
        }
        return op.GetResults();
    }

    public static byte[] Bytes(IRandomAccessStream stream, int max)
    {
        ulong size = stream.Size;
        if (size == 0 || size > (ulong)max) return null;
        using (DataReader reader = new DataReader(stream.GetInputStreamAt(0)))
        {
            uint got = Wait<uint>(reader.LoadAsync((uint)size));
            if (got == 0) return null;
            byte[] b = new byte[got];
            reader.ReadBytes(b);
            return b;
        }
    }
}

static class Library
{
    public static readonly string[] Extensions = { ".mp3", ".flac", ".m4a", ".aac", ".wav", ".wma", ".ogg", ".opus" };

    public static string Home;                // где лежат настройки; подменяется в проверках
    static string Folder { get { return Home ?? Station.Dir; } }
    static string ConfigPath { get { return Path.Combine(Folder, "player.json"); } }
    static string CachePath { get { return Path.Combine(Folder, "library.json"); } }

    static readonly object sync = new object();
    static List<Song> songs = new List<Song>();
    public static readonly List<string> Folders = new List<string>();
    public static readonly List<LocalList> Lists = new List<LocalList>();
    public static double Volume = 0.8;
    public static bool Shuffle;
    public static int Repeat;                 // 0 — нет, 1 — всё по кругу, 2 — один трек
    public static string Target = "here";     // где играть треки Яндекс Музыки: here — в плеере | station — на колонке
    public static string Section = "all";
    public static string Source = "";         // что показывать внизу окна: "" — само, "station", "resonance" или приложение
    public static bool NowPane = true;        // панель «Сейчас играет» справа
    public static bool AutoUpdate = true;     // у плеера свой переключатель, у виджета — свой
    public static bool Net;                   // управление по сети; выключено, пока не включат
    public static string NetCode = "", NetId = "";
    public static Dictionary<string, object> Peers = new Dictionary<string, object>();   // другие устройства: код, имя, адрес
    public static string OutputId = "";
    public static int Crossfade;
    public static bool Level, Preload = true;
    public static volatile int[] Bands = new int[5];
    public static bool ProcessSound { get { return Level || Array.Exists(Bands, x => x != 0); } }
    public static bool YmHere;                // неофициально: треки Яндекс Музыки играет сам плеер
    public static string ResumeFile = "", ResumeContext = "";   // где остановились — продолжить после перезапуска
    public static double ResumeAt;
    public static double Width = 1280, Height = 800;

    public static event Action Changed;       // из любого потока
    public static volatile bool Scanning;
    static int total, read, generation;
    static bool loaded;

    public static string Progress { get { return Scanning && total > 0 ? "Читаю музыку: " + read + " из " + total : ""; } }

    // После публикации список не меняется. Индекс сети привязан к этой версии.
    internal static IList<Song> Published { get { lock (sync) return songs; } }
    public static List<Song> Songs { get { lock (sync) return new List<Song>(songs); } }

    static void Raise() { Action c = Changed; if (c != null) c(); }

    static JavaScriptSerializer Json() { JavaScriptSerializer j = new JavaScriptSerializer(); j.MaxJsonLength = int.MaxValue; return j; }

    public static void Load()
    {
        if (loaded) return;
        loaded = true;
        try
        {
            Dictionary<string, object> d = Json().DeserializeObject(File.ReadAllText(ConfigPath)) as Dictionary<string, object>;
            object v;
            if (d.TryGetValue("folders", out v)) foreach (object o in (IList)v) Folders.Add((string)o);
            if (d.TryGetValue("outputId", out v)) OutputId = v as string ?? "";
            if (d.TryGetValue("crossfade", out v) && v is int) Crossfade = Math.Max(0, Math.Min(12, (int)v));
            if (d.TryGetValue("level", out v)) Level = v is bool && (bool)v;
            if (d.TryGetValue("preload", out v)) Preload = !(v is bool) || (bool)v;
            if (d.TryGetValue("bands", out v) && v is IList && ((IList)v).Count == 5)
                for (int i = 0; i < 5; i++)
                {
                    object gain = ((IList)v)[i];
                    if (gain is int) Bands[i] = Math.Max(-12, Math.Min(12, (int)gain));
                }
            if (d.TryGetValue("volume", out v)) Volume = Math.Max(0, Math.Min(1, Convert.ToDouble(v, CultureInfo.InvariantCulture)));
            if (d.TryGetValue("shuffle", out v)) Shuffle = v is bool && (bool)v;
            if (d.TryGetValue("repeat", out v)) Repeat = Math.Max(0, Math.Min(2, Convert.ToInt32(v)));
            if (d.TryGetValue("target", out v)) Target = v as string == "station" ? "station" : "here";   // «в приложении» больше нет
            if (d.TryGetValue("section", out v)) Section = v as string ?? "all";
            if (d.TryGetValue("source", out v)) Source = v as string ?? "";
            if (Source == YouTubeMusic.Source) Source = "";   // прежние версии закрепляли YouTube сами, без выбора
            if (d.TryGetValue("nowPane", out v)) NowPane = !(v is bool) || (bool)v;
            if (d.TryGetValue("autoUpdate", out v)) AutoUpdate = !(v is bool) || (bool)v;
            if (d.TryGetValue("ymHere", out v)) YmHere = v is bool && (bool)v;
            if (d.TryGetValue("net", out v)) Net = v is bool && (bool)v;
            if (d.TryGetValue("netCode", out v)) NetCode = v as string ?? "";
            if (d.TryGetValue("netId", out v)) NetId = v as string ?? "";
            if (d.TryGetValue("peers", out v) && v is Dictionary<string, object>) Peers = (Dictionary<string, object>)v;
            if (d.TryGetValue("resume", out v) && v is Dictionary<string, object>)
            {
                Dictionary<string, object> r = (Dictionary<string, object>)v;
                object x;
                if (r.TryGetValue("file", out x)) ResumeFile = x as string ?? "";
                if (r.TryGetValue("context", out x)) ResumeContext = x as string ?? "";
                if (r.TryGetValue("at", out x)) ResumeAt = Convert.ToDouble(x, CultureInfo.InvariantCulture);
            }
            if (d.TryGetValue("width", out v)) Width = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            if (d.TryGetValue("height", out v)) Height = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            if (d.TryGetValue("playlists", out v))
                foreach (object o in (IList)v)
                {
                    Dictionary<string, object> p = (Dictionary<string, object>)o;
                    LocalList list = new LocalList { Name = (string)p["name"] };
                    foreach (object f in (IList)p["files"]) list.Files.Add((string)f);
                    Lists.Add(list);
                }
        }
        catch (FileNotFoundException)
        {
            /* первый запуск: начинаем с папки «Музыка» */
            string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (music.Length > 0 && Directory.Exists(music)) Folders.Add(music);
        }
        catch (Exception e) { Station.Log("плеер: настройки не прочитались — " + e.Message); }
        LoadCache();
    }

    public static void Save()
    {
        if (!loaded) return;
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["folders"] = Folders.ToArray();
        d["outputId"] = OutputId;
        d["crossfade"] = Crossfade; d["bands"] = Bands; d["level"] = Level; d["preload"] = Preload;
        d["volume"] = Math.Round(Volume, 3); d["shuffle"] = Shuffle; d["repeat"] = Repeat; d["target"] = Target; d["section"] = Section;
        d["source"] = Source; d["nowPane"] = NowPane; d["autoUpdate"] = AutoUpdate; d["ymHere"] = YmHere;
        d["net"] = Net; d["netCode"] = NetCode; d["netId"] = NetId; d["peers"] = Peers;
        Dictionary<string, object> resume = new Dictionary<string, object>();
        resume["file"] = ResumeFile; resume["context"] = ResumeContext; resume["at"] = Math.Round(ResumeAt, 1);
        d["resume"] = resume;
        d["width"] = Math.Round(Width); d["height"] = Math.Round(Height);
        List<object> lists = new List<object>();
        foreach (LocalList l in Lists)
        {
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["name"] = l.Name; p["files"] = l.Files.ToArray();
            lists.Add(p);
        }
        d["playlists"] = lists;
        Write(ConfigPath, Json().Serialize(d));
    }

    /* сначала во временный файл: если выключить компьютер посреди записи, плейлисты не пропадут */
    static void Write(string path, string text)
    {
        try
        {
            File.WriteAllText(path + ".new", text);
            if (File.Exists(path)) File.Replace(path + ".new", path, null);
            else File.Move(path + ".new", path);
        }
        catch (Exception e) { Station.Log("плеер: не сохранилось — " + e.Message); }
    }

    static void LoadCache()
    {
        try
        {
            if (!File.Exists(CachePath)) return;
            List<Song> list = new List<Song>();
            foreach (object o in (IList)Json().DeserializeObject(File.ReadAllText(CachePath)))
            {
                Dictionary<string, object> d = (Dictionary<string, object>)o;
                list.Add(new Song
                {
                    Location = (string)d["f"], Title = (string)d["t"], Artist = (string)d["a"], Album = (string)d["b"],
                    Duration = Convert.ToDouble(d["d"], CultureInfo.InvariantCulture), Stamp = Convert.ToInt64(d["s"])
                });
            }
            lock (sync) songs = list;
        }
        catch (Exception e) { Station.Log("плеер: кэш музыки не прочитался — " + e.Message); }
    }

    static void SaveCache()
    {
        List<object> list = new List<object>();
        foreach (Song s in Songs)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["f"] = s.Location; d["t"] = s.Title; d["a"] = s.Artist; d["b"] = s.Album; d["d"] = Math.Round(s.Duration, 1); d["s"] = s.Stamp;
            list.Add(d);
        }
        Write(CachePath, Json().Serialize(list));
    }

    public static void AddFolder(string folder)
    {
        foreach (string f in Folders) if (string.Equals(f.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
        Folders.Add(folder);
        Save();
        Scan();
    }

    public static void RemoveFolder(string folder)
    {
        Folders.Remove(folder);
        Save();
        Scan();
    }

    // перечитать папки в фоне; новый вызов отменяет прежний проход
    public static void Scan()
    {
        int mine = Interlocked.Increment(ref generation);
        string[] folders = Folders.ToArray();
        Scanning = true; total = read = 0;
        Task.Factory.StartNew(() =>
        {
            try { ScanAll(folders, mine); }
            catch (Exception e) { Station.Log("плеер: чтение папок — " + e.Message); }
            finally { if (mine == generation) { Scanning = false; Raise(); } }
        }, TaskCreationOptions.LongRunning);
    }

    static void ScanAll(string[] folders, int mine)
    {
        List<string> files = new List<string>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string f in folders) Collect(f, files, seen, 0, mine);
        Dictionary<string, Song> known = new Dictionary<string, Song>(StringComparer.OrdinalIgnoreCase);
        foreach (Song s in Songs) known[s.Location] = s;

        List<Song> result = new List<Song>();
        List<KeyValuePair<string, long>> fresh = new List<KeyValuePair<string, long>>();
        foreach (string file in files)
        {
            if (mine != generation) return;
            long stamp = 0;
            try { FileInfo i = new FileInfo(file); stamp = i.Length ^ i.LastWriteTimeUtc.Ticks; }
            catch { continue; }
            Song old;
            if (known.TryGetValue(file, out old) && old.Stamp == stamp) result.Add(old);
            else fresh.Add(new KeyValuePair<string, long>(file, stamp));
        }
        if (mine != generation) return;
        total = fresh.Count;
        Publish(result, mine);
        DateTime shown = DateTime.UtcNow;
        Parallel.ForEach(fresh, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (f, loop) =>
        {
            if (mine != generation) { loop.Stop(); return; }
            Song s = Read(f.Key, f.Value);
            lock (result) result.Add(s);
            Interlocked.Increment(ref read);
            bool show = false;
            lock (result) if ((DateTime.UtcNow - shown).TotalSeconds > 1.5) { shown = DateTime.UtcNow; show = true; }
            if (show) { List<Song> copy; lock (result) copy = new List<Song>(result); Publish(copy, mine); }
        });
        if (mine != generation) return;
        Publish(result, mine);
        SaveCache();
    }

    static void Publish(List<Song> list, int mine)
    {
        List<Song> sorted = new List<Song>(list);
        sorted.Sort((a, b) =>
        {
            int c = string.Compare(a.Artist, b.Artist, StringComparison.CurrentCultureIgnoreCase);
            if (c == 0) c = string.Compare(a.Album, b.Album, StringComparison.CurrentCultureIgnoreCase);
            return c != 0 ? c : string.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase);
        });
        lock (sync) { if (mine != generation) return; songs = sorted; }
        Raise();
    }

    static void Collect(string folder, List<string> files, HashSet<string> seen, int depth, int mine)
    {
        if (depth > 12 || files.Count >= 50000 || mine != generation) return;
        try
        {
            foreach (string f in Directory.GetFiles(folder))
            {
                string x = Path.GetExtension(f).ToLowerInvariant();
                if (Array.IndexOf(Extensions, x) >= 0 && seen.Add(f)) files.Add(f);
            }
            foreach (string d in Directory.GetDirectories(folder))
            {
                System.IO.FileAttributes a = File.GetAttributes(d);
                if ((a & (System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System | System.IO.FileAttributes.ReparsePoint)) == 0) Collect(d, files, seen, depth + 1, mine);
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    static Song Read(string file, long stamp)
    {
        Song s = new Song { Location = file, Stamp = stamp };
        try
        {
            StorageFile f = WinRt.Wait(StorageFile.GetFileFromPathAsync(file));
            MusicProperties m = WinRt.Wait(f.Properties.GetMusicPropertiesAsync());
            s.Title = (m.Title ?? "").Trim(); s.Artist = (m.Artist ?? "").Trim(); s.Album = (m.Album ?? "").Trim();
            s.Duration = m.Duration.TotalSeconds;
        }
        catch (Exception e) { Station.Log("плеер: теги «" + Path.GetFileName(file) + "» — " + e.Message); }
        if (s.Title.Length == 0)
        {
            /* без тегов — по имени файла, часто это «Исполнитель - Название» */
            string name = Path.GetFileNameWithoutExtension(file);
            int dash = name.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && s.Artist.Length == 0) { s.Artist = name.Substring(0, dash).Trim(); s.Title = name.Substring(dash + 3).Trim(); }
            else s.Title = name;
        }
        return s;
    }

    // файл, перетащенный в окно, — не обязательно из библиотеки
    public static Song FromFile(string file) { return Read(file, 0); }

    // обложка: из самого файла, иначе картинка рядом с ним
    public static byte[] Art(string file)
    {
        try
        {
            StorageFile f = WinRt.Wait(StorageFile.GetFileFromPathAsync(file));
            using (StorageItemThumbnail t = WinRt.Wait(f.GetThumbnailAsync(ThumbnailMode.MusicView, 400)))
                if (t != null && t.Type == ThumbnailType.Image)
                {
                    byte[] b = WinRt.Bytes(t, 8 << 20);
                    if (b != null) return b;
                }
        }
        catch { }
        try
        {
            string folder = Path.GetDirectoryName(file);
            foreach (string name in new[] { "cover.jpg", "folder.jpg", "front.jpg", "cover.png" })
            {
                string p = Path.Combine(folder, name);
                if (File.Exists(p) && new FileInfo(p).Length < 8 << 20) return File.ReadAllBytes(p);
            }
        }
        catch { }
        return null;
    }

    // треки своего плейлиста; пропавшие файлы остаются в списке серыми
    public static List<Song> SongsOf(LocalList list)
    {
        Dictionary<string, Song> known = new Dictionary<string, Song>(StringComparer.OrdinalIgnoreCase);
        foreach (Song s in Songs) known[s.Location] = s;
        List<Song> res = new List<Song>();
        foreach (string f in list.Files)
        {
            Song s;
            if (!known.TryGetValue(f, out s))
            {
                s = new Song { Location = f, Title = Path.GetFileNameWithoutExtension(f), Available = File.Exists(f) };
            }
            res.Add(s);
        }
        return res;
    }
}
