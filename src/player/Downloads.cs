// Скачанные треки Яндекс Музыки (неофициально, вместе с «Играть Яндекс Музыку в плеере»): mp3 с названием,
// исполнителем, альбомом и обложкой в папке «Музыка\Resonance». Скачанный трек играет из файла — без сети,
// и в «Всех треках» он тоже есть; файл видят и другие плееры. Список «номер трека → файл» — downloads.json
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;

static class Downloads
{
    static readonly object sync = new object();
    static Dictionary<string, string> files;               // номер трека Яндекса → файл
    static readonly List<Song> queue = new List<Song>();
    static bool working;
    static int done, failed, total;
    static int youtubePending;
    static readonly SemaphoreSlim youtubeQueue = new SemaphoreSlim(1);
    const string YouTubePrefix = "youtube-music:";

    public static event Action Changed;                     // из любого потока

    public static string Root;                              // своя папка вместо «Музыка\Resonance» — для проверок

    public static string Folder
    {
        get
        {
            if (Root != null) return Root;
            string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (music.Length == 0) music = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
            return Path.Combine(music, "Resonance");
        }
    }

    static string IndexPath { get { return Path.Combine(Library.Home ?? Station.Dir, "downloads.json"); } }
    static bool IsId(string id) { return Regex.IsMatch(id ?? "", "^[0-9]{1,12}$"); }

