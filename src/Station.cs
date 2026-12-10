// Яндекс Станция для Resonance Mini: вход в Яндекс по QR-коду, поиск колонки в домашней сети
// и локальное подключение к ней (протокол «Глагол» — им же пользуется интеграция AlexxIT для Home Assistant).
// Токены хранятся только на этом компьютере, зашифрованные Windows (DPAPI), в station.dat рядом с exe.
// В интернет программа ходит только к Яндексу: вход, список колонок, обложки и Яндекс Музыка (лайки, ссылки на треки).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// что видит окно: снимок состояния на момент запроса
sealed class Snapshot
{
    public string Phase = "", Note = "", Account = "", Name = "", Link = "";
    public string Title = "", Artist = "", Id = "", Type = "", Cover = "";
    public string Source = "";   // "" — Станция, иначе приложение-плеер на компьютере
    public bool Playing, HasTrack, HasNext, HasPrev;
    public bool CanRate, Liked, Disliked;   // трек из Яндекс Музыки: можно лайкнуть, поделиться, открыть
    public bool RatePending;                // номер трека ещё ищется, но, судя по прошлому, оценить его будет можно
    public string Known = "";               // номер трека, если плеер сообщил его сам
    public double Duration, Progress, Volume;
    public int LinkLeft, Seq;
}

static partial class Station
{
    const string Passport = "https://passport.yandex.ru/pwl-yandex";
    const string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ResonanceMini/1";
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static readonly byte[] Entropy = Encoding.ASCII.GetBytes("ResonanceMini.Station.v1");
    static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public class AuthException : Exception { public AuthException(string m) : base(m) { } }

    static readonly object sync = new object(), sendLock = new object(), cacheLock = new object();
    static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static Thread worker, loginThread;

    static string phase = "unlinked";   // unlinked | login | search | connecting | connected
    static string note = "", account = "";
    static string xToken, musicToken, savedDevice;
    static string devName = "", devId, devToken;
    static ClientWebSocket socket;
    static Dictionary<string, object> player;
    static bool playing;
    static double volume;
    static DateTime stateAt = DateTime.MinValue;
    static int seq;

    static CookieContainer loginJar;
    static Dictionary<string, string> loginHeaders;
    static string loginSubmit, loginLink;
    static DateTime loginUntil;

    static string coverKey;
    static byte[] coverBytes;

    const string MusicApi = "https://api.music.yandex.net";
    static string uid, libraryTrack = "";
    static HashSet<string> likes, dislikes;    // null — библиотека аккаунта ещё не загружена
    static DateTime libraryAt = DateTime.MinValue;
    static int libraryBusy;
    static readonly Dictionary<string, string> links = new Dictionary<string, string>();

    static volatile string trustHost;

    static volatile bool started, stored;   // stored — вход этой программы лежит в station.dat
    static DateTime syncAt = DateTime.MinValue;

    /* виджет и плеер — разные программы с общим входом: вошли или вышли в одной — другая замечает сама */
    static void Sync()
    {
        if (!started || (DateTime.UtcNow - syncAt).TotalSeconds < 3) return;
        syncAt = DateTime.UtcNow;
        bool exists = File.Exists(DataPath), linked;
        lock (sync) linked = xToken != null;
        if (linked && stored && !exists) Forget("");
        else if (!linked && exists) { Load(false); wake.Set(); }
    }

