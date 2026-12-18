// «Управление по сети»: телефон видит плеер, управляет им, слушает вместе с ним и передаёт ему треки
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

sealed partial class PlayerWindow : ILanHost
{
    LanServer lan;

    public void StartNet()
    {
        if (!Library.Net || lan != null) return;
        if (Library.NetId.Length == 0)
        {
            Library.NetId = Guid.NewGuid().ToString("N");
            Library.Save();
        }
        try
        {
            LanServer server = new LanServer(this, Library.NetId, Environment.MachineName);
            server.Start(false);
            lan = server;
        }
        catch (SocketException e)
        {
            Station.Log("плеер: сеть — " + e.Message);
            Toast("Не удалось открыть доступ по сети", false);
        }
    }

    void StopNet()
    {
        if (lan != null) lan.Stop();
        lock (shared) { shared.Clear(); shareOrder.Clear(); }
        lan = null;
    }

    StackPanel NetworkSettings()
    {
        var items = new StackPanel();
        items.Children.Add(Check("Разрешить управление из локальной сети", Library.Net, () =>
        {
            Library.Net = !Library.Net;
            Library.Save();
            if (!Library.Net) { StopNet(); Toast("Управление по сети выключено", true); return; }
            StartNet();
            if (lan != null) Toast("Если Windows спросит про брандмауэр — разрешите для частных сетей", true);
        }));
        if (Library.Net && lan != null)
        {
            items.Children.Add(Note("Без кода: управлять плеером может любое устройство Resonance в этой сети."));
            try
            {
                foreach (UnicastIPAddressInformation u in LanServer.Addresses()) items.Children.Add(Note("Адрес: " + u.Address + ":" + lan.Port));
            }
            catch (NetworkInformationException) { }
        }
        return items;
    }

    // ---------- что отдаём по сети; вызывается из потоков сервера ----------

