// Другие устройства Resonance в локальной сети: телефоны с приложением и плееры на других компьютерах.
// Поиск — по их UDP-маякам, управление — по HTTP. Код не нужен; если устройство само его требует (приложение
// на телефоне до перехода на сеть без кодов), его спросят один раз и запомнят. Протокол — в Lan.cs (сервер этого плеера)
// и android/app/src/main/java/com/resonance/player/net
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

sealed class Peer
{
    public string Id = "", Name = "", Kind = "", Host = "";
    public int Port;
    public DateTime Seen;
    public string Title { get { return Name.Length > 0 ? Name : Kind == "phone" ? "Телефон" : "Компьютер"; } }
}

// что играет на устройстве: время в секундах, Position — на момент ответа (At)
sealed class PeerState
{
    public string Name = "", Kind = "", TrackId = "", Title = "", Artist = "", Cover = "";
    public bool HasTrack, Playing, Stream;
    public List<Song> Queue;
    public double Duration, Position, Volume;
    public DateTime At;
}

sealed class WrongCode : IOException { public WrongCode() : base("Неверный код устройства") { } }

// запросы к другому устройству; блокирующие — не из потока окна
static class LanClient
{
    sealed class Refused : IOException { public Refused() : base("Устройство не смогло") { } }

    public static Dictionary<string, object> Get(Peer p, string code, string path)
    {
        return Json(Request(p, code, "GET", path, null, 8 << 20)) as Dictionary<string, object>;
    }