    public static void Init()
    {
        Json.MaxJsonLength = int.MaxValue;
        try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; } catch { }
        ServicePointManager.ServerCertificateValidationCallback = CheckCert;
        Load(true);
        started = true;
    }

    // у колонки самоподписанный сертификат: доверяем ему только для её адреса в домашней сети
    static bool CheckCert(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;
        string host = trustHost;
        HttpWebRequest r = sender as HttpWebRequest;
        if (host == null || r == null || r.RequestUri.Host != host) return false;
        string thumb = trustThumb;
        return thumb == null || SameCert(cert, thumb);
    }

    // ---------- JSON ----------
    static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }
    static object Get(Dictionary<string, object> d, string k)
    {
        object v;
        return d != null && d.TryGetValue(k, out v) ? v : null;
    }
    static Dictionary<string, object> Parse(string s)
    {
        try { return Obj(Json.DeserializeObject(s)); } catch { return null; }
    }
    static string Str(Dictionary<string, object> d, string k)
    {
        object v = Get(d, k);
        return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
    }
    static double Num(Dictionary<string, object> d, string k)
    {
        object v = Get(d, k);
        try { return v == null ? 0 : Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return 0; }
    }
    static bool Bool(Dictionary<string, object> d, string k) { object v = Get(d, k); return v is bool && (bool)v; }

    // ---------- HTTP ----------
    static string Http(string method, string url, string body, string type, CookieContainer jar,
                       Dictionary<string, string> headers, out int status)
    {
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
        r.Method = method;
        r.UserAgent = UA;
        r.Accept = "application/json, text/html, */*";
        r.Timeout = 12000;
        r.ReadWriteTimeout = 12000;
        r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
        if (jar != null) r.CookieContainer = jar;
        if (headers != null) foreach (KeyValuePair<string, string> h in headers) r.Headers[h.Key] = h.Value;
        if (body != null)
        {
            byte[] b = Encoding.UTF8.GetBytes(body);
            r.ContentType = type;
            r.ContentLength = b.Length;
            using (Stream s = r.GetRequestStream()) s.Write(b, 0, b.Length);
        }
        HttpWebResponse resp;
        try { resp = (HttpWebResponse)r.GetResponse(); }
        catch (WebException e) { resp = e.Response as HttpWebResponse; if (resp == null) throw; }
        using (resp)
        {
            status = (int)resp.StatusCode;
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
        }
    }

    public static byte[] YouTubeCover(string url)
    {
        return YouTubeMusic.CoverUrl(url) ? Download(url, 4 << 20, false) : null;
    }

    static byte[] Download(string url, int max, bool redirects = true)
    {
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = UA;
        r.Timeout = 15000;
        r.ReadWriteTimeout = 15000;
        r.AllowAutoRedirect = redirects;
        using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
        using (Stream s = resp.GetResponseStream())
        using (MemoryStream ms = new MemoryStream())
        {
            byte[] buf = new byte[65536];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > max) throw new Exception("слишком большой файл");
            }
            return ms.ToArray();
        }
    }

    // ---------- вход по QR ----------
    // ссылка для QR-кода; пока код жив, повторный вызов отдаёт ту же
    public static string StartLogin()
    {
        lock (sync) { if (loginLink != null && DateTime.UtcNow < loginUntil) return loginLink; }
        CookieContainer jar = new CookieContainer();
        int st;
        string html = Http("GET", Passport, null, null, jar, null, out st);
        Match m = Regex.Match(html, "__CSRF__ = \"([^\"]+)");
        if (!m.Success) throw new Exception("страница входа Яндекса изменилась (" + st + ")");
        Dictionary<string, string> h = new Dictionary<string, string>();
        h["X-CSRF-Token"] = m.Groups[1].Value;
        string submit = Http("POST", Passport + "/api/passport/auth/password/submit",
            "{\"retpath\":\"https://passport.yandex.ru/\"}", "application/json", jar, h, out st);
        string track = Str(Parse(submit), "track_id");
        if (track.Length == 0) throw new Exception("вход недоступен (" + st + ")");
        string code = Http("POST", Passport + "/api/passport/auth/magic/code",
            "location_id=0&magic_track_id=" + Uri.EscapeDataString(track) + "&track_id=",
            "application/x-www-form-urlencoded", jar, h, out st);
        string link = Str(Parse(code), "link");
        if (!link.StartsWith("https://")) throw new Exception("Яндекс не выдал код входа (" + st + ")");
        lock (sync)
        {
            loginJar = jar; loginHeaders = h; loginSubmit = submit; loginLink = link;
            loginUntil = DateTime.UtcNow.AddMinutes(4);
            note = "";
            if (xToken == null) phase = "login";
            if (loginThread == null || !loginThread.IsAlive)
            {
                loginThread = new Thread(PollLogin);
                loginThread.IsBackground = true;
                loginThread.Start();
            }
        }
        return link;
    }

    // передумали подключать: код больше не ждём
    public static void CancelLogin()
    {
        lock (sync)
        {
            loginLink = null;
            if (xToken == null) { phase = "unlinked"; note = ""; }
        }
    }

    static void PollLogin()
    {
        while (true)
        {
            Thread.Sleep(2000);
            CookieContainer jar;
            Dictionary<string, string> h;
            string submit;
            lock (sync)
            {
                if (loginLink == null) return;
                if (DateTime.UtcNow > loginUntil)
                {
                    loginLink = null;
                    if (xToken == null) { phase = "unlinked"; note = "expired"; }
                    return;
                }
                jar = loginJar; h = loginHeaders; submit = loginSubmit;
            }
            try
            {
                int st;
                Dictionary<string, object> r = Parse(Http("POST", Passport + "/api/passport/auth/magic/code/status",
                    submit, "application/json", jar, h, out st));
                if (Str(r, "state") != "otp_auth_finished") continue;
                Http("POST", Passport + "/api/passport/sessions/get_session",
                    "track_id=" + Uri.EscapeDataString(Str(r, "trackId")), "application/x-www-form-urlencoded", jar, h, out st);
                Dictionary<string, string> ch = new Dictionary<string, string>();
                ch["Ya-Client-Host"] = "passport.yandex.ru";
                ch["Ya-Client-Cookie"] = jar.GetCookieHeader(new Uri("https://passport.yandex.ru/"));
                string x = Str(Parse(Http("POST", "https://mobileproxy.passport.yandex.net/1/bundle/oauth/token_by_sessionid",
                    "client_id=c0ebe342af7d48fbbbfcf2d2eedb8f9e&client_secret=ad0a908f0aa341a182a37ecd75bc319e",
                    "application/x-www-form-urlencoded", null, ch, out st)), "access_token");
                if (x.Length == 0) throw new Exception("Яндекс не выдал токен (" + st + ")");
                string name = "";
                try
                {
                    Dictionary<string, string> ah = new Dictionary<string, string>();
                    ah["Authorization"] = "OAuth " + x;
                    name = Str(Parse(Http("GET", "https://mobileproxy.passport.yandex.net/1/bundle/account/short_info/?avatar_size=islands-300",
                        null, null, null, ah, out st)), "display_login");
                }
                catch { }
                string music = MusicToken(x);
                lock (sync)
                {
                    xToken = x; musicToken = music; account = name;
                    loginLink = null; note = ""; phase = "search";
                }
                Save(true);
                wake.Set();
                return;
            }
            catch (Exception e) { lock (sync) note = e.Message; }
        }
    }

    static string MusicToken(string x)
    {
        int st;
        Dictionary<string, object> r = Parse(Http("POST", "https://oauth.mobile.yandex.net/1/token",
            "client_secret=53bc75238f0c4d08a118e51fe9203300&client_id=23cabbbdc6cd418abb4b39c32c41195d&grant_type=x-token&access_token=" + Uri.EscapeDataString(x),
            "application/x-www-form-urlencoded", null, null, out st));
        string m = Str(r, "access_token");
        if (m.Length > 0) return m;
        if (st == 400 || st == 401 || st == 403) throw new AuthException("relogin");
        throw new Exception("Яндекс недоступен (" + st + ")");
    }

    // запрос к API колонок и Музыки: при отказе токен Музыки обновляется из основного
    static Dictionary<string, object> Api(string url) { return Api("GET", url, null); }
    static Dictionary<string, object> Api(string method, string url, string form) { return Api(method, url, form, "application/x-www-form-urlencoded"); }
    static Dictionary<string, object> Api(string method, string url, string form, string type)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string m, x;
            lock (sync) { m = musicToken; x = xToken; }
            if (x == null) throw new AuthException("relogin");
            if (m == null)
            {
                m = MusicToken(x);
                lock (sync) musicToken = m;
                Save();
            }
            Dictionary<string, string> h = new Dictionary<string, string>();
            h["Authorization"] = "OAuth " + m;
            if (url.StartsWith(MusicApi)) h["X-Yandex-Music-Client"] = "YandexMusicAndroid/24023621";
            int st;
            string body = Http(method, url, form, form != null ? type : null, null, h, out st);
            if (st == 200) return Parse(body);
            if (st == 401 || st == 403) { lock (sync) musicToken = null; continue; }
            throw new Exception("Яндекс ответил " + st);
        }
        throw new AuthException("relogin");
    }

    // ---------- хранение ----------
    // данные — в %LOCALAPPDATA%\ResonanceMini, где бы ни лежал сам exe
    public static string Dir
    {
        get
        {
            string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResonanceMini");
            try { Directory.CreateDirectory(d); } catch { }
            return d;
        }
    }
    static string DataPath { get { return Path.Combine(Dir, "station.dat"); } }

    static void Save() { Save(false); }
    static void Save(bool signedIn)
    {
        /* вышли в другой программе — не возвращаем вход своей записью */
        if (!signedIn && stored && !File.Exists(DataPath)) return;
        Dictionary<string, object> d = new Dictionary<string, object>();
        lock (sync)
        {
            if (xToken == null) return;
            d["x"] = xToken; d["m"] = musicToken; d["account"] = account; d["device"] = savedDevice;
        }
        try
        {
            byte[] plain = Encoding.UTF8.GetBytes(Json.Serialize(d));
            File.WriteAllBytes(DataPath, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
            stored = true;
        }
        catch { }
    }

    // borrow — можно взять вход у обоев Resonance, если своего ещё нет
    static void Load(bool borrow)
    {
        try
        {
            /* в обоях Resonance уже выполнен вход — берём его, второй раз сканировать код не нужно */
            string path = DataPath;
            byte[] entropy = Entropy;
            if (!File.Exists(path))
            {
                if (!borrow) return;
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ResonanceControl", "station.dat");
                entropy = Encoding.ASCII.GetBytes("Resonance.Station.v1");
                if (!File.Exists(path)) return;
            }
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(path), entropy, DataProtectionScope.CurrentUser);
            Dictionary<string, object> d = Parse(Encoding.UTF8.GetString(plain));
            string x = Str(d, "x");
            if (x.Length == 0) return;
            lock (sync)
            {
                xToken = x;
                musicToken = Str(d, "m").Length > 0 ? Str(d, "m") : null;
                account = Str(d, "account");
                savedDevice = Str(d, "device").Length > 0 ? Str(d, "device") : null;
                phase = "search";
            }
            if (path != DataPath) Save(true);
            else stored = true;
        }
        catch { }
    }

    static void Forget(string why)
    {
        ClientWebSocket ws;
        lock (sync)
        {
            xToken = null; musicToken = null; account = ""; savedDevice = null; devName = "";
            player = null; playing = false; ws = socket; phase = "unlinked"; note = why;
            uid = null; likes = dislikes = null; links.Clear(); stored = false;
        }
        try { File.Delete(DataPath); } catch { }
        if (ws != null) try { ws.Abort(); } catch { }
    }

    public static void Logout() { Forget(""); }

    // ---------- подключение к колонке ----------
    public static void Touch()
    {
        lock (sync)
        {
            if (worker != null) return;
            worker = new Thread(Run);
            worker.IsBackground = true;
            worker.Start();
        }
    }

    static void Run()
    {
        WatchNetwork();
        while (true)
        {
            bool linked;
            lock (sync) linked = xToken != null;
            if (!linked) { wake.WaitOne(3000); continue; }
            try { Connect(); fails = 0; }
            catch (AuthException) { Forget("relogin"); continue; }
            catch (Exception e)
            {
                Exception inner = e is AggregateException && e.InnerException != null ? e.InnerException : e;
                lock (sync) note = inner.Message;
            }
            lock (sync) if (xToken != null) phase = "search";
            fails++;
            wake.WaitOne(Pause());
        }
    }

    static void Connect()
    {
        lock (sync) phase = "search";
        IList devs = Devices();
        if (devs == null || devs.Count == 0) throw new Exception("к аккаунту не привязано ни одной колонки");
        Mdns.Found where;
        Dictionary<string, object> dev = Direct(devs, out where);
        if (dev == null)
            foreach (Mdns.Found f in Mdns.Browse("_yandexio._tcp.local", 2500))
                foreach (object o in devs)
                {
                    Dictionary<string, object> d = Obj(o);
                    if (f.DeviceId == Str(d, "id") && (dev == null || f.DeviceId == savedDevice)) { dev = d; where = f; }
                }
        if (dev == null) throw new Exception("колонка не найдена в домашней сети");
        Dictionary<string, object> tk = Api("https://quasar.yandex.net/glagol/token?device_id=" + Uri.EscapeDataString(Str(dev, "id")) +
            "&platform=" + Uri.EscapeDataString(Str(dev, "platform")));
        string token = Str(tk, "token");
        if (token.Length == 0) throw new Exception("колонка не выдала токен");
        lock (sync) { devId = Str(dev, "id"); devName = Str(dev, "name"); devToken = token; phase = "connecting"; }
        trustHost = where.Host;
        ClientWebSocket ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
        try
        {
            if (!ws.ConnectAsync(new Uri("wss://" + where.Host + ":" + where.Port + "/"), CancellationToken.None).Wait(8000))
                throw new Exception("колонка не отвечает");
            lock (sync) { socket = ws; phase = "connected"; note = ""; savedDevice = devId; }
            fails = 0;
            Save();
            Dictionary<string, object> hello = new Dictionary<string, object>();
            hello["command"] = "softwareVersion";
            Send(hello);
            byte[] buf = new byte[1 << 16];
            MemoryStream msg = new MemoryStream();
            while (ws.State == WebSocketState.Open)
            {
                Task<WebSocketReceiveResult> t = ws.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None);
                if (!t.Wait(20000)) break;   // колонка шлёт состояние хотя бы раз в несколько секунд: молчание — обрыв
                WebSocketReceiveResult r = t.Result;
                if (r.MessageType == WebSocketMessageType.Close) break;
                msg.Write(buf, 0, r.Count);
                if (!r.EndOfMessage) continue;
                OnMessage(Encoding.UTF8.GetString(msg.GetBuffer(), 0, (int)msg.Length));
                msg.SetLength(0);
            }
        }
        finally
        {
            lock (sync)
            {
                if (socket == ws) socket = null;
                player = null;
                playing = false;
                Monitor.PulseAll(sync);
            }
            try { ws.Abort(); } catch { }
            ws.Dispose();
        }
    }

    static void OnMessage(string text)
    {
        Dictionary<string, object> st = Obj(Get(Parse(text), "state"));
        if (st == null) return;
        string id;
        lock (sync)
        {
            playing = Bool(st, "playing");
            if (Get(st, "volume") != null) volume = Num(st, "volume");
            player = Obj(Get(st, "playerState"));
            stateAt = DateTime.UtcNow;
            seq++;
            id = player != null ? Str(player, "id") : "";
            Monitor.PulseAll(sync);
        }
        /* новый трек — заодно освежаем лайки: их могли поставить голосом или в телефоне */
        if (id != libraryTrack) { libraryTrack = id; if (IsTrackId(id)) RefreshLibrary(); }
    }

    static bool Send(Dictionary<string, object> payload, ClientWebSocket connection = null, string track = null)
    {
        lock (sendLock)
        {
            ClientWebSocket ws;
            string token;
            lock (sync)
            {
                ws = socket;
                token = devToken;
                if (connection != null && (ws != connection || phase != "connected")) return false;
                if (track != null && (!playing || Str(player, "id") != track)) return false;
            }
            if (ws == null || ws.State != WebSocketState.Open) return false;
            var message = new Dictionary<string, object>
            {
                { "conversationToken", token }, { "id", Guid.NewGuid().ToString() }, { "payload", payload },
                { "sentTime", (long)(DateTime.UtcNow - Epoch).TotalMilliseconds }
            };
            byte[] b = Encoding.UTF8.GetBytes(Json.Serialize(message));
            try { return ws.SendAsync(new ArraySegment<byte>(b), WebSocketMessageType.Text, true, CancellationToken.None).Wait(5000); }
            catch { return false; }
        }
    }

    // команды: play | pause | playpause | next | prev | seek (v — секунды) | volume (v — 0..1)
    public static bool Command(string c, double v)
    {
        Dictionary<string, object> p = new Dictionary<string, object>();
        bool now;
        lock (sync) now = playing;
        switch (c)
        {
            case "play": p["command"] = "play"; break;
            case "pause": p["command"] = "stop"; break;
            case "playpause": p["command"] = now ? "stop" : "play"; break;
            case "next": p["command"] = "next"; break;
            case "prev": p["command"] = "prev"; break;
            case "seek":
                return v >= 0 && Send(SeekPayload(v));
            case "volume":
                if (v < 0 || v > 1) return false;
                p["command"] = "setVolume"; p["volume"] = Math.Round(v, 2);
                break;
            default: return false;
        }
        return Send(p);
    }

    // включить на колонке то, что по ссылке. null — команда отправлена, иначе — что пошло не так
    public static string PlayLink(MusicLink link)
    {
        lock (sync) if (phase != "connected") return "Колонка не подключена";
        try
        {
            string id = link.Id;
            if (link.Kind == "playlist")
            {
                /* колонке нужен плейлист в виде «владелец:номер» — узнаём его у Музыки */
                Dictionary<string, object> r = Obj(Get(Api(MusicApi + (link.Uuid.Length > 0
                    ? "/playlist/" + Uri.EscapeDataString(link.Uuid)
                    : "/users/" + Uri.EscapeDataString(link.User) + "/playlists/" + link.Id)), "result"));
                string owner = Str(Obj(Get(r, "owner")), "uid"), kind = Str(r, "kind");
                if (owner.Length == 0 || kind.Length == 0) return "Плейлист не найден или закрыт";
                id = owner + ":" + kind;
            }
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["command"] = "playMusic"; p["type"] = link.Kind; p["id"] = id;
            if (!Send(p)) return "Колонка не ответила";
            Report("по ссылке на колонку: " + link.Kind + " " + id);
            return null;
        }
        catch (Exception e) { Report("Музыка: " + e.Message); return "Яндекс Музыка не ответила"; }
    }

    // «Моя волна» или «Мне нравится» на колонке. null — команда отправлена, иначе — что пошло не так
    public static string PlayQuick(string what)
    {
        if (what == Quick.Wave) return PlayWave(Quick.PersonalWave, null, null);
        lock (sync) if (phase != "connected") return "Колонка не подключена";
        try
        {
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["command"] = "playMusic"; p["type"] = "playlist"; p["id"] = Quick.LikedId(Uid());
            if (!Send(p)) return "Колонка не ответила";
            Report("на колонку: " + Quick.Name(what));
            return null;
        }
        catch (Exception e) { Report("Музыка: " + e.Message); return "Яндекс Музыка не ответила"; }
    }

    public static bool IsWave(string id) { return Regex.IsMatch(id ?? "", "^[a-z][a-z-]{0,30}:[A-Za-z0-9_.-]{1,60}$"); }

    public static string PlayWave(string id, string title, string artist)
    {
        lock (sync) if (phase != "connected") return "Колонка не подключена";
        if (!IsWave(id)) return "Не удалось определить волну";

        var payload = new Dictionary<string, object> { { "command", "playMusic" }, { "type", "radio" }, { "id", id } };
        if (!Send(payload)) return "Колонка не ответила";
        Report("волна на колонку: " + id);
        return null;
    }

    public static Snapshot Snap()
    {
        Sync();
        Snapshot s = new Snapshot();
        lock (sync)
        {
            s.Phase = phase; s.Note = note; s.Account = account; s.Name = devName;
            s.Volume = volume; s.Seq = seq;
            if (loginLink != null && DateTime.UtcNow < loginUntil)
            {
                s.Link = loginLink;
                s.LinkLeft = (int)(loginUntil - DateTime.UtcNow).TotalSeconds;
            }
            if (phase == "connected" && player != null && Str(player, "title").Length > 0)
            {
                double prog = Num(player, "progress");
                if (playing) prog += (DateTime.UtcNow - stateAt).TotalSeconds;
                s.HasTrack = true;
                s.Playing = playing;
                s.Title = Str(player, "title");
                s.Artist = Str(player, "subtitle");
                s.Duration = Num(player, "duration");
                s.Progress = prog;
                s.Id = Str(player, "id");
                s.Type = Str(player, "type");
                s.Cover = Str(Obj(Get(player, "extra")), "coverURI");
                s.HasNext = Bool(player, "hasNext");
                s.HasPrev = Bool(player, "hasPrev");
                s.CanRate = IsTrackId(s.Id);
                s.Liked = likes != null && likes.Contains(s.Id);
                s.Disliked = dislikes != null && dislikes.Contains(s.Id);
            }
            Report(phase + "  " + devName + "  " + (s.HasTrack ? s.Title + (playing ? " ▶" : " ⏸") : "-") + (note.Length > 0 ? "  [" + note + "]" : ""));
        }
        return s;
    }

    // открыть страницу входа в браузере компьютера — только текущую ссылку Яндекса
    public static bool OpenLogin()
    {
        string link;
        lock (sync) link = loginLink;
        if (link == null || !Regex.IsMatch(link, "^https://[a-z0-9.-]*yandex\\.(ru|com)/")) return false;
        try { Process.Start(link); return true; } catch { return false; }
    }

    // адрес картинки на серверах Яндекса: avatars.yandex.net, avatars.mds.yandex.net, music-avatars.music.yandex.net…
    public static bool IsCover(string uri) { return uri != null && Regex.IsMatch(uri, @"^(https://)?([a-z0-9-]+\.)+yandex\.net/[^\s]+$"); }

    // обложка; только с серверов картинок Яндекса
    public static byte[] Cover(string uri, string size)
    {
        uri = uri ?? "";
        if (!IsCover(uri)) return null;
        string url = (uri.StartsWith("https://") ? uri : "https://" + uri).Replace("%%", size);
        lock (cacheLock) if (url == coverKey) return coverBytes;
        byte[] b = Download(url, 8 << 20);
        lock (cacheLock) { coverKey = url; coverBytes = b; }
        return b;
    }

    // ---------- Яндекс Музыка: лайки, дизлайки, ссылка на трек ----------
    // у треков Музыки числовой id; у радио и прочего — нет, их не оценить и не открыть
    public static bool IsTrackId(string id) { return id != null && Regex.IsMatch(id, "^[0-9]{1,12}$"); }

    static string Uid()
    {
        lock (sync) if (uid != null) return uid;
        string u = Str(Obj(Get(Obj(Get(Api(MusicApi + "/account/status"), "result")), "account")), "uid");
        if (u.Length == 0) throw new Exception("нет аккаунта Яндекс Музыки");
        lock (sync) uid = u;
        return u;
    }

    // kind: likes | dislikes
    static HashSet<string> Library(string kind)
    {
        Dictionary<string, object> r = Api(MusicApi + "/users/" + Uid() + "/" + kind + "/tracks");
        IList tracks = Get(Obj(Get(Obj(Get(r, "result")), "library")), "tracks") as IList;
        HashSet<string> set = new HashSet<string>();
        if (tracks != null) foreach (object t in tracks) { string id = Str(Obj(t), "id"); if (id.Length > 0) set.Add(id); }
        return set;
    }

    // библиотека аккаунта — в фоне и не чаще раза в минуту
    static void RefreshLibrary()
    {
        if ((DateTime.UtcNow - libraryAt).TotalSeconds < 60 || Interlocked.Exchange(ref libraryBusy, 1) == 1) return;
        libraryAt = DateTime.UtcNow;
        Task.Run(() =>
        {
            try
            {
                HashSet<string> l = Library("likes"), d = Library("dislikes");
                lock (sync) { likes = l; dislikes = d; }
            }
            catch (Exception e) { Report("Музыка: " + e.Message); }
            finally { libraryBusy = 0; }
        });
    }

    // поставить или снять лайк (kind = likes) или дизлайк (kind = dislikes)
    public static bool Rate(string id, string kind, bool on)
    {
        if (!IsTrackId(id) || (kind != "likes" && kind != "dislikes")) return false;
        try
        {
            Api("POST", MusicApi + "/users/" + Uid() + "/" + kind + "/tracks/" + (on ? "add-multiple" : "remove"), "track-ids=" + id);
            bool loaded;
            lock (sync)
            {
                HashSet<string> set = kind == "likes" ? likes : dislikes, other = kind == "likes" ? dislikes : likes;
                if (set != null) { if (on) set.Add(id); else set.Remove(id); }
                if (on && other != null) other.Remove(id);   // лайк снимает дизлайк и наоборот
                loaded = set != null;
            }
            if (!loaded) { libraryAt = DateTime.MinValue; RefreshLibrary(); }   // библиотеки ещё нет — загрузим уже с этой оценкой
            Report((kind == "likes" ? "лайк " : "дизлайк ") + (on ? "поставлен" : "снят") + " — трек " + id);
            return true;
        }
        catch (Exception e) { Report("Музыка: " + e.Message); return false; }
    }

    // ссылка на трек: альбом узнаём у Музыки один раз; без него — поиск по названию
    public static string Link(string id, string query)
    {
        if (IsTrackId(id))
        {
            lock (sync) { string known; if (links.TryGetValue(id, out known)) return known; }
            try
            {
                IList res = Get(Api("POST", MusicApi + "/tracks", "track-ids=" + id), "result") as IList;
                IList albums = res != null && res.Count > 0 ? Get(Obj(res[0]), "albums") as IList : null;
                string album = albums != null && albums.Count > 0 ? Str(Obj(albums[0]), "id") : "";
                if (album.Length > 0)
                {
                    string link = "https://music.yandex.ru/album/" + album + "/track/" + id;
                    lock (sync) links[id] = link;
                    return link;
                }
            }
            catch (Exception e) { Report("Музыка: " + e.Message); }
        }
        return "https://music.yandex.ru/search?text=" + Uri.EscapeDataString((query ?? "").Trim());
    }

    // ---------- номер трека для плеера в браузере ----------
    // браузер сообщает только название, исполнителя и длительность, а для лайка нужен номер трека в Музыке:
    // ищем его там и берём только точное совпадение, чтобы не лайкнуть что-то другое
    sealed class Hit { public string Id; public double Duration; }
    static readonly Dictionary<string, List<Hit>> matches = new Dictionary<string, List<Hit>>();
    static readonly Dictionary<string, DateTime> asked = new Dictionary<string, DateTime>();   // до какого времени не спрашиваем: идёт поиск или не удался

    static readonly Dictionary<string, int> missed = new Dictionary<string, int>();            // сколько раз подряд не удался
    static string matchKey = "";
    static DateTime matchAt;

    // null — не вошли, трек не из Музыки или ответа ещё нет (поиск идёт в фоне: pending)
    public static string Match(string title, string artist, double duration, out bool pending)
    {
        pending = false;
        lock (sync) if (xToken == null) return null;
        string t = Plain(title), a = Plain(artist);
        if (t.Length == 0 || a.Length == 0) return null;
        string key = a + "|" + t;
        List<Hit> hits;
        double since;
        lock (matches)
        {
            if (matchKey != key) { matchKey = key; matchAt = DateTime.UtcNow; }
            since = (DateTime.UtcNow - matchAt).TotalSeconds;
            if (!matches.TryGetValue(key, out hits))
            {
                pending = since < 10;
                DateTime until;
                if (asked.TryGetValue(key, out until) && DateTime.UtcNow < until) return null;
                asked[key] = DateTime.UtcNow.AddSeconds(30);   // пока идёт этот поиск, второй не начинаем
                Task.Run(() => Search(key, artist + " " + title, t, a));
                return null;
            }
        }
        string id = Closest(hits, duration);
        /* браузер присылает длительность чуть позже названия — первые секунды она бывает от прошлого трека */
        pending = id == null && hits.Count > 0 && since < 4;
        return id;
    }

    /* та же песня бывает в нескольких версиях — берём ближайшую по длительности, не дальше трёх секунд */
    static string Closest(List<Hit> hits, double duration)
    {
        Hit best = null;
        foreach (Hit h in hits)
        {
            if (duration > 0 && Math.Abs(h.Duration - duration) > 3) continue;
            if (best == null || (duration > 0 && Math.Abs(h.Duration - duration) < Math.Abs(best.Duration - duration))) best = h;
        }
        return best != null ? best.Id : null;
    }

    static void Search(string key, string query, string title, string artist)
    {
        try
        {
            Dictionary<string, object> r = Api(MusicApi + "/search?type=track&page=0&text=" + Uri.EscapeDataString(query));
            IList results = Get(Obj(Get(Obj(Get(r, "result")), "tracks")), "results") as IList;
            List<Hit> hits = new List<Hit>();
            if (results != null)
                foreach (object o in results)
                {
                    Dictionary<string, object> d = Obj(o);
                    string name = Str(d, "title"), id = Str(d, "id");
                    if (!IsTrackId(id) || (Plain(name) != title && Plain(name + " " + Str(d, "version")) != title)) continue;
                    IList who = Get(d, "artists") as IList;
                    bool same = false;
                    if (who != null)
                        foreach (object w in who)
                        {
                            string n = Plain(Str(Obj(w), "name"));
                            if (n.Length > 0 && (" " + artist + " ").Contains(" " + n + " ")) same = true;
                        }
                    if (same) hits.Add(new Hit { Id = id, Duration = Num(d, "durationMs") / 1000 });
                }
            lock (matches)
            {
                if (matches.Count > 500) { matches.Clear(); asked.Clear(); missed.Clear(); }
                matches[key] = hits;
                missed.Remove(key);
            }
        }
        catch (Exception e)
        {
            Report("Музыка: " + e.Message);
            lock (matches)
            {
                int n;
                missed.TryGetValue(key, out n);
                missed[key] = n + 1;
                asked[key] = DateTime.UtcNow.AddSeconds(Math.Min(30, 2 << Math.Min(n, 4)));   // 2, 4, 8… до 30 секунд
            }
        }
    }

    // без регистра, знаков препинания и разницы между «е» и «ё»
    static string Plain(string s)
    {
        return Regex.Replace((s ?? "").ToLowerInvariant().Replace('ё', 'е'), @"[^\p{L}\p{N}]+", " ").Trim();
    }

    // дописать в снимок плеера номер трека и отметки из библиотеки
    public static void Mark(Snapshot s, string id)
    {
        s.Id = id; s.CanRate = true;
        lock (sync)
        {
            s.Liked = likes != null && likes.Contains(id);
            s.Disliked = dislikes != null && dislikes.Contains(id);
        }
        RefreshLibrary();   // не чаще раза в минуту: так видны и лайки, поставленные в самом браузере
    }

    // открыть в браузере — только Яндекс Музыку и страницы «поделиться» мессенджеров
    public static bool Open(string url)
    {
        if (url == null || !Regex.IsMatch(url, "^https://(music\\.yandex\\.ru|t\\.me|vk\\.com|wa\\.me)/")) return false;
        try { Process.Start(url); return true; } catch (Exception e) { Report("не открылась ссылка: " + e.Message); return false; }
    }

    public static void Log(string line) { Report(line); }

    // station.txt рядом с exe: как идёт подключение (без токенов) — для диагностики
    static string lastReport;
    static readonly object reportLock = new object();
    static void Report(string line)
    {
        lock (reportLock)
        {
            if (line == lastReport) return;
            lastReport = line;
            try
            {
                string path = Path.Combine(Dir, "station.txt");
                if (File.Exists(path) && new FileInfo(path).Length > 200000) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + line + "\r\n");
            }
            catch { }
        }
    }
}

