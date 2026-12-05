// «Моя волна» и «Мне нравится» одним нажатием: на Станции или в приложении «Яндекс Музыка» на компьютере
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

static class Quick
{
    public const string Wave = "wave", Liked = "liked";
    public const string PersonalWave = "user:onyourwave";
    const int LikedPlaylist = 3;   // под этим номером у каждого аккаунта Яндекс Музыки лежит «Мне нравится»

    public static string Name(string what) { return what == Wave ? "Моя волна" : "Мне нравится"; }

    /* приложение «Яндекс Музыка.exe». Ссылку передаём прямо ему: на yandexmusic:// подписано и старое
       приложение из Microsoft Store, и Windows может отдать ссылку именно ему */
    public static string App
    {
        get
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\YandexMusic\Яндекс Музыка.exe");
            return File.Exists(exe) ? exe : null;
        }
    }

    /* адрес без «yandexmusic://» и «https://music.yandex.ru/». «Мою волну» приложение запускает само,
       «Мне нравится» только открывает — своей команды «играть» для плейлиста у него нет */
    public static string Address(string what, string login)
    {
        if (what == Wave) return App != null ? "play-vibe" : "";
        return Regex.IsMatch(login ?? "", "^[A-Za-z0-9._@-]{1,80}$") ? "users/" + login + "/playlists/" + LikedPlaylist : "collection";
    }

    public static bool OpenHere(string what, string login)
    {
        try
        {
            string app = App, path = Address(what, login);
            if (app != null) Process.Start(app, "\"yandexmusic://" + path + "\"");
            else Process.Start("https://music.yandex.ru/" + path);
            Station.Log(Name(what) + ": открыто на компьютере");
            return true;
        }
        catch (Exception e) { Station.Log(Name(what) + ": " + e.Message); return false; }
    }

    public static string LikedId(string uid) { return uid + ":" + LikedPlaylist; }
}