    static string LanId(Song s)
    {
        using (SHA256 sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s.Key)), 0, 10).Replace("-", "").ToLowerInvariant();
    }

    // файл, который можно передать: своя музыка и скачанное. Треки из сети и из Яндекса без скачивания — нет
    static string LanFile(Song s)
    {
        if (s == null || s.Remote) return null;
        string path = s.Local ? s.Location : Downloads.Find(s.Id);
        return path != null && File.Exists(path) ? path : null;
    }

    // что сами отправили на другое устройство: его может не быть в библиотеке (скачанное из Яндекс Музыки)
    static readonly Dictionary<string, Song> shared = new Dictionary<string, Song>();

    static readonly Queue<string> shareOrder = new Queue<string>();
    static void Share(Song s)
    {
        lock (shared)
        {
            string key = LanId(s);
            if (!shared.ContainsKey(key))
            {
                if (shareOrder.Count >= 100) shared.Remove(shareOrder.Dequeue());
                shareOrder.Enqueue(key);
            }
            shared[key] = s;
        }
    }

    sealed class LanIndex
    {
        public readonly IList<Song> Songs;
        public readonly Dictionary<string, int> Positions = new Dictionary<string, int>();
        public readonly string[] Ids;
        public LanIndex(IList<Song> songs)
        {
            Songs = songs;
            Ids = new string[songs.Count];
            for (int i = 0; i < songs.Count; i++) Positions[Ids[i] = LanId(songs[i])] = i;
        }
    }

    static readonly object indexLock = new object();
    static LanIndex cachedIndex;
    static LanIndex NetworkIndex()
    {
        lock (indexLock)
        {
            IList<Song> songs = Library.Published;
            if (cachedIndex == null || cachedIndex.Songs != songs) cachedIndex = new LanIndex(songs);
            return cachedIndex;
        }
    }

    static Song LanSong(string id)
    {
        Song now = Engine.Current;
        if (now != null && LanId(now) == id) return now;
        lock (shared) { Song sent; if (shared.TryGetValue(id, out sent)) return sent; }
        LanIndex index = NetworkIndex();
        int i;
        if (index.Positions.TryGetValue(id, out i)) return index.Songs[i];
        return null;
    }

    string ILanHost.State()
    {
        Song s = null;
        Snapshot snap = null;
        List<Song> future = null;
        Dispatcher.Invoke(new Action(() => { s = Engine.Current; snap = Engine.Snap(); future = Engine.Future(); }));
        var d = new Dictionary<string, object>();
        var queue = new List<object>();
        for (int i = 0; i < future.Count; i++)
        {
            Song track = future[i];
            queue.Add(new { id = QueueId(track, i), title = track.Title, artist = track.Artist, duration = track.Duration });
        }
        d["queue"] = queue;
        d["name"] = Environment.MachineName; d["kind"] = "pc";
        d["hasTrack"] = snap != null; d["playing"] = snap != null && snap.Playing; d["volume"] = Library.Volume;
        string cover = s != null && !s.Local && Station.IsCover(s.CoverUri) ?
            (s.CoverUri.StartsWith("https://") ? "" : "https://") + s.CoverUri.Replace("%%", "400x400") : "";
        d["cover"] = cover.Length <= 500 ? cover : "";
        if (snap != null && s != null)
        {
            d["trackId"] = LanId(s); d["title"] = snap.Title; d["artist"] = snap.Artist;
            d["duration"] = snap.Duration; d["position"] = snap.Progress; d["stream"] = LanFile(s) != null;
        }
        return new JavaScriptSerializer().Serialize(d);
    }

    string ILanHost.Tracks(int offset, int limit)
    {
        var list = new List<object>();
        LanIndex index = NetworkIndex();
        for (int i = offset; i < index.Songs.Count && list.Count < limit; i++)
        {
            Song s = index.Songs[i];
            var d = new Dictionary<string, object>();
            d["id"] = index.Ids[i]; d["title"] = s.Title; d["artist"] = s.Artist; d["duration"] = Math.Round(s.Duration, 1);
            list.Add(d);
        }
        var res = new Dictionary<string, object>();
        res["tracks"] = list;
        res["total"] = index.Songs.Count;
        if (offset + list.Count < index.Songs.Count) res["next"] = offset + list.Count;
        return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(res);
    }

    string ILanHost.MediaFile(string id) { return LanFile(LanSong(id)); }

    byte[] ILanHost.Art(string id)
    {
        string path = LanFile(LanSong(id));
        return path == null ? null : Library.Art(path);
    }

    bool ILanHost.Command(Dictionary<string, object> command, IPAddress from)
    {
        if (Text(command, "cmd") == "playId")
        {
            LanIndex index = NetworkIndex();
            int i;
            if (!index.Positions.TryGetValue(Text(command, "id"), out i)) return false;
            return (bool)Dispatcher.Invoke(new Func<bool>(() => LanPlay(i, index.Songs)));
        }
        return (bool)Dispatcher.Invoke(new Func<bool>(() => LanCommand(command, from)));
    }

    static string Text(Dictionary<string, object> d, string key)
    {
        object v;
        return d.TryGetValue(key, out v) ? v as string ?? "" : "";
    }

    static double Number(Dictionary<string, object> d, string key)
    {
        object v;
        if (!d.TryGetValue(key, out v) || !(v is int || v is long || v is decimal || v is double)) return 0;
        double n = Convert.ToDouble(v, CultureInfo.InvariantCulture);
        return double.IsNaN(n) || double.IsInfinity(n) ? 0 : n;
    }

    static string QueueId(Song song, int index)
    {
        return index + "-" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(song).ToString("x");
    }

    static void AddFuture(Song song, bool first)
    {
        if (Engine.Current == null) Engine.Play(new[] { song }, 0);
        else if (first) Engine.PlayNext(song);
        else Engine.Enqueue(song);
    }

    static Song SharedTrack(Dictionary<string, object> c, IPAddress from)
    {
        if (c == null) return null;
        string kind = Text(c, "cmd"), track = Text(c, "id");
        var song = new Song { Title = Text(c, "title"), Artist = Text(c, "artist"), Duration = Number(c, "duration") };
        if (kind == "link" || kind == "queueLink")
        {
            if (!Library.YmHere || !Station.LoggedIn) return null;
            var link = MusicLink.Parse("https://music.yandex.ru/" + track);
            if (link == null || link.Kind != "track") return null;
            song.Id = link.Id;
            return song;
        }
        if (kind != "open" && kind != "queueOpen") return null;
        double port = Number(c, "port");
        string ticket = Text(c, "ticket");
        Regex safe = new Regex(@"\A[A-Za-z0-9_-]{1,64}\z");
        if (port < 1 || port > 65535 || !safe.IsMatch(track) || !safe.IsMatch(ticket)) return null;
        // Адрес берём только у отправителя команды.
        song.Location = "http://" + from + ":" + (int)port + "/stream/" + track + "?ticket=" + ticket;
        return song;
    }

    bool LanCommand(Dictionary<string, object> c, IPAddress from)
    {
        double value = Number(c, "value");
        switch (Text(c, "cmd"))
        {
            case "queuePlay": case "queueRemove":
                var future = Engine.Future();
                for (int i = 0; i < future.Count; i++)
                    if (QueueId(future[i], i) == Text(c, "id"))
                    {
                        Engine.ChangeFuture(i, Text(c, "cmd") == "queuePlay");
                        return true;
                    }
                return false;
            case "openList":
                object raw;
                if (!c.TryGetValue("items", out raw)) return false;
                var items = raw as System.Collections.IList;
                if (items == null || items.Count < 1 || items.Count > 50) return false;
                var playlist = new List<Song>();
                foreach (object item in items)
                {
                    var track = SharedTrack(item as Dictionary<string, object>, from);
                    if (track == null) return false;
                    playlist.Add(track);
                }
                if (value < 0 || value >= playlist.Count || value != Math.Floor(value)) return false;
                Engine.ReplaceQueue(playlist, (int)value);
                return true;
            case "play":
                if (Engine.Current == null) return LanPlay(0);
                if (!Engine.Playing) Engine.Toggle();
                return true;
            case "pause": if (Engine.Playing) Engine.Toggle(); return true;
            case "next": Engine.Next(true); return true;
            case "prev": Engine.Prev(); return true;
            case "seek": Engine.Seek(Math.Max(0, value)); return true;
            case "volume": Engine.SetVolume(value); Library.Save(); Refresh(); return true;
            case "queueLink": case "queueOpen": case "open":
                Song remote = SharedTrack(c, from);
                if (remote == null) return false;
                if (Text(c, "cmd") == "open") Engine.PlayRemote(remote, value);
                else AddFuture(remote, value == 1);
                return true;
            case "link":
            case "wave":
            case "list":
                /* Яндекс Музыка здесь: нужен вход и включённая игра в плеере. Окно с предупреждением по команде из сети не открываем */
                if (!Station.LoggedIn || !Library.YmHere) return false;
                string what = Text(c, "id");
                if (what.Length > 120) return false;
                string cmd = Text(c, "cmd");
                if (cmd == "wave")
                {
                    if (!Station.IsWave(what)) return false;
                    RemotePlay("wave", what, null, 0, true);
                }
                else if (cmd == "list")
                {
                    if (!Regex.IsMatch(what, @"\A[0-9]{1,12}\z")) return false;
                    RemotePlay("list", what, null, 0, true);
                }
                else
                {
                    MusicLink link = MusicLink.Parse("https://music.yandex.ru/" + what);
                    if (link == null) return false;
                    RemotePlay("link", link.Path, link, value >= 1 ? value : 0, true);   // треки придут из сети — играем, когда придут
                }
                return true;
            default: return false;
        }
    }

    bool LanPlay(int index, IList<Song> songs = null)
    {
        if (songs == null) songs = Library.Published;
        if (index < 0 || index >= songs.Count) return false;
        Engine.Context = "all";
        Engine.Play(songs, index);
        return true;
    }
}
