using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

sealed class YouTubeAccount
{
    const string Scope = "https://www.googleapis.com/auth/youtube.readonly";
    const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    const string ClientResource = "Resonance.YouTubeOAuth.json";
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ResonanceMini.YouTube.OAuth.v1");
    static readonly HttpClient Http = new HttpClient(new HttpClientHandler
    {
        UseCookies = false, AllowAutoRedirect = false
    }) { Timeout = TimeSpan.FromSeconds(15) };
    readonly string clientId, clientSecret, tokenFile;
    readonly SemaphoreSlim tokenLock = new SemaphoreSlim(1);
    string refresh = "", access = "";
    DateTime expires;

    YouTubeAccount(string clientId, string clientSecret, string directory)
    {
        this.clientId = clientId;
        this.clientSecret = clientSecret;
        tokenFile = Path.Combine(directory, "youtube-oauth-token.dat");
        try
        {
            if (!File.Exists(tokenFile)) return;
            string[] saved = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(tokenFile),
                Entropy, DataProtectionScope.CurrentUser)).Split(new[] { '\n' }, 2);
            if (saved.Length == 2 && saved[0] == clientId) refresh = saved[1];
        }
        catch (IOException) { }
        catch (CryptographicException) { }
        catch (UnauthorizedAccessException) { }
    }

    public bool Connected { get { return refresh.Length > 0; } }

    public static YouTubeAccount Load()
    {
        string directory = Library.Home ?? Station.Dir;
        string file = Path.Combine(directory, "youtube-oauth.json");
        try
        {
            string json;
            using (Stream client = typeof(YouTubeAccount).Assembly.GetManifestResourceStream(ClientResource))
            {
                if (client == null)
                {
                    if (!File.Exists(file)) return null;
                    json = File.ReadAllText(file);
                }
                else using (var reader = new StreamReader(client)) json = reader.ReadToEnd();
            }
            object installed = YouTubeCatalog.Get(Parse(json), "installed");
            string id = YouTubeCatalog.Text(YouTubeCatalog.Get(installed, "client_id"));
            string secret = YouTubeCatalog.Text(YouTubeCatalog.Get(installed, "client_secret"));
            if (!Regex.IsMatch(id, @"\A[A-Za-z0-9._-]+\.apps\.googleusercontent\.com\z") || secret.Length == 0)
                return null;
            return new YouTubeAccount(id, secret, directory);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    public async Task Connect(CancellationToken cancellation)
    {
        await tokenLock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            string state = RandomValue(), verifier = RandomValue();
            string challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var listener = new HttpListener())
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(3));
                string redirect;
                var port = new TcpListener(IPAddress.Loopback, 0);
                port.Start();
                try { redirect = "http://127.0.0.1:" + ((IPEndPoint)port.LocalEndpoint).Port + "/"; }
                finally { port.Stop(); }
                listener.Prefixes.Add(redirect);
                listener.Start();
                using (deadline.Token.Register(listener.Close))
                {
                    string auth = "https://accounts.google.com/o/oauth2/v2/auth?response_type=code&access_type=offline&prompt=consent" +
                        Parameter("client_id", clientId) + Parameter("redirect_uri", redirect) + Parameter("scope", Scope) +
                        Parameter("state", state) + Parameter("code_challenge", challenge) + "&code_challenge_method=S256";
                    Process.Start(auth);
                    string code = await ReceiveCode(listener, state, deadline.Token).ConfigureAwait(false);
                    object token = await Exchange(new Dictionary<string, string>
                    {
                        { "grant_type", "authorization_code" }, { "code", code },
                        { "redirect_uri", redirect }, { "code_verifier", verifier }
                    }, deadline.Token).ConfigureAwait(false);
                    string nextRefresh = YouTubeCatalog.Text(YouTubeCatalog.Get(token, "refresh_token"));
                    if (nextRefresh.Length == 0) throw new InvalidDataException("Google не выдал разрешение для последующих запусков.");
                    SaveRefresh(nextRefresh);
                    refresh = nextRefresh;
                    SetAccess(token);
                }
            }
        }
        finally { tokenLock.Release(); }
    }

    static async Task<string> ReceiveCode(HttpListener listener, string state, CancellationToken token)
    {
        while (true)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (HttpListenerException) { token.ThrowIfCancellationRequested(); throw; }
            catch (ObjectDisposedException) { token.ThrowIfCancellationRequested(); throw; }
            var request = context.Request;
            bool matches = request.HttpMethod == "GET" && request.Url.AbsolutePath == "/" && request.QueryString["state"] == state;
            string code = matches ? request.QueryString["code"] : null;
            string error = matches ? request.QueryString["error"] : null;
            if (!matches || (string.IsNullOrEmpty(code) && string.IsNullOrEmpty(error)))
            {
                context.Response.StatusCode = 400;
                context.Response.Close();
                continue;
            }
            byte[] message = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(error)
                ? "Ответ Google получен. Вернитесь в Resonance, чтобы открыть плейлисты."
                : "Google не предоставил доступ. Вернитесь в Resonance.");
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.Close(message, false);
            if (!string.IsNullOrEmpty(error)) throw new InvalidDataException("Google не предоставил доступ к плейлистам.");
            return code;
        }
    }

    public async Task Disconnect()
    {
        await tokenLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (File.Exists(tokenFile)) File.Delete(tokenFile);
            refresh = access = "";
        }
        finally { tokenLock.Release(); }
    }

    async Task<string> Access(CancellationToken cancellation)
    {
        await tokenLock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (access.Length > 0 && expires > DateTime.UtcNow) return access;
            if (!Connected) throw new InvalidDataException("Подключите аккаунт Google.");
            object token = await Exchange(new Dictionary<string, string>
            {
                { "grant_type", "refresh_token" }, { "refresh_token", refresh }
            }, cancellation).ConfigureAwait(false);
            string nextRefresh = YouTubeCatalog.Text(YouTubeCatalog.Get(token, "refresh_token"));
            if (nextRefresh.Length > 0)
            {
                SaveRefresh(nextRefresh);
                refresh = nextRefresh;
            }
            SetAccess(token);
            return access;
        }
        finally { tokenLock.Release(); }
    }

    async Task<object> Exchange(Dictionary<string, string> fields, CancellationToken token)
    {
        fields.Add("client_id", clientId);
        fields.Add("client_secret", clientSecret);
        using (var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint) { Content = new FormUrlEncodedContent(fields) })
        using (var reply = await Http.SendAsync(request, token).ConfigureAwait(false))
        {
            object result = Parse(await reply.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (reply.IsSuccessStatusCode) return result;
            if (fields["grant_type"] == "refresh_token" &&
                YouTubeCatalog.Text(YouTubeCatalog.Get(result, "error")) == "invalid_grant")
            {
                refresh = access = "";
                if (File.Exists(tokenFile)) File.Delete(tokenFile);
                throw new InvalidDataException("Разрешение Google истекло. Подключите аккаунт заново.");
            }
            throw new InvalidDataException("Google отклонил запрос авторизации.");
        }
    }

    void SetAccess(object token)
    {
        string value = YouTubeCatalog.Text(YouTubeCatalog.Get(token, "access_token"));
        if (value.Length == 0) throw new InvalidDataException("Google не выдал ключ доступа.");
        int seconds;
        if (!int.TryParse(Convert.ToString(YouTubeCatalog.Get(token, "expires_in")), out seconds)) seconds = 300;
        access = value;
        expires = DateTime.UtcNow.AddSeconds(Math.Max(0, Math.Min(seconds, 3600) - 60));
    }

    void SaveRefresh(string value)
    {
        byte[] encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(clientId + "\n" + value), Entropy, DataProtectionScope.CurrentUser);
        string pending = tokenFile + ".new";
        File.WriteAllBytes(pending, encrypted);
        if (File.Exists(tokenFile)) File.Replace(pending, tokenFile, null);
        else File.Move(pending, tokenFile);
    }

    public async Task<YouTubeCatalogPage> Playlists(YouTubeCatalogItem playlist, string page, CancellationToken token)
    {
        string endpoint = playlist == null ? "playlists" : "playlistItems";
        string filter = playlist == null ? "&mine=true" : Parameter("playlistId", playlist.Id);
        string url = "https://www.googleapis.com/youtube/v3/" + endpoint + "?part=snippet&maxResults=50" +
            filter + (page.Length == 0 ? "" : Parameter("pageToken", page));
        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await Access(token).ConfigureAwait(false));
            using (var reply = await Http.SendAsync(request, token).ConfigureAwait(false))
            {
                if (!reply.IsSuccessStatusCode)
                    throw new InvalidDataException("YouTube не открыл плейлисты (" + (int)reply.StatusCode + ").");
                return ReadPlaylists(Parse(await reply.Content.ReadAsStringAsync().ConfigureAwait(false)), playlist != null);
            }
        }
    }

    static YouTubeCatalogPage ReadPlaylists(object json, bool tracks)
    {
        var result = new YouTubeCatalogPage { More = YouTubeCatalog.Text(YouTubeCatalog.Get(json, "nextPageToken")) };
        foreach (object row in YouTubeCatalog.Items(YouTubeCatalog.Get(json, "items")))
        {
            object snippet = YouTubeCatalog.Get(row, "snippet");
            string id = YouTubeCatalog.Text(tracks ? YouTubeCatalog.Get(snippet, "resourceId", "videoId") : YouTubeCatalog.Get(row, "id"));
            if (tracks ? !YouTubeMusic.IsVideoId(id) : !Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{2,130}\z")) continue;
            string title = YouTubeCatalog.Text(YouTubeCatalog.Get(snippet, "title"));
            if (title.Length == 0) continue;
            string cover = YouTubeCatalog.Text(YouTubeCatalog.Get(snippet, "thumbnails", "medium", "url"));
            string artist = YouTubeCatalog.Text(YouTubeCatalog.Get(snippet, tracks ? "videoOwnerChannelTitle" : "channelTitle"));
            result.Items.Add(new YouTubeCatalogItem(tracks ? YouTubeCatalogKind.Track : YouTubeCatalogKind.Playlist,
                id, title, artist, YouTubeMusic.CoverUrl(cover) ? cover : ""));
        }
        return result;
    }

    static object Parse(string json) { return new JavaScriptSerializer { MaxJsonLength = 6 * 1024 * 1024 }.DeserializeObject(json); }
    static string Parameter(string key, string value) { return "&" + key + "=" + Uri.EscapeDataString(value); }
    static string Base64Url(byte[] value) { return Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
    static string RandomValue()
    {
        byte[] value = new byte[32];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(value);
        return Base64Url(value);
    }
}
