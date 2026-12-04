// Яндекс Музыка, общее для виджета и плеера: вход, список плейлистов, включение на колонке и на компьютере
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;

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
static partial class Ym
{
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
