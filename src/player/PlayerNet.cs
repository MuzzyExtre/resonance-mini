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

    static void Share(Song s)
    {
        lock (shared)
        {
            if (shared.Count >= 50) shared.Clear();
            shared[LanId(s)] = s;
        }
    }

    static Song LanSong(string id)
    {
        Song now = Engine.Current;
        if (now != null && LanId(now) == id) return now;
        lock (shared) { Song s; if (shared.TryGetValue(id, out s)) return s; }
        foreach (Song s in Library.Songs) if (LanId(s) == id) return s;
        return null;
    }

    string ILanHost.State()
    {
        return (string)Dispatcher.Invoke(new Func<string>(() =>
        {
            Song s = Engine.Current;
            Snapshot snap = Engine.Snap();
            var d = new Dictionary<string, object>();
            d["name"] = Environment.MachineName; d["kind"] = "pc";
            d["hasTrack"] = snap != null; d["playing"] = snap != null && snap.Playing; d["volume"] = Library.Volume;
            if (snap != null)
            {
                d["trackId"] = LanId(s); d["title"] = snap.Title; d["artist"] = snap.Artist;
                d["duration"] = snap.Duration; d["position"] = snap.Progress; d["stream"] = LanFile(s) != null;
                d["cover"] = LanCover(s);
            }
            return new JavaScriptSerializer().Serialize(d);
        }));
    }

    // обложка трека Яндекс Музыки из интернета; у своих файлов её отдаёт /art
    static string LanCover(Song s)
    {
        if (s == null || s.Local || !Station.IsCover(s.CoverUri)) return "";
        string url = (s.CoverUri.StartsWith("https://", StringComparison.Ordinal) ? s.CoverUri : "https://" + s.CoverUri).Replace("%%", "400x400");
        return url.Length <= 500 ? url : "";
    }

    string ILanHost.Tracks()
    {
        var list = new List<object>();
        foreach (Song s in Library.Songs)
        {
            var d = new Dictionary<string, object>();
            d["id"] = LanId(s); d["title"] = s.Title; d["artist"] = s.Artist; d["duration"] = Math.Round(s.Duration, 1);
            list.Add(d);
            if (list.Count >= 10000) break;
        }
        var res = new Dictionary<string, object>();
        res["tracks"] = list;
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

    bool LanCommand(Dictionary<string, object> c, IPAddress from)
    {
        double value = Number(c, "value");
        switch (Text(c, "cmd"))
        {
            case "play":
                if (Engine.Current == null) return LanPlay(0);
                if (!Engine.Playing) Engine.Toggle();
                return true;
            case "pause": if (Engine.Playing) Engine.Toggle(); return true;
            case "next": Engine.Next(true); return true;
            case "prev": Engine.Prev(); return true;
            case "seek": Engine.Seek(Math.Max(0, value)); return true;
            case "volume": Engine.SetVolume(value); Library.Save(); Refresh(); return true;
            case "playId":
                string id = Text(c, "id");
                return LanPlay(Library.Songs.FindIndex(s => LanId(s) == id));
            case "open":
                double port = Number(c, "port");
                string track = Text(c, "id"), ticket = Text(c, "ticket");
                Regex safe = new Regex(@"\A[A-Za-z0-9_-]{1,64}\z");
                if (port < 1 || port > 65535 || !safe.IsMatch(track) || !safe.IsMatch(ticket)) return false;
                /* адрес берём у того, кто прислал команду, — чужую ссылку так не подсунуть */
                string url = "http://" + from + ":" + (int)port + "/stream/" + track + "?ticket=" + ticket;
                Engine.PlayRemote(new Song { Location = url, Title = Text(c, "title"), Artist = Text(c, "artist") }, value);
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
                    RemotePlay("wave", what, null);
                }
                else if (cmd == "list")
                {
                    if (!Regex.IsMatch(what, @"\A[0-9]{1,12}\z")) return false;
                    RemotePlay("list", what, null);
                }
                else
                {
                    MusicLink link = MusicLink.Parse("https://music.yandex.ru/" + what);
                    if (link == null) return false;
                    RemotePlay("link", link.Path, link, value >= 1 ? value : 0);   // треки придут из сети — играем, когда придут
                }
                return true;
            default: return false;
        }
    }

    bool LanPlay(int index)
    {
        List<Song> songs = Library.Songs;
        if (index < 0 || index >= songs.Count) return false;
        Engine.Context = "all";
        Engine.Play(songs, index);
        return true;
    }
}