// поиск колонок в домашней сети по mDNS (служба _yandexio._tcp)
static class Mdns
{
    public class Found { public string DeviceId, Platform, Host, From; public int Port; }

    public static List<Found> Browse(string service, int ms)
    {
        Dictionary<string, Found> inst = new Dictionary<string, Found>();
        Dictionary<string, string> targets = new Dictionary<string, string>(), ips = new Dictionary<string, string>();
        List<Socket> socks = Open();
        try
        {
            if (socks.Count == 0) return new List<Found>();
            SendAll(socks, Query(service, 12));
            Collect(socks, ms, service, inst, targets, ips);
            bool asked = false;
            foreach (KeyValuePair<string, Found> kv in inst)
            {
                string host;
                if (kv.Value.DeviceId == null || kv.Value.Port == 0) { SendAll(socks, Query(kv.Key, 255)); asked = true; }
                else if (targets.TryGetValue(kv.Key, out host) && !ips.ContainsKey(host)) { SendAll(socks, Query(host, 1)); asked = true; }
            }
            if (asked) Collect(socks, 1200, service, inst, targets, ips);
        }
        finally { foreach (Socket s in socks) s.Close(); }
        List<Found> res = new List<Found>();
        foreach (KeyValuePair<string, Found> kv in inst)
        {
            Found f = kv.Value;
            if (f.DeviceId == null || f.Port == 0) continue;
            string host;
            if (targets.TryGetValue(kv.Key, out host) && ips.ContainsKey(host)) f.Host = ips[host];
            if (f.Host == null) f.Host = f.From;
            if (f.Host != null) res.Add(f);
        }
        return res;
    }

