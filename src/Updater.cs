// Обновление из релизов GitHub: узнаём последнюю версию, скачиваем ResonanceMini.exe, проверяем и
// подменяем им запущенный файл (работающий exe Windows разрешает переименовать). Скачанное ставится,
// только если адрес — из релизов этого репозитория, размер и SHA-256 совпадают с тем, что сообщает GitHub,
// а внутри файла та самая версия. Цифровой подписи у exe нет: доверие держится на аккаунте GitHub.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

sealed class Release
{
    public Version Version;
    public string Url, Sha256;
    public long Size;
}

static class Updater
{
    const string Latest = "https://api.github.com/repos/MuzzyExtre/resonance-mini/releases/latest";
    const string Downloads = "https://github.com/MuzzyExtre/resonance-mini/releases/download/";
    public static string Asset = "ResonanceMini.exe";   // какой файл релиза — эта программа
    const int MaxSize = 50 << 20;
    static int busy;
    public static readonly TimeSpan Retry = TimeSpan.FromMinutes(2);   // не ответила сеть — пробуем снова, а не через 6 часов

    const string Pages = "https://github.com/MuzzyExtre/resonance-mini/releases";

    // что изменилось: открыть в браузере все релизы или релиз одной версии. Описания живут на GitHub,
    // в программе их нет — вес не растёт
    public static void ShowChanges(Version version)
    {
        try { Process.Start(version == null ? Pages : Pages + "/tag/v" + version.ToString(3)); }
        catch (Exception e) { Station.Log("не открылась страница релизов: " + e.Message); }
    }

