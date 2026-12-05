using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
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

static class YouTubeCatalog
{
    const string Site = "https://music.youtube.com";
    const int MaxResponse = 6 * 1024 * 1024;
    static readonly byte[] AuthEntropy = Encoding.ASCII.GetBytes("ResonanceMini.YouTubeAuth.v1");
    static volatile string authCookie = "", authSapisid = "";
    static readonly HttpClient Client = new HttpClient(new HttpClientHandler
    {
        UseCookies = false, AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.Deflate | DecompressionMethods.GZip
    });

    public static bool SignedIn { get { return authSapisid.Length > 0 && authCookie.Length > 0; } }

    static string AuthPath { get { return Path.Combine(Library.Home ?? Station.Dir, "youtube-auth.dat"); } }

    public static void LoadAuth()
    {
        try
        {
            if (!File.Exists(AuthPath)) return;
            byte[] raw = ProtectedData.Unprotect(File.ReadAllBytes(AuthPath), AuthEntropy, DataProtectionScope.CurrentUser);
            string[] parts = Encoding.UTF8.GetString(raw).Split(new[] { '\n' }, 2);
            if (parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0)
            {
                authSapisid = parts[0];
                authCookie = parts[1];
            }
        }
        catch { }
    }

    public static void SetAuth(string cookie, string sapisid)
    {
        authCookie = cookie ?? "";
        authSapisid = sapisid ?? "";
        try
        {
            if (SignedIn)
            {
                byte[] raw = ProtectedData.Protect(Encoding.UTF8.GetBytes(authSapisid + "\n" + authCookie), AuthEntropy, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(AuthPath, raw);
            }
            else if (File.Exists(AuthPath)) File.Delete(AuthPath);
        }
        catch { }
    }

    static string SapisidHash(string sapisid)
    {
        long ts = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        string hash = Sha1Hex(ts + " " + sapisid + " " + Site);
        return "SAPISIDHASH " + ts + "_" + hash;
    }

    static string Sha1Hex(string input)
    {
        using (var sha1 = SHA1.Create())
        {
            byte[] hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(input));
            var sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    public static async Task<YouTubeCatalogPage> Search(string query, CancellationToken token)
    {
        query = query.Trim();
        if (query.Length == 0) return new YouTubeCatalogPage();
        if (query.Length > 200) query = query.Substring(0, 200);
        object json = await Read("search", "query", query, "", token).ConfigureAwait(false);
        object root = Get(json, "contents");
        return Parse(root, false);
    }

    public static async Task<YouTubeCatalogPage> Browse(YouTubeCatalogItem entry, string more, CancellationToken token)
    {
        if (entry.Playable || !Regex.IsMatch(entry.Id, @"\A[A-Za-z0-9_-]{2,130}\z"))
            return new YouTubeCatalogPage();
        object json = await Read("browse", "browseId", entry.Id, more, token).ConfigureAwait(false);
        object root = Get(json, "contents") ?? Get(json, "continuationContents") ?? Get(json, "onResponseReceivedActions");
        if (root == null) throw new InvalidDataException("YouTube Music не открыл этот список.");

        // Рекомендации и похожие альбомы на странице коллекции не входят в её очередь.
        string shelf = entry.Kind == YouTubeCatalogKind.Playlist ? "musicPlaylistShelfRenderer" : "musicShelfRenderer";
        bool tracksOnly = entry.Kind != YouTubeCatalogKind.Artist;
        object tracks = tracksOnly && more.Length == 0 ? Named(root, shelf).FirstOrDefault() : null;
        YouTubeCatalogPage result = Parse(tracks ?? root, tracksOnly);
        if (entry.Kind == YouTubeCatalogKind.Artist) result.More = "";
        return result;
    }

    static async Task<object> Read(string method, string argument, string value, string more, CancellationToken token)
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

        var json = new JavaScriptSerializer { MaxJsonLength = MaxResponse };
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (var request = new HttpRequestMessage(HttpMethod.Post, address))
        {
            deadline.CancelAfter(12000);
            request.Headers.Add("Origin", Site);
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
            string cookie = authCookie, sapisid = authSapisid;
            if (cookie.Length > 0 && sapisid.Length > 0)
            {
                request.Headers.TryAddWithoutValidation("Cookie", cookie);
                request.Headers.TryAddWithoutValidation("Authorization", SapisidHash(sapisid));
                request.Headers.TryAddWithoutValidation("X-Origin", Site);
                request.Headers.TryAddWithoutValidation("X-Goog-AuthUser", "0");
            }
            request.Content = new StringContent(json.Serialize(body), Encoding.UTF8, "application/json");
            using (HttpResponseMessage reply = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false))
            {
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

    static object Get(object node, params string[] keys)
    {
        foreach (string key in keys)
        {
            var fields = node as Dictionary<string, object>;
            if (fields == null || !fields.TryGetValue(key, out node)) return null;
        }
        return node;
    }

    static IEnumerable<object> Items(object node)
    {
        var list = node as IList;
        if (list != null) foreach (object item in list) yield return item;
    }

    static object First(object node) { return Items(node).FirstOrDefault(); }
    static string Text(object node) { return node as string ?? ""; }
}