    static List<Socket> Open()
    {
        List<Socket> list = new List<Socket>();
        List<IPAddress> local = new List<IPAddress>();
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || !ni.SupportsMulticast) continue;
            foreach (UnicastIPAddressInformation a in ni.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                byte[] ab = a.Address.GetAddressBytes();
                if (ab[0] == 169 && ab[1] == 254) continue;
                local.Add(a.Address);
                try
                {
                    Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    s.Bind(new IPEndPoint(a.Address, 0));
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                    s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, BitConverter.ToInt32(ab, 0));
                    list.Add(s);
                }
                catch { }
            }
        }
        try
        {
            Socket m = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            m.ExclusiveAddressUse = false;
            m.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            m.Bind(new IPEndPoint(IPAddress.Any, 5353));
            foreach (IPAddress a in local)
                try { m.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(IPAddress.Parse("224.0.0.251"), a)); } catch { }
            list.Add(m);
        }
        catch { }
        return list;
    }

    static void SendAll(List<Socket> socks, byte[] q)
    {
        IPEndPoint group = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
        foreach (Socket s in socks)
        {
            if (((IPEndPoint)s.LocalEndPoint).Port == 5353) continue;
            try { s.SendTo(q, group); } catch { }
        }
    }

    static byte[] Query(string name, int type)
    {
        MemoryStream ms = new MemoryStream();
        ms.Write(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, 0, 12);
        foreach (string label in name.Split('.'))
        {
            byte[] b = Encoding.UTF8.GetBytes(label);
            ms.WriteByte((byte)b.Length);
            ms.Write(b, 0, b.Length);
        }
        ms.WriteByte(0);
        ms.WriteByte((byte)(type >> 8)); ms.WriteByte((byte)type);
        ms.WriteByte(0x80); ms.WriteByte(1);   // класс IN, «ответьте мне напрямую»
        return ms.ToArray();
    }

    static void Collect(List<Socket> socks, int ms, string service, Dictionary<string, Found> inst,
                        Dictionary<string, string> targets, Dictionary<string, string> ips)
    {
        DateTime until = DateTime.UtcNow.AddMilliseconds(ms);
        byte[] buf = new byte[9000];
        while (DateTime.UtcNow < until)
        {
            List<Socket> ready = new List<Socket>(socks);
            Socket.Select(ready, null, null, 100000);
            foreach (Socket s in ready)
            {
                EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                int n;
                try { n = s.ReceiveFrom(buf, ref ep); } catch { continue; }
                try { Parse(buf, n, ((IPEndPoint)ep).Address.ToString(), "." + service.ToLowerInvariant(), inst, targets, ips); } catch { }
            }
        }
    }

    static Found Item(Dictionary<string, Found> d, string k)
    {
        Found f;
        if (!d.TryGetValue(k, out f)) { f = new Found(); d[k] = f; }
        return f;
    }

    static void Parse(byte[] b, int n, string from, string suffix, Dictionary<string, Found> inst,
                      Dictionary<string, string> targets, Dictionary<string, string> ips)
    {
        if (n < 12) return;
        int qd = (b[4] << 8) | b[5];
        int total = ((b[6] << 8) | b[7]) + ((b[8] << 8) | b[9]) + ((b[10] << 8) | b[11]);
        int pos = 12;
        for (int i = 0; i < qd; i++) { Name(b, n, ref pos); pos += 4; }
        for (int i = 0; i < total && pos < n; i++)
        {
            string key = Name(b, n, ref pos).ToLowerInvariant();
            if (pos + 10 > n) return;
            int type = (b[pos] << 8) | b[pos + 1];
            int len = (b[pos + 8] << 8) | b[pos + 9];
            pos += 10;
            int end = pos + len;
            if (end > n) return;
            int p = pos;
            if (type == 12 && ("." + key) == suffix) Item(inst, Name(b, n, ref p).ToLowerInvariant());
            else if (type == 33 && key.EndsWith(suffix) && len >= 7)
            {
                Found f = Item(inst, key);
                f.Port = (b[pos + 4] << 8) | b[pos + 5];
                f.From = from;
                p = pos + 6;
                targets[key] = Name(b, n, ref p).ToLowerInvariant();
            }
            else if (type == 16 && key.EndsWith(suffix))
            {
                Found f = Item(inst, key);
                f.From = from;
                while (p < end)
                {
                    int l = b[p++];
                    if (p + l > end) break;
                    string kv = Encoding.UTF8.GetString(b, p, l);
                    p += l;
                    int eq = kv.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = kv.Substring(0, eq), v = kv.Substring(eq + 1);
                    if (k == "deviceId") f.DeviceId = v;
                    else if (k == "platform") f.Platform = v;
                }
            }
            else if (type == 1 && len == 4) ips[key] = b[pos] + "." + b[pos + 1] + "." + b[pos + 2] + "." + b[pos + 3];
            pos = end;
        }
    }

    // имя из DNS-пакета (со сжатием ссылками)
    static string Name(byte[] b, int n, ref int pos)
    {
        StringBuilder sb = new StringBuilder();
        int p = pos, guard = 0;
        bool jumped = false;
        while (p < n && guard++ < 128)
        {
            int len = b[p];
            if (len == 0) { p++; break; }
            if ((len & 0xC0) == 0xC0)
            {
                if (p + 1 >= n) { p = n; break; }
                if (!jumped) pos = p + 2;
                jumped = true;
                p = ((len & 0x3F) << 8) | b[p + 1];
                continue;
            }
            p++;
            if (p + len > n) { p = n; break; }
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.UTF8.GetString(b, p, len));
            p += len;
        }
        if (!jumped) pos = p;
        return sb.ToString();
    }
}
