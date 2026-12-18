// Плейлисты Яндекс Музыки для плеера: список, треки и «Мне нравится». Играют их колонка, приложение
// «Яндекс Музыка» или — по желанию, неофициально — сам плеер (YmStream)
using System;
using System.Security.Cryptography;
using System.Text;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;

sealed class WaveItem { public string Id = "", Title = "", Image = "", Color = ""; }
sealed class WaveGroup { public string Title = ""; public List<WaveItem> Items = new List<WaveItem>(); }

static partial class Station
{
    public static List<Song> YmSongs(string kind)
    {
        if (!Regex.IsMatch(kind ?? "", "^[0-9]{1,12}$")) return new List<Song>();
        var songs = Songs(Get(Obj(Get(Api(MusicApi + "/users/" + Uid() + "/playlists/" + kind), "result")), "tracks") as IList);
        if (kind == "3") songs.RemoveAll(s => !s.Available);
        return songs;
    }

    // треки по ссылке на Яндекс Музыку: трек, альбом, популярное исполнителя или чужой плейлист
    public static List<Song> YmLinkSongs(MusicLink link)
    {
        if (link == null) return new List<Song>();
        if (link.Kind == "track") return Songs(Get(Api(MusicApi + "/tracks/" + link.Id), "result") as IList);
        if (link.Kind == "album")
        {
            List<object> all = new List<object>();
            IList volumes = Get(Obj(Get(Api(MusicApi + "/albums/" + link.Id + "/with-tracks"), "result")), "volumes") as IList;
            if (volumes != null) foreach (object v in volumes) { IList part = v as IList; if (part != null) foreach (object t in part) all.Add(t); }
            return Songs(all);
        }
        if (link.Kind == "artist") return Songs(Get(Obj(Get(Api(MusicApi + "/artists/" + link.Id + "/tracks?page=0&page-size=100"), "result")), "tracks") as IList);
        if (link.Uuid.Length > 0) return Songs(Get(Obj(Get(Api(MusicApi + "/playlist/" + link.Uuid + "?rich-tracks=true"), "result")), "tracks") as IList);
        return Songs(Get(Obj(Get(Api(MusicApi + "/users/" + Uri.EscapeDataString(link.User) + "/playlists/" + link.Id), "result")), "tracks") as IList);
    }

    // список треков из ответа: целые треки, обёртки {track} или только номера — их подробности берём пачками
    static List<Song> Songs(IList tracks)
    {
        List<Song> res = new List<Song>();
        List<string> bare = new List<string>();
        if (tracks != null)
            foreach (object o in tracks)
            {
                Dictionary<string, object> item = Obj(o), t = Obj(Get(item, "track"));
                if (t == null && item != null && Get(item, "title") != null) t = item;   // сам трек, без обёртки
                if (t != null) res.Add(YmSong(t));
                else if (Regex.IsMatch(Str(item, "id"), "^" + MusicLink.TrackPattern + "(:[0-9]{1,12})?$"))
                {
                    bare.Add(Str(item, "id"));
                    res.Add(new Song { Id = Str(item, "id").Split(':')[0], Available = false });
                }
            }
        /* иногда приходят только номера — подробности берём пачками */
        var resolved = new Dictionary<string, Song>();
        for (int i = 0; i < bare.Count; i += 200)
        {
            string ids = string.Join(",", bare.GetRange(i, Math.Min(200, bare.Count - i)).ToArray());
            IList more = Get(Api("POST", MusicApi + "/tracks", "track-ids=" + Uri.EscapeDataString(ids)), "result") as IList;
            if (more != null) foreach (object o in more) { Song s = YmSong(Obj(o)); resolved[s.Id] = s; }
        }
        for (int i = 0; i < res.Count; i++)
        {
            Song found;
            if (res[i].Title == "" && resolved.TryGetValue(res[i].Id, out found)) res[i] = found;
        }
        return res;
    }

    /* НЕОФИЦИАЛЬНО, включается в настройках плеера: прямая ссылка на mp3 трека — теми же запросами, что у
       приложения Яндекса, с вашим входом. Нужна подписка Плюс. Зашифрованное не трогаем. null — трек не дали */
    const string StreamSalt = "XGRlBW9FXlekgbPrRHuSiA";

    public static string YmStream(string id)
    {
        if (!MusicLink.TrackId(id)) return null;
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

    // НЕОФИЦИАЛЬНО: сам mp3 трека — для «Скачать». null — трек не дали
    public static byte[] YmFile(string id)
    {
        string url = YmStream(id);
        if (url == null) return null;
        /* сервер файлов отвечает переадресацией 308, а .NET Framework сама её не проходит — идём сами,
           и только по https на адреса Яндекса */
        for (int hop = 0; hop < 5; hop++)
        {
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = UA;
            r.AllowAutoRedirect = false;
            r.Timeout = 20000;
            r.ReadWriteTimeout = 20000;
            HttpWebResponse resp;
            try { resp = (HttpWebResponse)r.GetResponse(); }
            catch (WebException e) { resp = e.Response as HttpWebResponse; if (resp == null) throw; }
            using (resp)
            {
                int code = (int)resp.StatusCode;
                if (code >= 300 && code < 400)
                {
                    string next = resp.Headers["Location"] ?? "";
                    Uri to;
                    if (!Uri.TryCreate(new Uri(url), next, out to) || to.Scheme != Uri.UriSchemeHttps || !Regex.IsMatch(to.Host, @"(^|\.)yandex\.(net|ru)$"))
                        throw new Exception("трек переадресовали на чужой адрес");
                    url = to.AbsoluteUri;
                    continue;
                }
                if (code != 200) throw new Exception("сервер ответил " + code);
                using (Stream st = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = st.Read(buf, 0, buf.Length)) > 0)
                    {
                        ms.Write(buf, 0, n);
                        if (ms.Length > 60 << 20) throw new Exception("слишком большой файл");
                    }
                    return ms.ToArray();
                }
            }
        }
        throw new Exception("слишком много переадресаций");
    }

    /* НЕОФИЦИАЛЬНО: «радио» Яндекса — то, из чего приложение берёт «Мою волну» (user:onyourwave) и волну по
       треку (track:номер). Каждый раз — следующая пачка треков; after — последний сыгранный, чтобы поток шёл дальше */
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
        s.Available = MusicLink.TrackId(s.Id) && (!(Get(t, "available") is bool) || Bool(t, "available"))
            && !Bool(t, "deleted") && Str(t, "state") != "blocked";
        List<string> names = new List<string>();
        IList artists = Get(t, "artists") as IList;
        if (artists != null) foreach (object a in artists) names.Add(Str(Obj(a), "name"));
        s.Artist = string.Join(", ", names.ToArray());
        if (string.IsNullOrWhiteSpace(s.Artist)) s.Artist = Str(t, "ugcArtistName");
        if (s.Title.Length == 0) s.Title = Str(t, "filename");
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

}

static partial class Ym
{
    public static string TrackPath(Song s) { return (s.AlbumId.Length > 0 ? "album/" + s.AlbumId + "/" : "") + "track/" + s.Id; }
}
