using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

enum YouTubeCatalogKind { Track, Clip, Album, Playlist, Artist }

sealed class YouTubeCatalogItem
{
    public readonly YouTubeCatalogKind Kind;
    public readonly string Id, Title, Artist, Cover;
    public bool Playable { get { return Kind == YouTubeCatalogKind.Track || Kind == YouTubeCatalogKind.Clip; } }

    public YouTubeCatalogItem(YouTubeCatalogKind kind, string id, string title, string artist, string cover)
    {
        Kind = kind;
        Id = id;
        Title = title;
        Artist = artist;
        Cover = cover;
    }
}

sealed class YouTubeCatalogPage
{
    public readonly List<YouTubeCatalogItem> Items = new List<YouTubeCatalogItem>();
    public string More = "";
}

sealed class YouTubeMusicSession
{
    public readonly string Cookie, Authorization;
    public YouTubeMusicSession(string cookie, string authorization)
    {
        Cookie = cookie;
        Authorization = authorization;
    }
}

static class YouTubeCatalog
{
    // Публичный каталог сайта. Запрос идёт без учётной записи, cookies и ключа пользователя.
    internal const string Site = "https://music.youtube.com";
    const int MaxResponse = 6 * 1024 * 1024;
    static readonly HttpClient Client = new HttpClient(new HttpClientHandler
    {
        UseCookies = false, AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.Deflate | DecompressionMethods.GZip
    });

    public static async Task<YouTubeCatalogPage> Search(string query, CancellationToken token)
    {
        query = query.Trim();
        if (query.Length == 0) return new YouTubeCatalogPage();
        if (query.Length > 200) query = query.Substring(0, 200);
        object json = await Read("search", "query", query, "", token).ConfigureAwait(false);
        object root = Get(json, "contents");
        return Parse(root, false);
    }

    public static async Task<YouTubeCatalogPage> Browse(YouTubeCatalogItem entry, string more, CancellationToken token,
        YouTubeMusicSession session = null)
    {
        if (entry.Playable || !Regex.IsMatch(entry.Id, @"\A[A-Za-z0-9_-]{2,130}\z"))
            return new YouTubeCatalogPage();
        object json = await Read("browse", "browseId", entry.Id, more, token, session).ConfigureAwait(false);
        return ReadBrowse(json, entry, more);
    }

    internal static YouTubeCatalogPage ReadBrowse(object json, YouTubeCatalogItem entry, string more)
    {
        object root = Get(json, "contents") ?? Get(json, "continuationContents") ?? Get(json, "onResponseReceivedActions");
        if (root == null) throw new InvalidDataException("YouTube Music не открыл этот список.");

        // Рекомендации и похожие альбомы на странице коллекции не входят в её очередь.
        string shelf = entry.Kind == YouTubeCatalogKind.Playlist ? "musicPlaylistShelfRenderer" : "musicShelfRenderer";
        bool tracksOnly = entry.Kind != YouTubeCatalogKind.Artist;
        object tracks = tracksOnly && more.Length == 0 ? Named(root, shelf).FirstOrDefault() : null;
        YouTubeCatalogPage result = Parse(tracks ?? root, tracksOnly);
        if (entry.Kind == YouTubeCatalogKind.Artist && !entry.Id.StartsWith("FEmusic_", StringComparison.Ordinal)) result.More = "";
        return result;
    }

