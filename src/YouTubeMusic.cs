using System;
using System.Diagnostics;

static class YouTubeMusic
{
    public const string Name = "YouTube Music";
    const string Host = "music.youtube.com";
    const string Root = "https://" + Host + "/";
    const string WebAppId = "cinhimbnkkaeohfgghhklpknlkffjgod";

    public static readonly Uri Home = new Uri(Root);
    public static readonly Uri Collection = new Uri(Home, "library");

    public static Uri Search(string query)
    {
        return new Uri(Root + "search?q=" + Uri.EscapeDataString(query.Trim()));
    }

    public static Uri Link(string text)
    {
        Uri url;
        if (string.IsNullOrEmpty(text) || text.Length > 4000 ||
            !Uri.TryCreate(text.Trim(), UriKind.Absolute, out url) ||
            (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp) ||
            url.Host != Host || url.UserInfo.Length > 0 || !url.IsDefaultPort)
            return null;

        return new Uri(Root + url.PathAndQuery.Substring(1) + url.Fragment);
    }

    public static bool IsApp(string id)
    {
        return id.IndexOf(WebAppId, StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("youtube music", StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("youtube-music", StringComparison.OrdinalIgnoreCase) >= 0 ||
            id.IndexOf("ytmdesktop", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool Open(Uri url)
    {
        try { Process.Start(url.AbsoluteUri); return true; }
        catch (Exception e) { Station.Log(Name + ": " + e.Message); return false; }
    }
}