    public static Version Current { get { return Three(Assembly.GetExecutingAssembly().GetName().Version); } }
    static Version Three(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); }

    // более новый релиз; null — стоит последняя версия. Сеть не ответила — исключение
    public static Release Check()
    {
        Release r = Parse(Encoding.UTF8.GetString(Get(Latest, "application/vnd.github+json", 2 << 20)));
        if (r == null) throw new Exception("в последнем релизе нет подходящего файла");
        return r.Version > Current ? r : null;
    }

    // другая программа из того же релиза (плеер): скачать, проверить и положить в exe
    public static void Fetch(string asset, string exe)
    {
        Release r = Parse(Encoding.UTF8.GetString(Get(Latest, "application/vnd.github+json", 2 << 20)), asset);
        if (r == null) throw new Exception("в последнем релизе нет " + asset);
        byte[] data = Download(r);
        string fresh = exe + ".new";
        File.WriteAllBytes(fresh, data);
        try { CheckVersion(fresh, r.Version); File.Move(fresh, exe); }
        finally { try { if (File.Exists(fresh)) File.Delete(fresh); } catch { } }
    }

    /* программа рядом (плеер возле виджета): если её файл старее последнего релиза и она сейчас закрыта —
       ставим новую. Открытая обновится сама. Вернёт поставленную версию или null */
    public static Version Sibling(string asset, string exe, out bool running)
    {
        running = false;
        if (!File.Exists(exe)) return null;
        Release r = Parse(Encoding.UTF8.GetString(Get(Latest, "application/vnd.github+json", 2 << 20)), asset);
        if (r == null) return null;
        FileVersionInfo info = FileVersionInfo.GetVersionInfo(exe);
        if (new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) >= r.Version) return null;
        /* открытый плеер обновляется сам — его об этом просят (см. виджет) */
        if (Running(exe)) { running = true; return null; }
        byte[] data = Download(r);
        if (Running(exe)) { running = true; return null; }
        Replace(data, exe, r.Version);
        CleanUp(exe);
        return r.Version;
    }

    static bool Running(string exe)
    {
        string full = Path.GetFullPath(exe);
        foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            using (p)
            {
                try { if (string.Equals(Path.GetFullPath(p.MainModule.FileName), full, StringComparison.OrdinalIgnoreCase)) return true; }
                catch { return true; }   // не узнали, чей это процесс, — лучше не трогать
            }
        }
        return false;
    }

    static void CheckVersion(string file, Version expected)
    {
        FileVersionInfo info = FileVersionInfo.GetVersionInfo(file);
        if (new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) != expected)
            throw new Exception("в файле не та версия, что в релизе");
    }

    public static Release Parse(string json) { return Parse(json, Asset); }

    // описание релиза из ответа GitHub; null — черновик, пробный или без проверяемого exe
    public static Release Parse(string json, string asset)
    {
        Dictionary<string, object> d = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
        if (d == null || Value(d, "draft") == "True" || Value(d, "prerelease") == "True") return null;
        Match tag = Regex.Match(Value(d, "tag_name"), @"^v?(\d{1,5})\.(\d{1,5})(?:\.(\d{1,5}))?$");
        object assets;
        if (!tag.Success || !d.TryGetValue("assets", out assets) || !(assets is IList)) return null;
        foreach (object o in (IList)assets)
        {
            Dictionary<string, object> a = o as Dictionary<string, object>;
            if (a == null || Value(a, "name") != asset) continue;
            string url = Value(a, "browser_download_url");
            Match digest = Regex.Match(Value(a, "digest"), "^sha256:([0-9a-fA-F]{64})$");
            long size;
            if (!url.StartsWith(Downloads, StringComparison.Ordinal) || url.Contains("..") || !digest.Success
                || !long.TryParse(Value(a, "size"), out size) || size <= 0 || size > MaxSize) return null;
            return new Release
            {
                Version = new Version(int.Parse(tag.Groups[1].Value), int.Parse(tag.Groups[2].Value),
                    tag.Groups[3].Success ? int.Parse(tag.Groups[3].Value) : 0),
                Url = url, Sha256 = digest.Groups[1].Value.ToLowerInvariant(), Size = size
            };
        }
        return null;
    }

    static string Value(Dictionary<string, object> d, string k)
    {
        object v;
        return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : "";
    }

    static byte[] Get(string url, string accept, int max)
    {
        HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "ResonanceMini/" + Current;
        r.Accept = accept;
        r.Timeout = 20000;
        r.ReadWriteTimeout = 20000;
        using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
        {
            if (resp.ResponseUri.Scheme != Uri.UriSchemeHttps) throw new Exception("небезопасный адрес");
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
    }

    // скачать и убедиться, что это ровно тот файл, что лежит в релизе
    public static byte[] Download(Release r)
    {
        byte[] b = Get(r.Url, "application/octet-stream", MaxSize);
        Verify(b, r);
        return b;
    }

    public static void Verify(byte[] b, Release r)
    {
        if (b.LongLength != r.Size) throw new Exception("файл скачался не полностью");
        using (SHA256 sha = SHA256.Create())
            if (BitConverter.ToString(sha.ComputeHash(b)).Replace("-", "").ToLowerInvariant() != r.Sha256)
                throw new Exception("контрольная сумма не совпала");
        if (b.Length < 2 || b[0] != 'M' || b[1] != 'Z') throw new Exception("это не программа");
    }

    /* новый файл встаёт на место запущенного, прежний остаётся рядом как .old до следующего запуска.
       Не получилось — всё возвращается как было */
    public static void Replace(byte[] data, string exe, Version expected)
    {
        string fresh = exe + ".new", old = exe + ".old";
        File.WriteAllBytes(fresh, data);
        try
        {
            CheckVersion(fresh, expected);
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try { File.Move(fresh, exe); }
            catch { File.Move(old, exe); throw; }
        }
        finally { try { if (File.Exists(fresh)) File.Delete(fresh); } catch { } }
    }

    // вернуть прежний файл, если новый не запустился
    public static void Restore(string exe)
    {
        try
        {
            if (!File.Exists(exe + ".old")) return;
            File.Delete(exe);
            File.Move(exe + ".old", exe);
        }
        catch (Exception e) { Station.Log("обновление: не удалось вернуть прежний файл — " + e.Message); }
    }

    // остатки прошлого обновления; прежняя копия может ещё закрываться — пробуем несколько раз
    public static void CleanUp(string exe)
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    File.Delete(exe + ".old");
                    File.Delete(exe + ".new");
                    return;
                }
                catch { Thread.Sleep(1000); }
            }
        });
    }

    // одновременно идёт только одна проверка или установка
    public static bool TryBegin() { return Interlocked.Exchange(ref busy, 1) == 0; }
    public static void End() { busy = 0; }
}