    static List<Song> QueueOf(Dictionary<string, object> state)
    {
        object value;
        if (!state.TryGetValue("queue", out value) || !(value is System.Collections.IList)) return null;
        var songs = new List<Song>();
        foreach (object o in (System.Collections.IList)value)
        {
            var row = o as Dictionary<string, object>;
            if (row == null) continue;
            string key = Str(row, "id");
            if (!Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{1,64}\z")) continue;
            songs.Add(new Song { QueueToken = key, Id = "queue-" + key, Title = Str(row, "title"),
                Artist = Str(row, "artist"), Duration = Num(row, "duration") });
            if (songs.Count >= 50) break;
        }
        return songs;
    }

    public static PeerState State(Peer p, string code)
    {
        var d = Json(Request(p, code, "GET", "/state", null, 1 << 20)) as Dictionary<string, object>;
        if (d == null) throw new IOException("Непонятный ответ устройства");
        string cover = Str(d, "cover");
        return new PeerState
        {
            Queue = QueueOf(d), Name = Str(d, "name"), Kind = Str(d, "kind"), HasTrack = Flag(d, "hasTrack"), Playing = Flag(d, "playing"),
            TrackId = Regex.IsMatch(Str(d, "trackId"), @"\A[A-Za-z0-9_-]{1,64}\z") ? Str(d, "trackId") : "",
            Title = Str(d, "title"), Artist = Str(d, "artist"), Duration = Num(d, "duration"), Position = Num(d, "position"),
            Volume = Math.Max(0, Math.Min(1, Num(d, "volume"))), Stream = Flag(d, "stream"),
            Cover = cover.Length <= 500 && Regex.IsMatch(cover, @"\Ahttps?://[^\s]+\z") ? cover : "",
            At = DateTime.UtcNow
        };
    }

    // false — устройство не смогло выполнить команду (409)
    public static bool Send(Peer p, string code, Dictionary<string, object> command)
    {
        try { Request(p, code, "POST", "/command", new JavaScriptSerializer().Serialize(command), 64 << 10); return true; }
        catch (Refused) { return false; }
    }

    public static Dictionary<string, object> Command(string cmd, double value = 0, string id = "")
    {
        var c = new Dictionary<string, object>();
        c["cmd"] = cmd; c["value"] = value; c["id"] = id; c["port"] = 0; c["ticket"] = ""; c["title"] = ""; c["artist"] = "";
        return c;
    }

    public static byte[] Art(Peer p, string code, string trackId) { return Request(p, code, "GET", "/art/" + trackId, null, 8 << 20); }

    /* свой маленький HTTP: подключение не дольше 2,5 с, ответ не дольше 5 с, без прокси Windows — адрес в своей сети */
    static byte[] Request(Peer p, string code, string method, string path, string body, int max)
    {
        IPAddress ip;
        if (!IPAddress.TryParse(p.Host, out ip) || !LanServer.Private(ip) || p.Port < 1 || p.Port > 65535) throw new IOException("Устройство не в домашней сети");
        using (TcpClient c = new TcpClient(ip.AddressFamily))
        {
            IAsyncResult wait = c.BeginConnect(ip, p.Port, null, null);
            if (!wait.AsyncWaitHandle.WaitOne(2500)) throw new IOException("Устройство не отвечает");
            c.EndConnect(wait);
            c.ReceiveTimeout = c.SendTimeout = 5000;
            NetworkStream net = c.GetStream();
            byte[] data = body == null ? new byte[0] : Encoding.UTF8.GetBytes(body);
            string head = method + " " + path + " HTTP/1.1\r\nHost: " + p.Host + ":" + p.Port + "\r\n" + (string.IsNullOrEmpty(code) ? "" : "X-Code: " + code + "\r\n") + "Connection: close\r\n" +
                (body != null ? "Content-Type: application/json; charset=utf-8\r\nContent-Length: " + data.Length + "\r\n" : "") + "\r\n";
            /* запрос — одним куском: устройство, которому он не понравился, отвечает, не дочитав тело, и сразу
               закрывает соединение. Тогда записать остаток или дочитать до конца уже не выйдет, а ответ — есть */
            byte[] h = Encoding.ASCII.GetBytes(head), whole = new byte[h.Length + data.Length];
            Buffer.BlockCopy(h, 0, whole, 0, h.Length);
            Buffer.BlockCopy(data, 0, whole, h.Length, data.Length);
            try { net.Write(whole, 0, whole.Length); } catch (IOException) { }
            MemoryStream all = new MemoryStream();
            byte[] buf = new byte[16 * 1024];
            try
            {
                int n;
                while ((n = net.Read(buf, 0, buf.Length)) > 0)
                {
                    all.Write(buf, 0, n);
                    if (all.Length > max + 8192) throw new IOException("Слишком большой ответ");
                }
            }
            catch (IOException) { if (all.Length == 0) throw; }
            return Body(all.ToArray());
        }
    }

    static byte[] Body(byte[] raw)
    {
        int end = -1;
        for (int i = 0; i + 3 < raw.Length && i < 8192; i++)
            if (raw[i] == '\r' && raw[i + 1] == '\n' && raw[i + 2] == '\r' && raw[i + 3] == '\n') { end = i; break; }
        if (end < 0) throw new IOException("Непонятный ответ устройства");
        string[] lines = Encoding.ASCII.GetString(raw, 0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
        string[] first = lines[0].Split(' ');
        int status;
        if (first.Length < 2 || !int.TryParse(first[1], out status)) throw new IOException("Непонятный ответ устройства");
        if (status == 401) throw new WrongCode();
        if (status == 409) throw new Refused();
        if (status == 429) throw new IOException("Слишком много неверных кодов — подождите 5 минут");
        if (status != 200 && status != 206) throw new IOException("Ответ устройства: " + status);
        byte[] body = new byte[raw.Length - end - 4];
        Buffer.BlockCopy(raw, end + 4, body, 0, body.Length);
        foreach (string l in lines)
            if (l.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) && l.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0) return Unchunk(body);
        return body;
    }

    static byte[] Unchunk(byte[] b)
    {
        MemoryStream o = new MemoryStream();
        int at = 0;
        while (at < b.Length)
        {
            int eol = at;
            while (eol + 1 < b.Length && !(b[eol] == '\r' && b[eol + 1] == '\n')) eol++;
            string size = Encoding.ASCII.GetString(b, at, eol - at).Split(';')[0].Trim();
            int n;
            if (!int.TryParse(size, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out n) || n <= 0) break;
            at = eol + 2;
            if (at + n > b.Length) break;
            o.Write(b, at, n);
            at += n + 2;
        }
        return o.ToArray();
    }

    static object Json(byte[] body)
    {
        try { return new JavaScriptSerializer { MaxJsonLength = 8 << 20 }.DeserializeObject(Encoding.UTF8.GetString(body)); }
        catch (ArgumentException) { throw new IOException("Непонятный ответ устройства"); }
        catch (InvalidOperationException) { throw new IOException("Непонятный ответ устройства"); }
    }

    static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? (v as string ?? "") : ""; }
    static bool Flag(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is bool && (bool)v; }
    static double Num(Dictionary<string, object> d, string k)
    {
        object v;
        if (!d.TryGetValue(k, out v) || !(v is int || v is long || v is decimal || v is double)) return 0;
        double n = Convert.ToDouble(v, CultureInfo.InvariantCulture);
        return double.IsNaN(n) || double.IsInfinity(n) ? 0 : n;
    }
}

