// Команды от виджета (PlayerLink): включить волну, плейлист или ссылку прямо в плеере, узнать и поменять
// громкость. Принимаем только то, что знаем, — каждую команду проверяем целиком
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;

sealed partial class PlayerWindow
{
    static readonly JavaScriptSerializer remoteJson = new JavaScriptSerializer();
    public Action UpdateRequested;   // виджет сообщил, что вышла новая версия плеера

    // из фонового потока. Ответ: ok — делаем; ask — нужно подтверждение в окне плеера; иначе — ошибка
    public string Remote(string line)
    {
        line = (line ?? "").Trim();
        if (line == PlayerLink.YouTubeStatus) return remoteJson.Serialize(YouTubeSnapshot());
        if (line.StartsWith(PlayerLink.YouTubeControl + " ", StringComparison.Ordinal))
        {
            Match control = Regex.Match(line, @"\Aytm-control (play|pause|playpause|next|prev|seek|volume) ([0-9]{1,8}(?:\.[0-9]{1,3})?)\z");
            Snapshot track = YouTubeSnapshot();
            if (!control.Success || track == null) return "error";
            string action = control.Groups[1].Value;
            double value = double.Parse(control.Groups[2].Value, CultureInfo.InvariantCulture);
            if (action == "volume") value = Math.Min(1, value);
            if (action == "seek") value = Math.Min(track.Duration, value);
            YouTubeCommand(action, value);
            return "ok";
        }
        if (line == "youtube" || line.StartsWith("youtube ", StringComparison.Ordinal))
        {
            Uri url = line.Length > 8 ? YouTubeMusic.Link(line.Substring(8)) : null;
            if (line != "youtube" && url == null) return "error";
            Dispatcher.BeginInvoke(new Action(() => { Open(); if (url == null) Go("ytm"); else OpenYouTubeLink(url); }));
            return "ok";
        }
        if (line == "volume?") return Library.Volume.ToString("0.###", CultureInfo.InvariantCulture);
        if (line == "update")
        {
            Dispatcher.BeginInvoke(new Action(() => { Action u = UpdateRequested; if (u != null) u(); }));
            return "ok";
        }
        Match m = Regex.Match(line, @"^volume (0(?:\.[0-9]{1,3})?|1(?:\.0{1,3})?)$");
        if (m.Success)
        {
            double v = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            Dispatcher.BeginInvoke(new Action(() => { Engine.SetVolume(v); Library.Save(); Refresh(); }));
            return "ok";
        }
        string kind, arg;
        MusicLink link = null;
        if ((m = Regex.Match(line, @"^wave (\S{3,92})$")).Success && Station.IsWave(m.Groups[1].Value)) { kind = "wave"; arg = m.Groups[1].Value; }
        else if ((m = Regex.Match(line, "^list ([0-9]{1,12})$")).Success) { kind = "list"; arg = m.Groups[1].Value; }
        else if (line.StartsWith("link ") && (link = MusicLink.Parse("https://music.yandex.ru/" + line.Substring(5))) != null) { kind = "link"; arg = link.Path; }
        else return "error";
        if (!Station.LoggedIn) return "Плеер не вошёл в Яндекс — откройте его и войдите";
        bool ready = Library.YmHere;
        Dispatcher.BeginInvoke(new Action(() => RemotePlay(kind, arg, link)));
        return ready ? "ok" : "ask";
    }

    // at — с какой секунды первый трек (ссылка с другого устройства)
    void RemotePlay(string kind, string arg, MusicLink link, double at = 0, bool network = false)
    {
        if (!Library.YmHere)
        {
            if (network) return;
            /* включить неофициальную игру можно только после предупреждения — показываем окно */
            Open();
            ToggleYmHere();
            if (!Library.YmHere) return;
        }
        if (kind == "wave")
        {
            Engine.PlayWave(arg);
            Toast(arg == Quick.PersonalWave ? "Включаю «Мою волну»" : "Включаю волну", true);
            return;
        }
        Task.Run(() =>
        {
            List<Song> got = null;
            try { got = kind == "list" ? Station.YmSongs(arg) : Station.YmLinkSongs(link); }
            catch (Exception e) { Station.Log("плеер: от виджета — " + e.Message); }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (network && (!Library.YmHere || !Station.LoggedIn || lan == null)) return;
                List<Song> here = new List<Song>();
                if (got != null) foreach (Song s in got) if (s.Available) here.Add(s);
                if (here.Count == 0) { Toast("Яндекс Музыка не дала треки — попробуйте ещё раз", false); return; }
                Engine.Context = "";
                if (at >= 1) Engine.PlayAt(here, 0, at);
                else Engine.Play(here, Library.Shuffle ? new Random().Next(here.Count) : 0);
                Toast(kind == "list" && arg == "3" ? "Включаю «Мне нравится»" : "Включаю: " + Count(here.Count), true);
            }));
        });
    }
}
