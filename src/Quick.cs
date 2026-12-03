// «Моя волна» и «Мне нравится» одним нажатием: на Станции или в приложении «Яндекс Музыка» на компьютере
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

static class Quick
{
    public const string Wave = "wave", Liked = "liked";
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

sealed partial class MiniWindow
{
    // пункты главной страницы меню: колонка подключена — сначала спрашиваем где, иначе сразу на компьютере
    void AddQuick(StackPanel items, Border box, Snapshot station)
    {
        foreach (string w in new[] { Quick.Wave, Quick.Liked })
        {
            string what = w;
            if (station.Phase == "connected") items.Children.Add(NavItem(Quick.Name(what), "", () => Fill(box, what)));
            else items.Children.Add(MenuItem("Включить: " + Quick.Name(what), null, () => PlayHereQuick(what, station.Account)));
        }
        items.Children.Add(Rule());
    }

    void AddWhere(StackPanel items, string what, Snapshot station)
    {
        string speaker = station.Name.Length > 0 ? station.Name : "Яндекс Станция";
        if (station.Phase == "connected") items.Children.Add(MenuItem("На колонке «" + speaker + "»", null, () => PlayOnSpeaker(what)));
        items.Children.Add(MenuItem(Quick.App != null ? "В приложении на компьютере" : "В браузере на компьютере", null, () => PlayHereQuick(what, station.Account)));
        if (what == Quick.Liked) items.Children.Add(Note("На компьютере откроется список — там нажмите «Слушать»"));
    }

    void PlayOnSpeaker(string what)
    {
        Task.Run(() =>
        {
            string error = Station.PlayQuick(what);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (error == null) Sources.FollowStation();
                Toast(error ?? "Включаю на Станции: " + Quick.Name(what), error == null);
            }));
        });
    }

    void PlayHereQuick(string what, string login)
    {
        Task.Run(() =>
        {
            bool ok = Quick.OpenHere(what, login);
            Dispatcher.BeginInvoke(new Action(() => Toast(!ok ? "Не получилось открыть Яндекс Музыку"
                : what == Quick.Wave && Quick.App != null ? "Включаю «Мою волну»" : "Открываю — нажмите там «Слушать»", ok)));
        });
    }
}
