// Тексты песен с привязкой ко времени: свой .lrc рядом с музыкальным файлом, иначе открытая база LRCLIB (lrclib.net).
// Запрос уходит, только когда текст открыт, и только с названием, исполнителем и длительностью трека
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

sealed class LyricLine
{
    public double At;
    public string Text = "";
}

sealed class Lyrics
{
    public readonly List<LyricLine> Lines = new List<LyricLine>();   // по времени; пусто — текст без привязки
    public string Plain = "";
    public bool Instrumental;
    public bool Found { get { return Lines.Count > 0 || Plain.Length > 0 || Instrumental; } }

    // строка, что звучит в момент at; -1 — ещё до первой
    public int LineAt(double at)
    {
        int found = -1;
        for (int i = 0; i < Lines.Count; i++)
        {
            if (Lines[i].At > at) break;
            found = i;
        }
        return found;
    }
}

static class LyricsBook
{
    const string Api = "https://lrclib.net/api/";
    static readonly Dictionary<string, Lyrics> known = new Dictionary<string, Lyrics>();

    public static string Key(string artist, string title, double duration) { return ((artist ?? "") + "|" + (title ?? "") + "|" + Math.Round(duration)).ToLowerInvariant(); }

    // null — база не ответила (позже можно спросить снова); пустой — текста у песни нет
    public static Lyrics Find(string file, string artist, string title, double duration)
    {
        string key = Key(artist, title, duration);
        lock (known) { Lyrics l; if (known.TryGetValue(key, out l)) return l; }
        Lyrics res = FromFile(file) ?? Search(artist, title, duration);
        if (res == null) return null;
        lock (known)
        {
            if (known.Count > 300) known.Clear();
            known[key] = res;
        }
        return res;
    }

    static Lyrics FromFile(string file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        try
        {
            string lrc = Path.ChangeExtension(file, ".lrc");
            if (!File.Exists(lrc) || new FileInfo(lrc).Length > 1 << 20) return null;
            Lyrics l = Parse(File.ReadAllText(lrc));
            return l.Found ? l : null;
        }
        catch { return null; }
    }

    static Lyrics Search(string artist, string title, double duration)
    {
        string t = Clean(title), a = First(artist);
        if (t.Length == 0) return new Lyrics();
        IList hits = Ask("search?track_name=" + Uri.EscapeDataString(t) + (a.Length > 0 ? "&artist_name=" + Uri.EscapeDataString(a) : ""));
        if (hits == null) return null;
        Dictionary<string, object> best = Best(hits, duration);
        if (best == null && a.Length > 0)
        {
            /* в браузере исполнитель бывает названием канала — ищем по всей строке */
            hits = Ask("search?q=" + Uri.EscapeDataString(a + " " + t));
            if (hits == null) return null;
            best = Best(hits, duration);
        }
        Lyrics l = new Lyrics();
        if (best == null) return l;
        object v;
        if (best.TryGetValue("instrumental", out v) && v is bool && (bool)v) { l.Instrumental = true; return l; }
        string synced = Str(best, "syncedLyrics");
        if (synced.Length > 0)
        {
            Lyrics p = Parse(synced);
            if (p.Lines.Count > 0) return p;
        }
        l.Plain = Str(best, "plainLyrics").Trim();
        return l;
    }

    // ближе всего по длительности (не дальше четырёх секунд), с привязкой ко времени — лучше
    static Dictionary<string, object> Best(IList hits, double duration)
    {
        Dictionary<string, object> best = null;
        double bestScore = double.MaxValue;
        foreach (object o in hits)
        {
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d == null) continue;
            double dur = Num(d, "duration"), off = duration > 0 && dur > 0 ? Math.Abs(dur - duration) : 0;
            if (off > 4) continue;
            double score = off + (Str(d, "syncedLyrics").Length > 0 ? 0 : 10);
            if (score < bestScore) { best = d; bestScore = score; }
        }
        return best;
    }

    // «Песня (Official Video) [Remastered]» → «Песня»
    static string Clean(string title)
    {
        string t = Regex.Replace(title ?? "", @"\s*[\(\[][^\)\]]*[\)\]]", "").Trim();
        return t.Length > 0 ? t : (title ?? "").Trim();
    }

    // «Исполнитель, Другой feat. Третий» → «Исполнитель»
    static string First(string artist)
    {
        string a = Regex.Split(artist ?? "", @",|&| feat\.? | ft\.? ", RegexOptions.IgnoreCase)[0];
        return a.Trim();
    }

    static IList Ask(string path)
    {
        try
        {
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(Api + path);
            r.UserAgent = "ResonanceMini/" + Updater.Current + " (https://github.com/MuzzyExtre/resonance-mini)";
            r.Timeout = 10000;
            r.ReadWriteTimeout = 10000;
            using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                JavaScriptSerializer j = new JavaScriptSerializer { MaxJsonLength = 16 << 20 };
                return j.DeserializeObject(sr.ReadToEnd()) as IList ?? new ArrayList();
            }
        }
        catch (WebException e)
        {
            HttpWebResponse resp = e.Response as HttpWebResponse;
            if (resp != null && resp.StatusCode == HttpStatusCode.NotFound) return new ArrayList();
            Station.Log("тексты: " + e.Message);
            return null;
        }
        catch (Exception e) { Station.Log("тексты: " + e.Message); return null; }
    }

    // [мм:сс.хх] строка — можно несколько отметок на строке; [offset:±мс] сдвигает всё
    public static Lyrics Parse(string text)
    {
        Lyrics l = new Lyrics();
        double offset = 0;
        StringBuilder plain = new StringBuilder();
        foreach (string raw in (text ?? "").Replace("\r", "").Split('\n'))
        {
            string line = raw.Trim();
            Match off = Regex.Match(line, @"^\[offset:\s*([+-]?\d+)\s*\]$", RegexOptions.IgnoreCase);
            if (off.Success) { offset = int.Parse(off.Groups[1].Value, CultureInfo.InvariantCulture) / 1000.0; continue; }
            MatchCollection stamps = Regex.Matches(line, @"\[(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)\]");
            string words = Regex.Replace(line, @"\[[^\]]*\]", "").Trim();
            if (stamps.Count == 0)
            {
                if (!Regex.IsMatch(line, @"^\[[a-z]+:.*\]$", RegexOptions.IgnoreCase)) plain.AppendLine(line);   // теги [ar:…] не нужны
                continue;
            }
            foreach (Match m in stamps)
            {
                double at = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60
                    + double.Parse(m.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture);
                l.Lines.Add(new LyricLine { At = Math.Max(0, at - offset), Text = words });
            }
        }
        l.Lines.Sort((x, y) => x.At.CompareTo(y.At));
        if (l.Lines.Count == 0) l.Plain = plain.ToString().Trim();
        return l;
    }

    static string Str(Dictionary<string, object> d, string k)
    {
        object v;
        return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
    }

    static double Num(Dictionary<string, object> d, string k)
    {
        object v;
        try { return d.TryGetValue(k, out v) && v != null ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : 0; }
        catch { return 0; }
    }
}