/* Найденные устройства и то, которым сейчас управляем. Список и коды живут в потоке окна (Library.Peers),
   опрос выбранного устройства — в своём потоке */
static class Devices
{
    public const string Prefix = "lan:";
    public const string NeedCode = "код";             // ответ Send: устройство просит код
    static readonly object sync = new object();
    static readonly Dictionary<string, Peer> found = new Dictionary<string, Peer>();
    static UdpClient listener;

    public static event Action<string, bool> Lost;      // id и «просит код» (иначе — пропала связь); из фонового потока
    public static event Action<string> Failed;          // команду не выполнили — текст для пользователя

    // ---------- поиск: слушаем маяки, пока открыто окно ----------
    public static void Listen(bool on)
    {
        lock (sync)
        {
            if (!on) { if (listener != null) listener.Close(); listener = null; found.Clear(); return; }
            if (listener != null) return;
            try
            {
                UdpClient u = new UdpClient();
                u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                u.EnableBroadcast = true;
                u.Client.Bind(new IPEndPoint(IPAddress.Any, LanServer.BeaconPort));
                listener = u;
                new Thread(() => Hear(u)) { IsBackground = true, Name = "поиск устройств" }.Start();
            }
            catch (SocketException e) { Station.Log("плеер: поиск устройств — " + e.Message); }
        }
    }

    static void Hear(UdpClient u)
    {
        var json = new JavaScriptSerializer();
        while (true)
        {
            IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
            byte[] data;
            try { data = u.Receive(ref from); }
            catch (SocketException) { lock (sync) if (listener != u) return; Thread.Sleep(50); continue; }
            catch (ObjectDisposedException) { return; }
            if (!LanServer.Private(from.Address) || data.Length > 1024) continue;
            Dictionary<string, object> d;
            try { d = json.DeserializeObject(Encoding.UTF8.GetString(data)) as Dictionary<string, object>; }
            catch (ArgumentException) { continue; }
            catch (InvalidOperationException) { continue; }
            if (d == null) continue;
            object app, id, name, kind, port;
            if (!d.TryGetValue("app", out app) || (app as string) != "resonance" || !d.TryGetValue("id", out id) || !(id is string) || !d.TryGetValue("port", out port) || !(port is int)) continue;
            string pid = (string)id;
            int p = (int)port;
            if (pid.Length == 0 || pid.Length > 64 || pid == Library.NetId || p < 1 || p > 65535) continue;
            d.TryGetValue("name", out name); d.TryGetValue("kind", out kind);
            Peer peer = new Peer { Id = pid, Name = Cut(name as string, 64), Kind = Cut(kind as string, 8), Host = from.Address.ToString(), Port = p, Seen = DateTime.UtcNow };
            lock (sync)
            {
                if (found.Count >= 32 && !found.ContainsKey(pid)) continue;
                found[pid] = peer;
            }
            Watch w = watch;
            if (w != null && w.Peer.Id == pid) { w.Peer.Host = peer.Host; w.Peer.Port = peer.Port; }   // устройство сменило адрес
        }
    }

    static string Cut(string s, int n) { s = s ?? ""; return s.Length > n ? s.Substring(0, n) : s; }

