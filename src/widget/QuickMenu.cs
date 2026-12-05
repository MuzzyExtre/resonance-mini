// «Моя волна», «Мне нравится», плейлисты и ссылки из меню виджета: в плеере Resonance (если он стоит рядом),
// на Станции или в приложении «Яндекс Музыка» на компьютере
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

sealed partial class MiniWindow
{
    public string PlayerExe = "";                 // где лежит плеер; нет файла — плеера нет
    public Func<string, string> ToPlayer;         // команда плееру (из фонового потока)
    bool HasPlayer { get { return ToPlayer != null && PlayerExe.Length > 0 && File.Exists(PlayerExe); } }

    static List<YmList> playlists;
    static DateTime playlistsAt;
    static bool playlistsLoading;
    MusicLink pendingLink;                        // ссылка, для которой выбирают, где играть
    string lastPlace = "";                        // где включали в прошлый раз: player | station

    // название раздела меню для строки «‹ назад»
    string QuickPage(string page)
    {
        if (page == Quick.Wave || page == Quick.Liked) return Quick.Name(page);
        if (page == "playlists") return "Плейлисты";
        if (page == "link") return pendingLink != null ? "Ссылка: " + pendingLink.What : "Ссылка";
        if (page.StartsWith("pl:"))
        {
            if (playlists != null) foreach (YmList l in playlists) if (l.Kind == page.Substring(3)) return l.Title;
            return "Плейлист";
        }
        return null;
    }

    static string BackOf(string page) { return page.StartsWith("pl:") ? "playlists" : ""; }

    /* где можно включить: в плеере Resonance и на колонке. Приложение «Яндекс Музыка» — только если плеера
       рядом нет. Одно место — пункт меню включает сразу, несколько — сначала спрашиваем где */
    List<string> Places(Snapshot station)
    {
        List<string> res = new List<string>();
        if (HasPlayer && Sources.Linked(station)) res.Add("player");
        if (station.Phase == "connected") res.Add("station");
        if (!HasPlayer || res.Count == 0) res.Add("app");   // без входа в Яндекс плееру играть нечего — открываем приложение
        return res;
    }

    void AddQuick(StackPanel items, Border box, Snapshot station)
    {
        List<string> places = Places(station);
        foreach (string w in new[] { Quick.Wave, Quick.Liked })
        {
            string what = w;
            if (places.Count > 1) items.Children.Add(NavItem(Quick.Name(what), "", () => Fill(box, what)));
            else items.Children.Add(MenuItem("Включить: " + Quick.Name(what), null, () => PlayAt(places[0], what)));
        }
        if (Sources.Linked(station)) items.Children.Add(NavItem("Плейлисты", "", () => Fill(box, "playlists")));
        items.Children.Add(Rule());
    }

