// «Включить на Станции по ссылке»: разбор ссылки на трек, альбом, исполнителя или плейлист Яндекс Музыки.
// Только для колонки: приложения на компьютере умеют по ссылке лишь открыть страницу, но не включить музыку.
using System;
using System.Text.RegularExpressions;

sealed class MusicLink
{
    public string Kind = "";                     // track | album | artist | playlist
    public string Id = "", User = "", Uuid = ""; // у плейлиста — номер и владелец или длинный идентификатор
    public string Path = "";                     // часть адреса после music.yandex.ru/, собранная заново

    /* ссылка может быть внутри текста («Слушай: https://…»). Адрес сайта проверяется целиком, а от самой
       ссылки берутся только номера и имена из разрешённых символов — всё остальное отбрасывается */
    static readonly Regex Address = new Regex(
        @"(?:(?<![A-Za-z0-9./_-])(?:https?://)?music\.yandex\.(?:ru|com|by|kz|uz)/|yandexmusic://)(?<path>[A-Za-z0-9._@/-]+)",
        RegexOptions.IgnoreCase);

    public const string TrackPattern = @"(?:[0-9]{1,12}|[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})";
    public static bool TrackId(string id) { return Regex.IsMatch(id ?? "", @"\A" + TrackPattern + @"\z"); }

    public static MusicLink Parse(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 4000) return null;
        Match address = Address.Match(text);
        if (!address.Success) return null;
        string path = address.Groups["path"].Value.TrimEnd('/', '.');
        Match m;
        if ((m = Regex.Match(path, @"^(?:album/(\d{1,12})/)?track/(" + TrackPattern + @")\z")).Success)
            return new MusicLink { Kind = "track", Id = m.Groups[2].Value, Path = path };
        if ((m = Regex.Match(path, @"^album/(\d{1,12})$")).Success)
            return new MusicLink { Kind = "album", Id = m.Groups[1].Value, Path = path };
        if ((m = Regex.Match(path, @"^artist/(\d{1,12})(?:/(?:tracks|albums|info))?$")).Success)
            return new MusicLink { Kind = "artist", Id = m.Groups[1].Value, Path = "artist/" + m.Groups[1].Value };
        if ((m = Regex.Match(path, @"^users/([A-Za-z0-9._@-]{1,80})/playlists/(\d{1,12})$")).Success)
            return new MusicLink { Kind = "playlist", User = m.Groups[1].Value, Id = m.Groups[2].Value, Path = path };
        if ((m = Regex.Match(path, @"^playlists/([A-Za-z0-9.-]{8,80})$")).Success)
            return new MusicLink { Kind = "playlist", Uuid = m.Groups[1].Value, Path = path };
        return null;
    }

    public string What
    {
        get { return Kind == "track" ? "трек" : Kind == "album" ? "альбом" : Kind == "artist" ? "исполнителя" : "плейлист"; }
    }
}
