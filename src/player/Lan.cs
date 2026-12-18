// Управление плеером из локальной сети (телефон с приложением Resonance, папка android).
// Поиск: раз в 2 с шлём UDP-маяк. Управление: небольшой HTTP-сервер без кода — отвечает только адресам домашней сети.
// Протокол общий с android/app/src/main/java/com/resonance/player/net. Выключено, пока не включат в настройках
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

// что плеер даёт по сети; вызывается из потоков сервера
interface ILanHost
{
    string State();                       // JSON состояния
    string Tracks(int offset, int limit);                      // JSON списка треков
    bool Command(Dictionary<string, object> command, IPAddress from);
    string MediaFile(string id);          // путь к файлу трека или null
    byte[] Art(string id);
}

sealed class LanServer
{
    public const int BeaconPort = 47800, DefaultPort = 47801;
    const int MaxHead = 8192, MaxBody = 65536;

    readonly ILanHost host;
    readonly string id, name;
    readonly SemaphoreSlim slots = new SemaphoreSlim(24);
    TcpListener listener;
    volatile bool running;

    public int Port { get; private set; }

    public LanServer(ILanHost host, string id, string name)
    {
        this.host = host; this.id = id; this.name = name;
    }

    // loopback — только для проверок: без маяка и без запроса брандмауэра
    public void Start(bool loopback)
    {
        IPAddress at = loopback ? IPAddress.Loopback : IPAddress.Any;
        try { listener = new TcpListener(at, DefaultPort); listener.Server.ExclusiveAddressUse = true; listener.Start(); }
        catch (SocketException) { listener = new TcpListener(at, 0); listener.Start(); }   // порт занят — любой свободный, он уйдёт в маяк
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        running = true;
        TcpListener mine = listener;
        new Thread(() => Accept(mine)) { IsBackground = true, Name = "сеть" }.Start();
        if (!loopback) new Thread(() => Beacon(mine)) { IsBackground = true, Name = "маяк" }.Start();
    }

    public void Stop()
    {
        running = false;
        if (listener != null) listener.Stop();
        listener = null;
    }

    /* билет для команды open: телефон, у которого доступ по коду, отдаёт по нему свой файл. Этому плееру
       билет не нужен — файлы он и так отдаёт своей сети, — но поле в команде должно быть заполнено */
    public static string Ticket()
    {
        byte[] b = new byte[16];
        using (System.Security.Cryptography.RandomNumberGenerator r = System.Security.Cryptography.RandomNumberGenerator.Create()) r.GetBytes(b);
        return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
    }

    void Accept(TcpListener mine)
    {
        while (running && listener == mine)
        {
            TcpClient client;
            try { client = mine.AcceptTcpClient(); }
            catch (SocketException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (InvalidOperationException) { break; }
            if (!Private(((IPEndPoint)client.Client.RemoteEndPoint).Address) || !slots.Wait(0)) { client.Close(); continue; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { using (client) Serve(client); }
                catch (Exception) { }   // оборванное соединение или кривой запрос — просто закрываем
                finally { slots.Release(); }
            });
        }
    }

    // отвечаем только устройствам из домашней сети
    public static bool Private(IPAddress a)
    {
        if (IPAddress.IsLoopback(a)) return true;
        byte[] b = a.GetAddressBytes();
        if (b.Length != 4) return false;
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    // свои адреса в сети — для маяка и чтобы показать в настройках
    public static List<UnicastIPAddressInformation> Addresses()
    {
        var list = new List<UnicastIPAddressInformation>();
        foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (UnicastIPAddressInformation u in n.GetIPProperties().UnicastAddresses)
                if (u.Address.AddressFamily == AddressFamily.InterNetwork && Private(u.Address)) list.Add(u);
        }
        return list;
    }