    static void Load()
    {
        if (files != null) return;
        files = new Dictionary<string, string>();
        try
        {
            if (!File.Exists(IndexPath)) return;
            Dictionary<string, object> d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(IndexPath)) as Dictionary<string, object>;
            if (d != null) foreach (KeyValuePair<string, object> kv in d)
                if ((IsId(kv.Key) || (kv.Key.StartsWith(YouTubePrefix, StringComparison.Ordinal) &&
                    YouTubeMusic.IsVideoId(kv.Key.Substring(YouTubePrefix.Length)))) && kv.Value is string)
                    files[kv.Key] = (string)kv.Value;
        }
        catch (Exception e) { Station.Log("плеер: список скачанного не прочитался — " + e.Message); }
    }

    static void SaveIndex()
    {
        try
        {
            string text = new JavaScriptSerializer().Serialize(files);
            File.WriteAllText(IndexPath + ".new", text);
            if (File.Exists(IndexPath)) File.Replace(IndexPath + ".new", IndexPath, null);
            else File.Move(IndexPath + ".new", IndexPath);
        }
        catch (Exception e) { Station.Log("плеер: список скачанного не сохранился — " + e.Message); }
    }

    // файл скачанного трека, если он ещё на месте; иначе null
    public static string Find(string id)
    {
        if (!IsId(id)) return null;
        return FindFile(id);
    }

    public static string FindYouTube(string id)
    {
        return YouTubeMusic.IsVideoId(id) ? FindFile(YouTubePrefix + id) : null;
    }

    public static string YandexId(string path)
    {
        if (!Mine(path)) return "";
        lock (sync)
        {
            Load();
            foreach (var file in files)
                if (IsId(file.Key) && string.Equals(file.Value, path, StringComparison.OrdinalIgnoreCase)) return file.Key;
        }
        return "";
    }

    static string FindFile(string id)
    {
        string f;
        lock (sync) { Load(); if (!files.TryGetValue(id, out f)) return null; }
        return File.Exists(f) ? f : null;
    }

    // файл лежит в папке скачанного
    public static bool Mine(string file)
    {
        return !string.IsNullOrEmpty(file) && file.StartsWith(Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // скачанное, каким его прочитала библиотека: с тегами и обложками, играет из файла
    public static List<Song> Songs()
    {
        List<Song> res = new List<Song>();
        foreach (Song s in Library.Songs) if (Mine(s.Location)) res.Add(s);
        return res;
    }

    // быстрая проверка для списка (без обращения к диску)
    public static bool Has(string id)
    {
        if (!IsId(id)) return false;
        lock (sync) { Load(); return files.ContainsKey(id); }
    }

    public static bool Busy { get { lock (sync) return working || Volatile.Read(ref youtubePending) > 0; } }

    public static string Progress
    {
        get
        {
            lock (sync)
            {
                if (!working) return Volatile.Read(ref youtubePending) > 0 ? "Скачиваю аудио YouTube Music…" : "";
                string text = "Скачиваю: " + done + " из " + total + (failed > 0 ? ", не вышло " + failed : "");
                if (resumeAt > DateTime.Now) text += " · Яндекс просит подождать, продолжу в " + resumeAt.ToString("HH:mm");
                return text;
            }
        }
    }

    static DateTime resumeAt = DateTime.MinValue;           // пауза после отказа Яндекса
    static Func<string, byte[]> fetch = Station.YmFile;     // откуда берём mp3 (в проверках — подмена)
    static Action<int> sleep = ms => System.Threading.Thread.Sleep(ms);

    // трека у Яндекса нет совсем — повторять бесполезно
    sealed class Missing : Exception { public Missing() : base("Яндекс Музыка не дала трек") { } }

    // поставить в очередь; вернёт, сколько добавлено (уже скачанные и недоступные пропускаются)
    public static int Add(IEnumerable<Song> songs)
    {
        int added = 0;
        lock (sync)
        {
            Load();
            HashSet<string> seen = new HashSet<string>();
            foreach (Song q in queue) seen.Add(q.Id);
            foreach (Song s in songs)
            {
                if (s == null || s.Local || !s.Available || !IsId(s.Id) || !seen.Add(s.Id)) continue;
                string f;
                if (files.TryGetValue(s.Id, out f) && File.Exists(f)) continue;
                queue.Add(s);
                added++;
            }
            if (added == 0) return 0;
            if (!working) { working = true; done = failed = 0; total = 0; Task.Run(new Action(Work)); }
            total += added;
        }
        Raise();
        return added;
    }

    /* по одному треку, без спешки. Яндекс отказал (сеть, «подождите», ошибка сервера) — ждём и пробуем тот же
       трек снова, всё дольше: 20 с, 40 с, 80 с… до 5 минут. Трек, которого у Яндекса нет, просто пропускаем */
    static void Work()
    {
        int streak = 0;          // отказов подряд
        bool shown = false;
        while (true)
        {
            Song s;
            lock (sync)
            {
                if (queue.Count == 0) { working = false; break; }
                s = queue[0];
            }
            bool ok = false, missing = false;
            for (int attempt = 0; attempt < 4 && !ok && !missing; attempt++)
            {
                if (streak > 0) Wait(Math.Min(300, 20 << Math.Min(4, streak - 1)));
                try { Save(s); ok = true; streak = 0; }
                catch (Missing) { missing = true; }
                catch (Station.AuthException) { lock (sync) { failed += queue.Count; queue.Clear(); } Station.Log("плеер: скачивание остановлено — нужен вход в Яндекс"); break; }
                catch (Exception e) { streak++; Station.Log("плеер: «" + s.Title + "» не скачался (попытка " + (attempt + 1) + ") — " + e.Message); }
            }
            lock (sync)
            {
                if (queue.Count > 0 && queue[0] == s) queue.RemoveAt(0);
                if (ok) done++; else failed++;
            }
            if (ok && !shown) { shown = true; Application a = Application.Current; if (a != null) a.Dispatcher.BeginInvoke(new Action(Show)); }
            Raise();
            if (ok) sleep(700);   // не частим — так Яндекс реже просит подождать
        }
        int got, bad;
        lock (sync) { got = done; bad = failed; }
        Application app = Application.Current;
        if (app != null) app.Dispatcher.BeginInvoke(new Action(() => { Show(); Action<int, int> f = Finished; if (f != null) f(got, bad); }));
        Raise();
    }

    static void Wait(int seconds)
    {
        lock (sync) resumeAt = DateTime.Now.AddSeconds(seconds);
        Raise();
        sleep(seconds * 1000);
        lock (sync) resumeAt = DateTime.MinValue;
    }

    public static async Task<string> AddYouTube(string id, string title, string artist)
    {
        if (!YouTubeMusic.IsVideoId(id)) throw new ArgumentException("Некорректный трек YouTube Music.");
        Interlocked.Increment(ref youtubePending);
        await youtubeQueue.WaitAsync().ConfigureAwait(false);
        try
        {
            string path = await Task.Run(() => SaveYouTube(id, title, artist)).ConfigureAwait(false);
            Application app = Application.Current;
            if (app != null && !app.Dispatcher.HasShutdownStarted) await app.Dispatcher.InvokeAsync(Show);
            return path;
        }
        finally
        {
            Interlocked.Decrement(ref youtubePending);
            youtubeQueue.Release();
        }
    }

    static string SaveYouTube(string id, string title, string artist)
    {
        string existing = FindYouTube(id);
        if (existing != null) return existing;

        string folder = Path.Combine(Folder, YouTubeMusic.Name);
        Directory.CreateDirectory(folder);
        string name = Clean(string.IsNullOrEmpty(artist) ? title : artist + " - " + title, id);
        string stem = Path.Combine(folder, name);
        string path = stem + ".m4a";
        for (int i = 2; File.Exists(path); i++) path = stem + " (" + i + ").m4a";

        string work = Path.Combine(Library.Home ?? Station.Dir, "youtube-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string part = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            YouTubeAudio.Download(id, work);
            File.Copy(Path.Combine(work, "audio.m4a"), part);
            File.Move(part, path);
            lock (sync) { Load(); files[YouTubePrefix + id] = path; SaveIndex(); }
            return path;
        }
        finally
        {
            try { File.Delete(part); } catch (IOException) { }
            try
            {
                foreach (string file in Directory.GetFiles(work)) File.Delete(file);
                Directory.Delete(work);
            }
            catch (IOException) { }
        }
    }

    public static event Action<int, int> Finished;          // в потоке окна: сколько скачано и сколько не вышло

    // чтобы скачанное было и во «Всех треках»: папка — в списке папок плеера
    static void Show()
    {
        string folder = Folder.TrimEnd('\\') + "\\";
        foreach (string f in Library.Folders)
            if (folder.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) { Library.Scan(); return; }
        Library.AddFolder(Folder);
    }

    static void Save(Song s)
    {
        byte[] mp3 = fetch(s.Id);
        if (mp3 == null) throw new Missing();
        byte[] cover = null;
        try { if (s.CoverUri.Length > 0) cover = Station.Picture(s.CoverUri, "600x600"); } catch { }
        Directory.CreateDirectory(Folder);
        string name = Clean(s.Artist.Length > 0 ? s.Artist + " - " + s.Title : s.Title, s.Id);
        string path = Path.Combine(Folder, name + ".mp3");
        lock (sync)
        {
            string mine;
            files.TryGetValue(s.Id, out mine);
            for (int i = 2; File.Exists(path) && !string.Equals(path, mine, StringComparison.OrdinalIgnoreCase); i++)
                path = Path.Combine(Folder, name + " (" + i + ").mp3");
        }
        byte[] tag = Id3(s, cover);
        int skip = OldTag(mp3);
        string part = path + ".part";
        using (FileStream f = new FileStream(part, FileMode.Create, FileAccess.Write))
        {
            f.Write(tag, 0, tag.Length);
            f.Write(mp3, skip, mp3.Length - skip);
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(part, path);
        lock (sync) { files[s.Id] = path; SaveIndex(); }
    }

    // удалить скачанный файл; трек снова играет из сети
    public static void Remove(string id)
    {
        string f;
        lock (sync)
        {
            Load();
            if (!files.TryGetValue(id ?? "", out f)) return;
            files.Remove(id);
            SaveIndex();
        }
        try { if (File.Exists(f)) File.Delete(f); } catch (Exception e) { Station.Log("плеер: файл не удалился — " + e.Message); }
        Library.Scan();
        Raise();
    }

    static void Raise() { Action c = Changed; if (c != null) c(); }

    // имя файла из «Исполнитель - Название»: без запрещённых знаков и не слишком длинное
    static string Clean(string text, string id)
    {
        StringBuilder b = new StringBuilder();
        foreach (char c in text ?? "") b.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 || char.IsControl(c) ? '_' : c);
        string name = Regex.Replace(b.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (name.Length > 120) name = name.Substring(0, 120).TrimEnd('.', ' ');
        if (Regex.IsMatch(name, @"\A(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)", RegexOptions.IgnoreCase)) name = "_" + name;
        return name.Length > 0 ? name : "Трек " + id;
    }

    // ---------- теги ID3v2.3: название, исполнитель, альбом, обложка ----------
    static byte[] Id3(Song s, byte[] cover)
    {
        MemoryStream frames = new MemoryStream();
        Text(frames, "TIT2", s.Title);
        Text(frames, "TPE1", s.Artist);
        Text(frames, "TALB", s.Album);
        if (cover != null && cover.Length > 8)
        {
            bool png = cover[0] == 0x89 && cover[1] == 'P';
            MemoryStream body = new MemoryStream();
            body.WriteByte(0);   // описание — латиницей
            byte[] mime = Encoding.ASCII.GetBytes(png ? "image/png" : "image/jpeg");
            body.Write(mime, 0, mime.Length);
            body.WriteByte(0);
            body.WriteByte(3);   // обложка спереди
            body.WriteByte(0);   // пустое описание
            body.Write(cover, 0, cover.Length);
            Frame(frames, "APIC", body.ToArray());
        }
        byte[] all = frames.ToArray();
        MemoryStream tag = new MemoryStream();
        tag.Write(new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0 }, 0, 6);
        int size = all.Length;
        tag.Write(new byte[] { (byte)((size >> 21) & 0x7F), (byte)((size >> 14) & 0x7F), (byte)((size >> 7) & 0x7F), (byte)(size & 0x7F) }, 0, 4);
        tag.Write(all, 0, all.Length);
        return tag.ToArray();
    }

    static void Text(Stream to, string id, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        byte[] text = Encoding.Unicode.GetBytes(value);
        byte[] body = new byte[3 + text.Length];
        body[0] = 1;            // UTF-16 с меткой порядка байтов
        body[1] = 0xFF; body[2] = 0xFE;
        Buffer.BlockCopy(text, 0, body, 3, text.Length);
        Frame(to, id, body);
    }

    static void Frame(Stream to, string id, byte[] body)
    {
        byte[] head = Encoding.ASCII.GetBytes(id);
        to.Write(head, 0, 4);
        int n = body.Length;
        to.Write(new byte[] { (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n, 0, 0 }, 0, 6);
        to.Write(body, 0, n);
    }

    // длина тега ID3v2, который уже стоит в начале файла (его заменяем своим)
    static int OldTag(byte[] b)
    {
        if (b.Length < 10 || b[0] != 'I' || b[1] != 'D' || b[2] != '3') return 0;
        int size = (b[6] & 0x7F) << 21 | (b[7] & 0x7F) << 14 | (b[8] & 0x7F) << 7 | (b[9] & 0x7F);
        int total = 10 + size + ((b[5] & 0x10) != 0 ? 10 : 0);
        return total <= b.Length ? total : 0;
    }
}
