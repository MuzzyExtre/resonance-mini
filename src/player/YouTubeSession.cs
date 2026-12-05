using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

sealed class YouTubeItem
{
    public readonly Uri Url;
    public readonly string Title, Artist;
    public readonly bool Playlist;

    public YouTubeItem(Uri url, string title, string artist, bool playlist)
    {
        Url = url;
        Title = title;
        Artist = artist;
        Playlist = playlist;
    }
}

static class YouTubeSession
{
    public static readonly Uri Songs = new Uri(YouTubeMusic.Home, "library/songs");
    public static readonly Uri Playlists = new Uri(YouTubeMusic.Home, "library/playlists");
    public static readonly Uri Liked = new Uri(YouTubeMusic.Home, "playlist?list=LM");

    static volatile Snapshot current;
    static DateTime lastStatus;
    static bool polling;
    static volatile bool signedIn;
    public static bool SignedIn { get { return signedIn; } }

    public static Snapshot Snap() { return YouTubeBridge.Connected ? current : null; }

    public static async Task Poll()
    {
        if (polling || DateTime.UtcNow < lastStatus) return;
        lastStatus = DateTime.UtcNow.AddSeconds(2);
        if (!YouTubeBridge.Connected)
        {
            current = null;
            signedIn = false;
            return;
        }

        polling = true;
        try
        {
            var data = await YouTubeBridge.Request("status");
            if (data != null && Field(data, "error").Length == 0) Apply(data);
        }
        finally { polling = false; }
    }

    public static async Task<string> Start(Uri url)
    {
        var data = await YouTubeBridge.Request("play", url);
        if (data != null && Field(data, "error").Length == 0) Apply(data);
        return Error(data);
    }

    public static async void Command(string action, double value)
    {
        var data = await YouTubeBridge.Request(action, null, value);
        if (data != null && Field(data, "error").Length == 0) Apply(data);
    }

    public static async Task<List<YouTubeItem>> ReadLibrary(Uri url, bool more)
    {
        var data = await YouTubeBridge.Request("catalog", url, 0, more);
        string error = Error(data);
        if (error != null) throw new InvalidOperationException(error);

        IList entries = Value(data, "items") as IList;
        if (entries == null) throw new InvalidOperationException("Не удалось прочитать медиатеку YouTube Music.");
        if (!Flag(data, "signedIn") && url.AbsolutePath != "/search")
            throw new InvalidOperationException("Войдите в Google в браузере и обновите список.");
        var list = new List<YouTubeItem>();
        foreach (var entry in entries)
        {
            var item = entry as Dictionary<string, object>;
            Uri link = YouTubeMusic.Link(Field(item, "url"));
            string title = Field(item, "title");
            if (link != null && title.Length > 0)
                list.Add(new YouTubeItem(link, title, Field(item, "artist"), link.AbsolutePath == "/playlist"));
        }
        return list;
    }

    static void Apply(Dictionary<string, object> data)
    {
        signedIn = Flag(data, "signedIn");
        string title = Field(data, "title");
        if (title.Length == 0) { current = null; return; }
        string artist = Field(data, "artist");
        string cover = Field(data, "cover");
        current = new Snapshot
        {
            Source = YouTubeMusic.Source, Phase = "connected", Name = YouTubeMusic.Name, HasTrack = true,
            Title = title, Artist = artist, Cover = YouTubeMusic.CoverUrl(cover) ? cover : "",
            Id = YouTubeMusic.Source + ":" + artist + ":" + title, Playing = Flag(data, "playing"),
            HasNext = Flag(data, "next"), HasPrev = Flag(data, "prev"),
            Duration = Number(data, "duration"), Progress = Number(data, "position"), Volume = Number(data, "volume")
        };
    }

    public static string Error(Dictionary<string, object> data)
    {
        if (data == null) return "Подключите расширение Resonance в браузере.";
        string error = Field(data, "error");
        if (error.Length == 0) return null;
        if (error == "start-in-browser") return "Браузер ждёт первого нажатия «Воспроизвести» на YouTube Music.";
        return "Не удалось получить ответ от YouTube Music. Попробуйте ещё раз.";
    }

    static object Value(Dictionary<string, object> data, string key)
    {
        object value;
        return data != null && data.TryGetValue(key, out value) ? value : null;
    }

    static string Field(Dictionary<string, object> data, string key) { return Value(data, key) as string ?? ""; }

    static bool Flag(Dictionary<string, object> data, string key) { return object.Equals(Value(data, key), true); }

    static double Number(Dictionary<string, object> data, string key)
    {
        double n;
        return double.TryParse(Convert.ToString(Value(data, key), CultureInfo.InvariantCulture), NumberStyles.Float,
            CultureInfo.InvariantCulture, out n) && !double.IsInfinity(n) && !double.IsNaN(n) ? n : 0;
    }
}