    void Beacon(TcpListener mine)
    {
        var d = new Dictionary<string, object>();
        d["app"] = "resonance"; d["v"] = 1; d["id"] = id; d["name"] = name; d["kind"] = "pc"; d["port"] = Port;
        byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(d));
        while (running && listener == mine)
        {
            try
            {
                foreach (UnicastIPAddressInformation u in Addresses())
                {
                    byte[] ip = u.Address.GetAddressBytes(), mask = u.IPv4Mask.GetAddressBytes();
                    for (int i = 0; i < 4; i++) ip[i] |= (byte)~mask[i];
                    /* из адреса каждой сети отдельно, иначе широковещание уйдёт только в одну */
                    try
                    {
                        using (UdpClient udp = new UdpClient(new IPEndPoint(u.Address, 0)))
                        {
                            udp.EnableBroadcast = true;
                            udp.Send(data, data.Length, new IPEndPoint(new IPAddress(ip), BeaconPort));
                        }
                    }
                    catch (SocketException) { }
                }
            }
            catch (NetworkInformationException) { }
            Thread.Sleep(2000);
        }
    }

    void Serve(TcpClient client)
    {
        client.ReceiveTimeout = client.SendTimeout = 10000;
        IPAddress from = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
        NetworkStream net = client.GetStream();

        StringBuilder head = new StringBuilder();
        while (head.Length < 4 || head.ToString(head.Length - 4, 4) != "\r\n\r\n")
        {
            int b = net.ReadByte();
            if (b < 0 || head.Length >= MaxHead) return;
            head.Append((char)b);
        }
        string[] lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return;
        string[] first = lines[0].Split(' ');
        if (first.Length != 3) return;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0) headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
        }
        string method = first[0], path = first[1], query = "";
        int q = path.IndexOf('?');
        if (q >= 0) { query = path.Substring(q + 1); path = path.Substring(0, q); }

        // запрос из веб-страницы (чужой сайт в браузере) не принимаем
        if (headers.ContainsKey("Origin")) { Reply(net, 403, "{}"); return; }

        Match file = Regex.Match(path, @"\A/(stream|art)/([A-Za-z0-9_-]{1,64})\z");

        if (method == "GET" && file.Success && file.Groups[1].Value == "stream")
        {
            string range;
            headers.TryGetValue("Range", out range);
            Send(net, host.MediaFile(file.Groups[2].Value), range);
        }
        else if (method == "GET" && file.Success)
        {
            byte[] art = host.Art(file.Groups[2].Value);
            if (art == null) { Reply(net, 404, "{}"); return; }
            Head(net, 200, "image/jpeg", art.Length, "");
            net.Write(art, 0, art.Length);
        }
        else if (method == "GET" && path == "/state") Reply(net, 200, host.State());
        else if (method == "GET" && path == "/library")
        {
            Match page = Regex.Match(query, @"(?:^|&)offset=([0-9]{1,7})(?:&|$)");
            int offset = page.Success ? int.Parse(page.Groups[1].Value) : 0;
            Reply(net, 200, host.Tracks(offset, page.Success ? 500 : 10000));
        }
        else if (method == "POST" && path == "/command") Command(net, headers, from);
        else Reply(net, 404, "{}");
    }

    void Command(NetworkStream net, Dictionary<string, string> headers, IPAddress from)
    {
        string text;
        int length;
        if (!headers.TryGetValue("Content-Length", out text) || !int.TryParse(text, out length) || length < 1 || length > MaxBody) { Reply(net, 400, "{}"); return; }
        byte[] body = new byte[length];
        for (int read = 0; read < length;)
        {
            int n = net.Read(body, read, length - read);
            if (n <= 0) return;
            read += n;
        }
        Dictionary<string, object> command = null;
        try { command = new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(body)) as Dictionary<string, object>; }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        if (command == null) { Reply(net, 400, "{}"); return; }
        Reply(net, host.Command(command, from) ? 200 : 409, "{}");
    }

    static void Send(NetworkStream net, string path, string range)
    {
        if (path == null || !File.Exists(path)) { Reply(net, 404, "{}"); return; }
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long length = f.Length, from = 0, to = length - 1;
            Match m = range == null ? Match.Empty : Regex.Match(range, @"\Abytes=([0-9]{0,15})-([0-9]{0,15})\z");
            if (m.Success)
            {
                string a = m.Groups[1].Value, b = m.Groups[2].Value;
                if (a.Length > 0) { from = long.Parse(a); if (b.Length > 0) to = Math.Min(long.Parse(b), to); }
                else if (b.Length > 0) from = Math.Max(0, length - long.Parse(b));
                if (from > to) { Head(net, 416, "text/plain", 0, "Content-Range: bytes */" + length + "\r\n"); return; }
            }
            long left = to - from + 1;
            Head(net, m.Success ? 206 : 200, Mime(path), left,
                "Accept-Ranges: bytes\r\n" + (m.Success ? "Content-Range: bytes " + from + "-" + to + "/" + length + "\r\n" : ""));
            f.Position = from;
            byte[] buffer = new byte[64 * 1024];
            while (left > 0)
            {
                int n = f.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                if (n <= 0) break;
                net.Write(buffer, 0, n);
                left -= n;
            }
        }
    }

    static string Mime(string path)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".mp3": return "audio/mpeg";
            case ".flac": return "audio/flac";
            case ".m4a": return "audio/mp4";
            case ".aac": return "audio/aac";
            case ".wav": return "audio/wav";
            case ".ogg": case ".opus": return "audio/ogg";
            case ".wma": return "audio/x-ms-wma";
            default: return "application/octet-stream";
        }
    }

    static void Head(NetworkStream net, int status, string type, long length, string extra)
    {
        byte[] b = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " R\r\nContent-Type: " + type + "\r\nContent-Length: " + length + "\r\n" + extra + "Connection: close\r\n\r\n");
        net.Write(b, 0, b.Length);
    }

    static void Reply(NetworkStream net, int status, string json)
    {
        byte[] b = Encoding.UTF8.GetBytes(json);
        Head(net, status, "application/json; charset=utf-8", b.Length, "");
        net.Write(b, 0, b.Length);
    }
}
