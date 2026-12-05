using System;
using System.Text.RegularExpressions;

static class YouTubeMusic
{
    public const string Name = "YouTube Music", Source = "youtube-music";
    const string Root = "https://music.youtube.com/";
    const string WebAppId = "cinhimbnkkaeohfgghhklpknlkffjgod";

    public static bool IsVideoId(string value)
    {
        return value != null && Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{11}\z");
    }

    public static string VideoId(Uri url) { return QueryId(url, "v"); }

    public static string PlaylistId(Uri url) { return QueryId(url, "list"); }

    static string QueryId(Uri url, string key)
    {
        return Regex.Match(url.Query, @"[?&]" + key + @"=([A-Za-z0-9_-]{1,120})(?:&|$)").Groups[1].Value;
    }

    public static Uri Link(string text)
    {
        Uri url;
        if (string.IsNullOrEmpty(text) || text.Length > 4000 ||
            !Uri.TryCreate(text.Trim(), UriKind.Absolute, out url) ||
            (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp) ||
            url.UserInfo.Length > 0 || !url.IsDefaultPort)
            return null;

        string video = "", playlist = "";
        if (url.Host == "youtu.be") video = url.AbsolutePath.Trim('/');
        else if (url.Host == "music.youtube.com" || url.Host == "www.youtube.com" || url.Host == "youtube.com" || url.Host == "m.youtube.com")
        {
            if (url.AbsolutePath == "/watch") video = VideoId(url);
            else if (url.AbsolutePath == "/playlist") playlist = PlaylistId(url);
            else if (url.AbsolutePath.StartsWith("/shorts/", StringComparison.Ordinal)) video = url.AbsolutePath.Substring(8).TrimEnd('/');
        }
        if (IsVideoId(video)) return new Uri(Root + "watch?v=" + video);
        if (playlist.Length >= 2) return new Uri(Root + "playlist?list=" + playlist);
        return null;
    }

    public static bool IsApp(string id)
    {
        return id.IndexOf(WebAppId, StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("youtube music", StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("youtube-music", StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("ytmdesktop", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool CoverUrl(string value)
    {
        Uri url;
        if (!Uri.TryCreate(value, UriKind.Absolute, out url) || url.Scheme != Uri.UriSchemeHttps ||
            !url.IsDefaultPort || url.UserInfo.Length > 0) return false;
        string host = url.Host;
        return host == "i.ytimg.com" || host == "yt3.ggpht.com" || host == "lh3.googleusercontent.com" ||
            host == "yt3.googleusercontent.com";
    }

    public static string VideoCover(string id)
    {
        return IsVideoId(id) ? "https://i.ytimg.com/vi/" + id + "/hqdefault.jpg" : "";
    }
}