    // список плейлистов аккаунта; берём в фоне и помним 10 минут
    void AddPlaylists(StackPanel items, Border box)
    {
        if (playlists == null || (DateTime.UtcNow - playlistsAt).TotalMinutes > 10)
        {
            if (!playlistsLoading)
            {
                playlistsLoading = true;
                Task.Run(() =>
                {
                    List<YmList> got = null;
                    try { got = Station.YmLists(); } catch (Exception e) { Station.Log("виджет: плейлисты — " + e.Message); }
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        playlistsLoading = false;
                        if (got != null) { playlists = got; playlistsAt = DateTime.UtcNow; }
                        if (box.IsVisible && box.Tag as string == "playlists") Fill(box, "playlists");
                    }));
                });
            }
            if (playlists == null) { items.Children.Add(Note(playlistsLoading ? "Загружаю плейлисты…" : "Плейлисты не загрузились")); return; }
        }
        if (playlists.Count == 0) { items.Children.Add(Note("Своих плейлистов нет — только «Мне нравится»")); return; }
        /* плейлистов бывает много — меню не выше экрана, остальное листается колесом */
        StackPanel all = new StackPanel();
        foreach (YmList l in playlists)
        {
            string page = "pl:" + l.Kind;
            List<string> places = Places(Station.Snap());
            if (places.Count > 1) all.Children.Add(NavItem(l.Title, l.Count > 0 ? l.Count.ToString() : "", () => Fill(box, page)));
            else all.Children.Add(MenuItem(l.Title, null, () => PlayAt(places[0], page)));
        }
        items.Children.Add(new ScrollViewer { Content = all, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false });
    }

    // для снимка меню: список плейлистов сразу, без ожидания
    public void PreloadPlaylists()
    {
        try { playlists = Station.YmLists(); playlistsAt = DateTime.UtcNow; } catch { }
    }

    // где включить: wave | liked | pl:номер | link
    void AddWhere(StackPanel items, string what, Snapshot station)
    {
        string speaker = station.Name.Length > 0 ? station.Name : "Яндекс Станция";
        if (HasPlayer && Sources.Linked(station)) items.Children.Add(MenuItem("В плеере Resonance", null, () => PlayAt("player", what)));
        if (station.Phase == "connected") items.Children.Add(MenuItem("На колонке «" + speaker + "»", null, () => PlayAt("station", what)));
        if (what != "link" && !HasPlayer) items.Children.Add(MenuItem(Quick.App != null ? "В приложении на компьютере" : "В браузере на компьютере", null, () => PlayAt("app", what)));
        if (what != Quick.Wave && what != "link" && !HasPlayer) items.Children.Add(Note("В приложении откроется список — там нажмите «Слушать»"));
    }

    void PlayAt(string place, string what)
    {
        MusicLink link = pendingLink;
        if (place != "app") lastPlace = place;
        if (place == "player")
        {
            string line = what == Quick.Wave ? "wave " + Quick.PersonalWave : what == Quick.Liked ? "list 3" : what.StartsWith("pl:") ? "list " + what.Substring(3) : link != null ? "link " + link.Path : null;
            if (line == null) return;
            string name = what == Quick.Wave || what == Quick.Liked ? "«" + Quick.Name(what) + "»" : what == "link" && link != null ? link.What : "плейлист";
            Toast("Включаю в плеере…", true);
            Task.Run(() =>
            {
                string answer = ToPlayer(line);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (answer == "ok") Toast("Включаю в плеере: " + name, true);
                    else if (answer == "ask") Toast("Подтвердите в окне плеера: Яндекс Музыка в нём ещё выключена", true);
                    else Toast(answer == null || answer == "error" ? "Плеер не ответил" : answer, false);
                }));
            });
            return;
        }
        if (place == "station")
        {
            if (what == Quick.Wave || what == Quick.Liked) { PlayOnSpeaker(what); return; }
            Task.Run(() =>
            {
                string error = what == "link" ? (link != null ? Station.PlayLink(link) : "Нет ссылки") : Station.YmPlay("playlist", what.Substring(3));
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (error == null) Sources.FollowStation();
                    Toast(error ?? "Включаю на Станции", error == null);
                }));
            });
            return;
        }
        if (what == Quick.Wave || what == Quick.Liked) { PlayHereQuick(what, Station.Snap().Account); return; }
        string path = what.StartsWith("pl:") ? Ym.ListPath(what.Substring(3)) : null;
        if (path == null) return;
        Task.Run(() =>
        {
            bool ok = Ym.Open(path);
            Dispatcher.BeginInvoke(new Action(() => Toast(ok ? "Открываю — нажмите там «Слушать»" : "Не получилось открыть Яндекс Музыку", ok)));
        });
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

    // ссылка из буфера или перетащенная: туда же, где включали в прошлый раз; не выбирали — в плеер, без него — на колонку
    void PlayLinkSomewhere(MusicLink link)
    {
        Snapshot station = Station.Snap();
        bool player = HasPlayer && Sources.Linked(station), speaker = station.Phase == "connected";
        if (!player && !speaker) { Toast("Для этого нужна Яндекс Станция или плеер Resonance", false); return; }
        pendingLink = link;
        PlayAt(speaker && (!player || lastPlace == "station") ? "station" : "player", "link");
    }
}
