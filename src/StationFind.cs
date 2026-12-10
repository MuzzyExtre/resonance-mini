using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

/* Где колонка. Сначала — по адресу в домашней сети, который Яндекс сообщает вместе со списком колонок: отвечает
   сразу и там, где поиск по сети (mDNS) ничего не находит — мешают роутер, VPN или Wi-Fi. По этому адресу мог
   оказаться и чужой прибор, поэтому верим только колонке с тем самым сертификатом из аккаунта. */
static partial class Station
{
    static IList devices;                    // список меняется редко: не спрашиваем Яндекс при каждой попытке
    static DateTime devicesAt = DateTime.MinValue;
    static string devicesFor;                // чей это список
    static volatile string trustThumb;       // отпечаток сертификата; null — колонка найдена поиском по сети
    static volatile int fails;

    // Станцию выбрали или сменилась сеть — пробуем сейчас, а не когда закончится пауза
    public static void Nudge()
    {
        fails = 0;
        wake.Set();
    }

    static void WatchNetwork()
    {
        try { NetworkChange.NetworkAddressChanged += (s, e) => { lock (sync) if (phase == "connected") return; Nudge(); }; } catch { }
    }

    // пауза между попытками: пока Станция выбрана — короткая
    static int Pause()
    {
        return Math.Min(Sources.Choice == Sources.StationOnly ? 5000 : 30000, 2000 * fails);
    }

    static IList Devices()
    {
        string who;
        lock (sync) who = xToken;
        bool mine = devices != null && devicesFor == who;
        if (mine && (DateTime.UtcNow - devicesAt).TotalMinutes < 10) return devices;
        try
        {
            IList fresh = Get(Api("https://quasar.yandex.net/glagol/device_list"), "devices") as IList;
            devices = fresh; devicesFor = who; devicesAt = DateTime.UtcNow;
            return fresh;
        }
        catch (AuthException) { throw; }
        catch { if (mine) return devices; throw; }   // Яндекс не ответил — колонка от этого не переехала
    }

    // колонка, которая отвечает по своему адресу; where == null — никакая
    static Dictionary<string, object> Direct(IList devs, out Mdns.Found where)
    {
        List<Dictionary<string, object>> order = new List<Dictionary<string, object>>();
        foreach (object o in devs)
        {
            Dictionary<string, object> d = Obj(o);
            if (d == null) continue;
            if (Str(d, "id") == savedDevice) order.Insert(0, d); else order.Add(d);
        }
        foreach (Dictionary<string, object> d in order)
        {
            Dictionary<string, object> net = Obj(Get(d, "networkInfo"));
            string thumb = Thumb(Str(Obj(Get(Obj(Get(d, "glagol")), "security")), "server_certificate"));
            IList ips = Get(net, "ip_addresses") as IList;
            int port = (int)Num(net, "external_port");
            if (thumb == null || ips == null || port <= 0 || port > 65535) continue;
            foreach (object ip in ips)
            {
                string host = ip as string;
                if (!IsHome(host) || !Answers(host, port, thumb)) continue;
                where = new Mdns.Found { DeviceId = Str(d, "id"), Platform = Str(d, "platform"), Host = host, Port = port };
                trustThumb = thumb;
                return d;
            }
        }
        where = null;
        trustThumb = null;
        return null;
    }

    static string Thumb(string pem)
    {
        if (pem.Length == 0) return null;
        try { return new X509Certificate2(Encoding.ASCII.GetBytes(pem)).Thumbprint; } catch { return null; }
    }

    static bool SameCert(X509Certificate cert, string thumb)
    {
        return cert != null && string.Equals(new X509Certificate2(cert).Thumbprint, thumb, StringComparison.OrdinalIgnoreCase);
    }

    // только адреса домашней сети: наружу не стучимся
    internal static bool IsHome(string host)
    {
        IPAddress a;
        if (host == null || !IPAddress.TryParse(host, out a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = a.GetAddressBytes();
        return b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] >= 16 && b[1] <= 31;
    }

    static bool Answers(string host, int port, string thumb)
    {
        TcpClient c = new TcpClient();
        try
        {
            IAsyncResult r = c.BeginConnect(host, port, null, null);
            if (!r.AsyncWaitHandle.WaitOne(1500)) return false;
            c.EndConnect(r);
            c.ReceiveTimeout = c.SendTimeout = 3000;
            using (SslStream s = new SslStream(c.GetStream(), false, (o, cert, chain, errors) => SameCert(cert, thumb)))
                s.AuthenticateAsClient(host, null, SslProtocols.Tls12, false);
            return true;
        }
        catch { return false; }
        finally { c.Close(); }
    }
}
