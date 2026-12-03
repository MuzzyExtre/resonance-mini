// пункты «Моя волна» и «Мне нравится» в меню виджета
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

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
