// Плейлисты Яндекс Музыки для плеера: список, треки и «Мне нравится». Играют их колонка, приложение
// «Яндекс Музыка» или — по желанию, неофициально — сам плеер (YmStream)
using System;
using System.Security.Cryptography;
using System.Text;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;

sealed class WaveItem { public string Id = "", Title = "", Image = "", Color = ""; }
sealed class WaveGroup { public string Title = ""; public List<WaveItem> Items = new List<WaveItem>(); }

sealed class YmList
{
    public string Kind = "", Title = "", Cover = "";
    public int Count;
}

static partial class Station
{
    public static bool LoggedIn { get { lock (sync) return xToken != null; } }
    public static string Login { get { lock (sync) return account; } }

    // плейлисты аккаунта; «Мне нравится» (номер 3) окно показывает отдельно
    public static List<YmList> YmLists()
    {
        IList r = Get(Api(MusicApi + "/users/" + Uid() + "/playlists/list"), "result") as IList;
        List<YmList> res = new List<YmList>();
        if (r != null)
            foreach (object o in r)
            {
                Dictionary<string, object> d = Obj(o);
                YmList l = new YmList { Kind = Str(d, "kind"), Title = Str(d, "title"), Count = (int)Num(d, "trackCount"), Cover = CoverOf(d) };
                if (Regex.IsMatch(l.Kind, "^[0-9]{1,12}$") && l.Kind != "3") res.Add(l);
            }
        return res;
    }

    static string CoverOf(Dictionary<string, object> d)
    {
        Dictionary<string, object> c = Obj(Get(d, "cover"));
        string u = Str(c, "uri");
        if (u.Length == 0)
        {
            IList items = Get(c, "itemsUri") as IList;
            if (items != null && items.Count > 0) u = Convert.ToString(items[0]);
        }
        return u.Length > 0 ? u : Str(d, "ogImage");
    }

    public static List<Song> YmSongs(string kind)
    {
        if (!Regex.IsMatch(kind ?? "", "^[0-9]{1,12}$")) return new List<Song>();
        IList tracks = Get(Obj(Get(Api(MusicApi + "/users/" + Uid() + "/playlists/" + kind), "result")), "tracks") as IList;
        List<Song> res = new List<Song>();
        List<string> bare = new List<string>();
        if (tracks != null)
            foreach (object o in tracks)
            {
                Dictionary<string, object> item = Obj(o), t = Obj(Get(item, "track"));
                if (t != null) res.Add(YmSong(t));
                else if (Str(item, "id").Length > 0) bare.Add(Str(item, "id"));
            }
        /* иногда приходят только номера — подробности берём пачками */
        for (int i = 0; i < bare.Count; i += 200)
        {
            string ids = string.Join(",", bare.GetRange(i, Math.Min(200, bare.Count - i)).ToArray());
            IList more = Get(Api("POST", MusicApi + "/tracks", "track-ids=" + Uri.EscapeDataString(ids)), "result") as IList;
            if (more != null) foreach (object o in more) res.Add(YmSong(Obj(o)));
        }
        return res;
    }

    /* НЕОФИЦИАЛЬНО, включается в настройках плеера: прямая ссылка на mp3 трека — теми же запросами, что у
       приложения Яндекса, с вашим входом. Нужна подписка Плюс. Зашифрованное не трогаем. null — трек не дали */
    const string StreamSalt = "XGRlBW9FXlekgbPrRHuSiA";