    // видны сейчас: маяк был не дольше 7 секунд назад
    public static List<Peer> Visible()
    {
        List<Peer> list = new List<Peer>();
        lock (sync)
            foreach (Peer p in found.Values)
                if ((DateTime.UtcNow - p.Seen).TotalSeconds <= 7) list.Add(p);
        list.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    // ---------- сохранённое: код, имя и последний адрес (в потоке окна) ----------
    static Dictionary<string, object> Saved(string id)
    {
        object v;
        return Library.Peers.TryGetValue(id, out v) ? v as Dictionary<string, object> : null;
    }

    public static string Code(string id)
    {
        Dictionary<string, object> s = Saved(id);
        object c;
        return s != null && s.TryGetValue("code", out c) && c is string && Regex.IsMatch((string)c, @"\A[0-9]{6}\z") ? (string)c : null;
    }

    public static void Remember(Peer p, string code)
    {
        var s = new Dictionary<string, object>();
        s["code"] = code; s["name"] = p.Name; s["kind"] = p.Kind; s["host"] = p.Host; s["port"] = p.Port;
        Library.Peers[p.Id] = s;
        Library.Save();
    }

    public static void ForgetCode(string id)
    {
        Dictionary<string, object> s = Saved(id);
        if (s == null) return;
        s.Remove("code");
        Library.Save();
    }

    // видимое устройство, а нет — каким его запомнили
    public static Peer Find(string id)
    {
        lock (sync) { Peer p; if (found.TryGetValue(id, out p)) return new Peer { Id = p.Id, Name = p.Name, Kind = p.Kind, Host = p.Host, Port = p.Port, Seen = p.Seen }; }
        Dictionary<string, object> s = Saved(id);
        if (s == null) return null;
        object name, kind, host, port;
        s.TryGetValue("name", out name); s.TryGetValue("kind", out kind); s.TryGetValue("host", out host); s.TryGetValue("port", out port);
        return new Peer { Id = id, Name = name as string ?? "", Kind = kind as string ?? "", Host = host as string ?? "", Port = port is int ? (int)port : 0 };
    }

    // ---------- выбранное устройство: опрос раз в секунду и команды ----------
    sealed class Watch
    {
        public Peer Peer;
        public string Code;
        public PeerState State;
        public volatile bool Stop;
        public readonly AutoResetEvent Nudge = new AutoResetEvent(false);
    }
    static volatile Watch watch;

    public static string Watched { get { Watch w = watch; return w != null ? w.Peer.Id : null; } }

    public static void Use(Peer p, string code)
    {
        Watch old = watch;
        if (old != null && old.Peer.Id == p.Id && old.Code == code) return;
        Drop();
        Watch w = new Watch { Peer = p, Code = code };
        watch = w;
        new Thread(() => Poll(w)) { IsBackground = true, Name = "устройство" }.Start();
    }

    public static void Drop()
    {
        Watch w = watch;
        watch = null;
        if (w != null) { w.Stop = true; w.Nudge.Set(); }
    }

    static void Poll(Watch w)
    {
        int fails = 0;
        while (!w.Stop)
        {
            try
            {
                PeerState s = LanClient.State(w.Peer, w.Code);
                lock (sync) if (!w.Stop) w.State = s;
                fails = 0;
            }
            catch (WrongCode)
            {
                if (!w.Stop && watch == w) { Drop(); Raise(w.Peer.Id, true); }
                return;
            }
            catch (Exception)
            {
                /* несколько секунд без связи — для Wi-Fi обычно, долго — устройство ушло */
                if (++fails >= 8 && !w.Stop && watch == w) { Drop(); Raise(w.Peer.Id, false); return; }
            }
            w.Nudge.WaitOne(1000);
        }
    }

    static void Raise(string id, bool code) { Action<string, bool> l = Lost; if (l != null) l(id, code); }

    // снимок для окна; null — это устройство не выбрано
    public static List<Song> QueueFor(string id)
    {
        lock (sync)
        {
            Watch w = watch;
            return w != null && w.Peer.Id == id && w.State != null ? w.State.Queue : null;
        }
    }

    public static Snapshot Snap(string source)
    {
        Watch w = watch;
        if (w == null || source != Prefix + w.Peer.Id) return null;
        PeerState s;
        lock (sync) s = w.State;
        Snapshot snap = new Snapshot { Source = source, Phase = "connected", Name = w.Peer.Title, Volume = s != null ? s.Volume : -1 };
        if (s == null || !s.HasTrack) return snap;
        /* между опросами позицию досчитываем сами */
        double pos = s.Position + (s.Playing ? (DateTime.UtcNow - s.At).TotalSeconds : 0);
        if (s.Duration > 0) pos = Math.Min(pos, s.Duration);
        snap.HasTrack = true; snap.Playing = s.Playing; snap.Title = s.Title; snap.Artist = s.Artist;
        snap.Duration = s.Duration; snap.Progress = Math.Max(0, pos); snap.HasNext = snap.HasPrev = true;
        snap.Id = "lan:" + s.TrackId;
        snap.Cover = s.Cover.Length > 0 ? "lan:url:" + s.Cover : s.Stream && s.TrackId.Length > 0 ? "lan:art:" + w.Peer.Id + ":" + s.TrackId : "";
        return snap;
    }

    // команды окна: play | pause | playpause | next | prev | seek | volume; ожидаемое рисуем сразу
    public static void Command(string source, string c, double v)
    {
        Watch w = watch;
        if (w == null || source != Prefix + w.Peer.Id) return;
        lock (sync)
        {
            PeerState s = w.State;
            if (c == "playpause") c = s != null && s.Playing ? "pause" : "play";
            if (s != null)
            {
                PeerState f = Foresee(s, c, v);
                w.State = f;
            }
        }
        if (c != "play" && c != "pause" && c != "next" && c != "prev" && c != "seek" && c != "volume") return;
        bool ok;
        try { ok = LanClient.Send(w.Peer, w.Code, LanClient.Command(c, v)); }
        catch (Exception) { ok = false; }
        w.Nudge.Set();   // внеочередной опрос — узнать, как вышло на самом деле
        if (!ok) { Action<string> f = Failed; if (f != null) f(w.Peer.Title + " не смогло выполнить команду"); }
    }

    static PeerState Foresee(PeerState s, string c, double v)
    {
        double pos = s.Position + (s.Playing ? (DateTime.UtcNow - s.At).TotalSeconds : 0);
        PeerState f = new PeerState
        {
            Queue = s.Queue, Name = s.Name, Kind = s.Kind, TrackId = s.TrackId, Title = s.Title, Artist = s.Artist, Cover = s.Cover, HasTrack = s.HasTrack,
            Playing = s.Playing, Stream = s.Stream, Duration = s.Duration, Position = pos, Volume = s.Volume, At = DateTime.UtcNow
        };
        if (c == "play") f.Playing = true;
        else if (c == "pause") f.Playing = false;
        else if (c == "seek") f.Position = Math.Max(0, v);
        else if (c == "volume") f.Volume = Math.Max(0, Math.Min(1, v));
        return f;
    }

    // произвольная команда выбранному или другому устройству (включить трек, ссылку, волну); null — получилось
    public static string Send(Peer p, string code, Dictionary<string, object> command, string refused)
    {
        try
        {
            bool ok = LanClient.Send(p, code, command);
            Watch w = watch;
            if (w != null && w.Peer.Id == p.Id) w.Nudge.Set();
            return ok ? null : refused;
        }
        catch (WrongCode) { return NeedCode; }
        catch (Exception e) { return "Нет связи с " + p.Title + (e is IOException && e.Message.StartsWith("Слишком") ? ": " + e.Message : ""); }
    }

    // обложка: ссылка из интернета или /art устройства
    public static byte[] Picture(string key)
    {
        if (key.StartsWith("lan:url:", StringComparison.Ordinal)) return Download(key.Substring(8));
        Match m = Regex.Match(key, @"\Alan:art:([^:]{1,64}):([A-Za-z0-9_-]{1,64})\z");
        Watch w = watch;
        if (!m.Success || w == null || w.Peer.Id != m.Groups[1].Value) return null;
        return LanClient.Art(w.Peer, w.Code, m.Groups[2].Value);
    }

    static byte[] Download(string url)
    {
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
        r.Timeout = r.ReadWriteTimeout = 8000;
        r.AllowAutoRedirect = false;
        using (WebResponse resp = r.GetResponse())
        using (Stream s = resp.GetResponseStream())
        {
            MemoryStream o = new MemoryStream();
            byte[] b = new byte[32 * 1024];
            int n;
            while ((n = s.Read(b, 0, b.Length)) > 0) { o.Write(b, 0, n); if (o.Length > 8 << 20) return null; }
            return o.ToArray();
        }
    }
}
