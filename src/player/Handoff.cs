// Обновление без остановки музыки: перед перезапуском плеер записывает, что играет (список, очередь, трек,
// место, волну), а новая версия берёт ровно отсюда же — и, если играло, играет дальше
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

static partial class Engine
{
    static string HandoffPath { get { return Path.Combine(Library.Home ?? Station.Dir, "player-handoff.json"); } }
    /* то же самое для обычного перезапуска: что играло в прошлый раз — трек Яндекса, волна, плейлист */
    static string LastPath { get { return Path.Combine(Library.Home ?? Station.Dir, "player-last.json"); } }

    // записать, что играет; false — нечего передавать
    public static bool SaveHandoff() { return SaveState(HandoffPath); }

    // новая версия: продолжить с того же места. Файл читается один раз и удаляется
    public static bool TakeHandoff() { return TakeState(HandoffPath, true); }

    static string lastKey = "";

    /* запомнить сеанс. По таймеру — только если сменился трек: весь список «Вся музыка» каждые полминуты
       не переписываем; при выходе — всегда, с точным местом */
    public static void SaveLast(bool always)
    {
        if (current == null) return;
        string key = current.Key + "|" + Context + "|" + wave;
        if (!always && key == lastKey) return;
        if (SaveState(LastPath)) lastKey = key;
    }

    // открыли плеер: тот же трек и то же место, на паузе. false — запоминать было нечего
    public static bool ResumeLast() { return current == null && TakeState(LastPath, false); }

    // где сейчас трек; пока его файл не открылся — то место, с которого его откроем
    static double Position { get { return startAt > 0 || player == null ? startAt : player.PlaybackSession.Position.TotalSeconds; } }

    static bool SaveState(string path)
    {
        if (current == null) return false;
        Dictionary<string, object> d = new Dictionary<string, object>();
        List<object> songs = new List<object>(), queue = new List<object>();
        foreach (Song s in context) songs.Add(Pack(s));
        foreach (Song s in upNext) queue.Add(Pack(s));
        d["songs"] = songs;
        d["queue"] = queue;
        d["order"] = order.ToArray();
        d["at"] = at;
        d["current"] = Pack(current);
        d["position"] = Math.Round(Position, 1);
        d["playing"] = wants;
        d["wave"] = wave;
        d["batch"] = waveBatch;
        d["context"] = Context;
        try { File.WriteAllText(path, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(d)); return true; }
        catch (Exception e) { Station.Log("плеер: не записалось, что играет — " + e.Message); return false; }
    }

    /* handoff — файл передачи при обновлении: читается один раз и удаляется, и что играло — играет дальше.
       Иначе это память о прошлом сеансе: остаётся на месте, а музыка ждёт на паузе */
    static bool TakeState(string path, bool handoff)
    {
        if (!File.Exists(path)) return false;
        try
        {
            Dictionary<string, object> d = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
            if (d == null) return false;
            List<Song> songs = Unpack(d["songs"] as IList), queue = Unpack(d["queue"] as IList);
            Song now = Unpack(new object[] { d["current"] })[0];
            List<int> ord = new List<int>();
            foreach (object o in (IList)d["order"]) { int i = Convert.ToInt32(o); if (i >= 0 && i < songs.Count) ord.Add(i); }
            context.Clear();
            context.AddRange(songs);
            order = ord.Count == songs.Count ? ord : Sequence(songs.Count);
            at = Math.Max(-1, Math.Min(order.Count - 1, Convert.ToInt32(d["at"])));
            upNext.Clear();
            upNext.AddRange(queue);
            string w = d["wave"] as string ?? "";
            wave = Station.IsWave(w) ? w : "";
            waveBatch = d["batch"] as string ?? "";
            Context = d["context"] as string ?? "";
            failures = 0;
            /* та же песня с того же места; играла — играет дальше */
            startAt = Math.Max(0, Convert.ToDouble(d["position"], CultureInfo.InvariantCulture));
            Start(now, false);
            if (handoff && d["playing"] is bool && (bool)d["playing"]) Toggle();
            return true;
        }
        catch (Exception e) { Station.Log("плеер: не продолжилось " + (handoff ? "после обновления" : "с прошлого раза") + " — " + e.Message); return false; }
        finally { if (handoff) try { File.Delete(path); } catch { } }
    }

    static List<int> Sequence(int n) { List<int> l = new List<int>(); for (int i = 0; i < n; i++) l.Add(i); return l; }

    static Dictionary<string, object> Pack(Song s)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["f"] = s.Location; d["id"] = s.Id; d["al"] = s.AlbumId; d["t"] = s.Title; d["a"] = s.Artist; d["b"] = s.Album;
        d["c"] = s.CoverUri; d["d"] = Math.Round(s.Duration, 1); d["ok"] = s.Available;
        return d;
    }

    static List<Song> Unpack(IList list)
    {
        List<Song> res = new List<Song>();
        if (list == null) return res;
        foreach (object o in list)
        {
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d == null) continue;
            res.Add(new Song
            {
                Location = d["f"] as string ?? "", Id = d["id"] as string ?? "", AlbumId = d["al"] as string ?? "",
                Title = d["t"] as string ?? "", Artist = d["a"] as string ?? "", Album = d["b"] as string ?? "",
                CoverUri = d["c"] as string ?? "", Duration = Convert.ToDouble(d["d"], CultureInfo.InvariantCulture),
                Available = !(d["ok"] is bool) || (bool)d["ok"]
            });
        }
        return res;
    }
}