    public static string YmStream(string id)
    {
        if (!Regex.IsMatch(id ?? "", "^[0-9]{1,12}$")) return null;
        IList infos = Get(Api(MusicApi + "/tracks/" + id + "/download-info"), "result") as IList;
        if (infos == null) return null;
        Dictionary<string, object> best = null;
        double rate = 0;
        foreach (object o in infos)
        {
            Dictionary<string, object> d = Obj(o);
            if (d == null || Str(d, "codec") != "mp3" || Bool(d, "preview")) continue;   // отрывки без подписки не берём
            double b = Num(d, "bitrateInKbps");
            if (best == null || b > rate) { best = d; rate = b; }
        }
        if (best == null) return null;
        string info = Str(best, "downloadInfoUrl");
        if (!Regex.IsMatch(info, @"^https://[a-z0-9.-]+\.yandex\.(net|ru)/")) return null;
        string xml = Encoding.UTF8.GetString(Download(info, 64 << 10));
        string host = Tag(xml, "host"), path = Tag(xml, "path"), ts = Tag(xml, "ts"), s = Tag(xml, "s");
        if (!Regex.IsMatch(host, @"^[a-z0-9.-]+\.yandex\.(net|ru)$") || !path.StartsWith("/") || ts.Length == 0) return null;
        string sign;
        using (MD5 md5 = MD5.Create())
            sign = BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(StreamSalt + path.Substring(1) + s))).Replace("-", "").ToLowerInvariant();
        return "https://" + host + "/get-mp3/" + sign + "/" + ts + path;
    }

    /* НЕОФИЦИАЛЬНО: «радио» Яндекса — то, из чего приложение берёт «Мою волну» (user:onyourwave) и волну по
       треку (track:номер). Каждый раз — следующая пачка треков; after — последний сыгранный, чтобы поток шёл дальше */
    public static bool IsWave(string station) { return Regex.IsMatch(station ?? "", "^[a-z][a-z-]{0,30}:[A-Za-z0-9_.-]{1,60}$"); }

    /* подборки волн, как в приложении: «топ», «по языку», «по жанру», «под настроение», «под занятие»,
       «по характеру». Список ведёт Яндекс — меняется у него, меняется и здесь */
    public static List<WaveGroup> WaveGroups()
    {
        List<WaveGroup> res = new List<WaveGroup>();
        IList waves = Get(Api(MusicApi + "/landing-blocks/waves"), "waves") as IList;
        if (waves == null) return res;
        foreach (object o in waves)
        {
            Dictionary<string, object> w = Obj(o);
            IList items = Get(w, "items") as IList;
            if (w == null || items == null) continue;
            WaveGroup g = new WaveGroup { Title = Str(w, "title") };
            foreach (object i in items)
            {
                Dictionary<string, object> d = Obj(i);
                string id = Str(d, "stationId");
                if (!IsWave(id)) continue;
                string image = Str(d, "compactImageUrl");
                g.Items.Add(new WaveItem { Id = id, Title = Str(d, "title"), Image = IsCover(image) ? image : "", Color = Str(Obj(Get(d, "colors")), "average") });
            }
            if (g.Items.Count > 0) res.Add(g);
        }
        return res;
    }

    public static List<Song> WaveTracks(string station, string after, out string batch)
    {
        batch = "";
        List<Song> res = new List<Song>();
        if (!IsWave(station)) return res;
        string url = MusicApi + "/rotor/station/" + station + "/tracks?settings2=true";
        if (Regex.IsMatch(after ?? "", "^[0-9]{1,12}$")) url += "&queue=" + after;
        Dictionary<string, object> r = Obj(Get(Api(url), "result"));
        batch = Str(r, "batchId");
        IList seq = Get(r, "sequence") as IList;
        if (seq != null)
            foreach (object o in seq)
            {
                Dictionary<string, object> t = Obj(Get(Obj(o), "track"));
                if (t != null) res.Add(YmSong(t));
            }
        return res;
    }

    // волна учится на том, что вы слушаете: начали трек, дослушали, пропустили
    public static void WaveFeedback(string station, string batch, string type, Song s, double played)
    {
        if (!IsWave(station) || !Regex.IsMatch(batch ?? "", "^[A-Za-z0-9._-]{0,80}$")) return;
        StringBuilder b = new StringBuilder("{\"type\":\"" + type + "\",\"timestamp\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture) + "\",\"from\":\"resonance-player\"");
        if (s != null && Regex.IsMatch(s.Id, "^[0-9]{1,12}$"))
        {
            b.Append(",\"trackId\":\"" + s.Id + (Regex.IsMatch(s.AlbumId, "^[0-9]{1,12}$") ? ":" + s.AlbumId : "") + "\"");
            if (type != "trackStarted") b.Append(",\"totalPlayedSeconds\":" + Math.Max(0, played).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        }
        b.Append("}");
        try { Api("POST", MusicApi + "/rotor/station/" + station + "/feedback" + (batch.Length > 0 ? "?batch-id=" + batch : ""), b.ToString(), "application/json"); }
        catch (Exception e) { Report("волна: " + e.Message); }
    }

    static string Tag(string xml, string name)
    {
        Match m = Regex.Match(xml ?? "", "<" + name + ">([^<]*)</" + name + ">");
        return m.Success ? m.Groups[1].Value : "";
    }

    // поиск по всей Яндекс Музыке: первые полсотни треков
    public static List<Song> YmSearch(string text)
    {
        Dictionary<string, object> r = Api(MusicApi + "/search?type=track&page=0&text=" + Uri.EscapeDataString(text ?? ""));
        IList results = Get(Obj(Get(Obj(Get(r, "result")), "tracks")), "results") as IList;
        List<Song> res = new List<Song>();
        if (results != null) foreach (object o in results) { Dictionary<string, object> t = Obj(o); if (t != null) res.Add(YmSong(t)); }
        return res;
    }

    static Song YmSong(Dictionary<string, object> t)
    {
        Song s = new Song { Id = Str(t, "id"), Title = Str(t, "title"), Duration = Num(t, "durationMs") / 1000, CoverUri = Str(t, "coverUri") };
        if (Str(t, "version").Length > 0) s.Title += " (" + Str(t, "version") + ")";
        s.Available = !(Get(t, "available") is bool) || Bool(t, "available");
        List<string> names = new List<string>();
        IList artists = Get(t, "artists") as IList;
        if (artists != null) foreach (object a in artists) names.Add(Str(Obj(a), "name"));
        s.Artist = string.Join(", ", names.ToArray());
        IList albums = Get(t, "albums") as IList;
        if (albums != null && albums.Count > 0) { s.AlbumId = Str(Obj(albums[0]), "id"); s.Album = Str(Obj(albums[0]), "title"); }
        return s;
    }

    // обложка для списков: без общего запоминания последней картинки — их на экране много сразу
    public static byte[] Picture(string uri, string size)
    {
        uri = uri ?? "";
        if (!IsCover(uri)) return null;
        return Download((uri.StartsWith("https://") ? uri : "https://" + uri).Replace("%%", size), 4 << 20);
    }

    // включить на колонке трек (type = track) или свой плейлист (type = playlist, id — его номер).
    // null — команда отправлена, иначе — что пошло не так
    public static string YmPlay(string type, string id)
    {
        lock (sync) if (phase != "connected") return "Колонка не подключена";
        try
        {
            if (type == "playlist") id = Uid() + ":" + id;
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["command"] = "playMusic"; p["type"] = type; p["id"] = id;
            if (!Send(p)) return "Колонка не ответила";
            Report("плеер → колонка: " + type + " " + id);
            return null;
        }
        catch (Exception e) { Report("Музыка: " + e.Message); return "Яндекс Музыка не ответила"; }
    }
}

// адреса Яндекс Музыки и открытие их на компьютере
static class Ym
{
    public static string TrackPath(Song s) { return (s.AlbumId.Length > 0 ? "album/" + s.AlbumId + "/" : "") + "track/" + s.Id; }
    public static string ListPath(string kind) { return Quick.Address(Quick.Liked, Station.Login) == "collection" ? "collection" : "users/" + Station.Login + "/playlists/" + kind; }
    public static string Url(string path) { return "https://music.yandex.ru/" + path; }

    // в приложении «Яндекс Музыка», а без него — на сайте
    public static bool Open(string path)
    {
        if (!Regex.IsMatch(path ?? "", "^[A-Za-z0-9._@/-]+$")) return false;
        try
        {
            if (Quick.App != null) Process.Start(Quick.App, "\"yandexmusic://" + path + "\"");
            else Process.Start(Url(path));
            return true;
        }
        catch (Exception e) { Station.Log("плеер: не открылось — " + e.Message); return false; }
    }
}