    static async Task<object> Read(string method, string argument, string value, string more, CancellationToken token,
        YouTubeMusicSession session = null)
    {
        var client = new Dictionary<string, object>
        {
            { "clientName", "WEB_REMIX" },
            { "clientVersion", "1." + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".01.00" },
            { "hl", "ru" }
        };
        var body = new Dictionary<string, object>
        {
            { "context", new Dictionary<string, object> { { "client", client } } }
        };
        if (more.Length == 0) body[argument] = value;
        else body["continuation"] = more;
        string address = Site + "/youtubei/v1/" + method + "?prettyPrint=false";
        if (session != null && more.Length > 0) address += "&ctoken=" + Uri.EscapeDataString(more) + "&continuation=" + Uri.EscapeDataString(more);

        var json = new JavaScriptSerializer { MaxJsonLength = MaxResponse };
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (var request = new HttpRequestMessage(HttpMethod.Post, address))
        {
            deadline.CancelAfter(12000);
            request.Headers.Add("Origin", Site);
            request.Headers.TryAddWithoutValidation("User-Agent", "Resonance Mini (Windows)");
            if (session != null)
            {
                request.Headers.TryAddWithoutValidation("Cookie", session.Cookie);
                request.Headers.TryAddWithoutValidation("Authorization", session.Authorization);
                request.Headers.TryAddWithoutValidation("X-Origin", Site);
            }
            request.Content = new StringContent(json.Serialize(body), Encoding.UTF8, "application/json");
            using (HttpResponseMessage reply = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false))
            {
                if (session != null && (reply.StatusCode == HttpStatusCode.Unauthorized || reply.StatusCode == HttpStatusCode.Forbidden))
                    throw new InvalidDataException("Сессия YouTube Music недействительна. Войдите в Google ещё раз.");
                reply.EnsureSuccessStatusCode();
                using (Stream stream = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var data = new MemoryStream())
                {
                    byte[] chunk = new byte[16384];
                    int size;
                    while ((size = await stream.ReadAsync(chunk, 0, chunk.Length, deadline.Token).ConfigureAwait(false)) > 0)
                    {
                        if (data.Length + size > MaxResponse) throw new InvalidDataException("Ответ YouTube Music слишком большой.");
                        data.Write(chunk, 0, size);
                    }
                    return json.DeserializeObject(Encoding.UTF8.GetString(data.ToArray()));
                }
            }
        }
    }

    static YouTubeCatalogPage Parse(object root, bool tracksOnly)
    {
        var result = new YouTubeCatalogPage();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (object node in Renderers(root))
        {
            YouTubeCatalogItem entry = Item(node);
            if (entry == null || (tracksOnly && !entry.Playable)) continue;
            if (seen.Add(entry.Id)) result.Items.Add(entry);
        }
        result.More = Continuation(root);
        return result;
    }

    static YouTubeCatalogItem Item(object node)
    {
        object first = Get(First(Get(node, "flexColumns")), "musicResponsiveListItemFlexColumnRenderer", "text");
        object second = Get(Items(Get(node, "flexColumns")).Skip(1).FirstOrDefault(), "musicResponsiveListItemFlexColumnRenderer", "text");
        object titleRun = First(Get(first ?? Get(node, "title"), "runs"));
        string title = Text(Get(titleRun, "text"));
        if (title.Length == 0) return null;
        object endpoint = Get(titleRun, "navigationEndpoint") ?? Get(node, "navigationEndpoint") ?? Get(node, "onTap");
        object runs = Get(second ?? Get(node, "subtitle"), "runs");
        string artist = Artist(runs);
        object overlay = Get(node, "overlay", "musicItemThumbnailOverlayRenderer", "content", "musicPlayButtonRenderer", "playNavigationEndpoint");
        object watch = Get(endpoint, "watchEndpoint") ?? Get(overlay, "watchEndpoint");
        string video = Text(Get(node, "playlistItemData", "videoId"));
        if (video.Length == 0) video = Text(Get(watch, "videoId"));
        string cover = Cover(node);
        string id = Text(Get(endpoint, "browseEndpoint", "browseId"));
        if (id.StartsWith("MPRE", StringComparison.Ordinal)) return new YouTubeCatalogItem(YouTubeCatalogKind.Album, id, title, artist, cover);
        if (id.StartsWith("VL", StringComparison.Ordinal)) return new YouTubeCatalogItem(YouTubeCatalogKind.Playlist, id, title, artist, cover);
        if (YouTubeMusic.IsVideoId(video))
        {
            string type = Text(Get(watch, "watchEndpointMusicSupportedConfigs", "watchEndpointMusicConfig", "musicVideoType"));
            bool clip = type == "MUSIC_VIDEO_TYPE_OMV" || type == "MUSIC_VIDEO_TYPE_UGC";
            return new YouTubeCatalogItem(clip ? YouTubeCatalogKind.Clip : YouTubeCatalogKind.Track, video, title, artist, cover);
        }
        if (Text(Get(endpoint, "browseEndpoint", "browseEndpointContextSupportedConfigs",
            "browseEndpointContextMusicConfig", "pageType")) == "MUSIC_PAGE_TYPE_ARTIST")
            return new YouTubeCatalogItem(YouTubeCatalogKind.Artist, id, title, "", cover);
        return null;
    }

    static string Cover(object node)
    {
        object image = Get(node, "thumbnail", "musicThumbnailRenderer") ?? Get(node, "thumbnailRenderer", "musicThumbnailRenderer");
        foreach (object thumb in Items(Get(image, "thumbnail", "thumbnails")).Reverse())
        {
            string url = Text(Get(thumb, "url"));
            if (YouTubeMusic.CoverUrl(url)) return url;
        }
        return "";
    }

    static string Artist(object runs)
    {
        foreach (object run in Items(runs))
        {
            string link = Text(Get(run, "navigationEndpoint", "browseEndpoint", "browseId"));
            if (link.StartsWith("UC", StringComparison.Ordinal))
                return Text(Get(run, "text"));
        }
        return "";
    }

    static string Continuation(object root)
    {
        object next = Named(root, "nextContinuationData").FirstOrDefault();
        string value = Text(Get(next, "continuation"));
        if (value.Length > 0) return value;
        object item = Named(root, "continuationItemRenderer").FirstOrDefault();
        return Text(Get(item, "continuationEndpoint", "continuationCommand", "token"));
    }

    static IEnumerable<object> Renderers(object node)
    {
        var fields = node as Dictionary<string, object>;
        if (fields != null)
        {
            foreach (var field in fields)
            {
                if (field.Key == "musicResponsiveListItemRenderer" || field.Key == "musicTwoRowItemRenderer")
                {
                    yield return field.Value;
                    continue;
                }
                if (field.Key == "musicCardShelfRenderer") yield return field.Value;
                foreach (object result in Renderers(field.Value)) yield return result;
            }
        }
        else
            foreach (object entry in Items(node))
                foreach (object result in Renderers(entry)) yield return result;
    }

    static IEnumerable<object> Named(object node, string key)
    {
        var fields = node as Dictionary<string, object>;
        if (fields != null)
        {
            foreach (var field in fields)
            {
                if (field.Key == key) yield return field.Value;
                else foreach (object result in Named(field.Value, key)) yield return result;
            }
        }
        else
            foreach (object entry in Items(node))
                foreach (object result in Named(entry, key)) yield return result;
    }

    internal static object Get(object node, params string[] keys)
    {
        foreach (string key in keys)
        {
            var fields = node as Dictionary<string, object>;
            if (fields == null || !fields.TryGetValue(key, out node)) return null;
        }
        return node;
    }

    internal static IEnumerable<object> Items(object node)
    {
        var list = node as IList;
        if (list != null) foreach (object item in list) yield return item;
    }

    static object First(object node) { return Items(node).FirstOrDefault(); }
    internal static string Text(object node) { return node as string ?? ""; }
}
