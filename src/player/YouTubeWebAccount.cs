using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

// Отдельный профиль для входа в аккаунт YouTube Music на этом компьютере.
sealed class YouTubeWebAccount
{
    const string LoginUrl = "https://accounts.google.com/ServiceLogin?continue=https%3A%2F%2Fmusic.youtube.com%2F";
    const string MusicUrl = YouTubeCatalog.Site + "/";
    const string BrowseUrl = MusicUrl + "youtubei/v1/browse";
    readonly string profile, marker;
    readonly Panel host;
    Task<CoreWebView2Environment> environment;
    WebView2CompositionControl sessionView;

    public bool Connected { get; private set; }

    public YouTubeWebAccount(Panel host)
    {
        this.host = host;
        profile = Path.Combine(Library.Home ?? Station.Dir, "youtube-account-webview");
        marker = Path.Combine(profile, "resonance-connected");
        Connected = File.Exists(marker);
    }

    Task<CoreWebView2Environment> EnvironmentForAccount()
    {
        EmbeddedWebRuntime.ConfigureLoader();
        if (environment == null || environment.IsFaulted || environment.IsCanceled)
            environment = CoreWebView2Environment.CreateAsync(null, profile);
        return environment;
    }

    public async Task Connect(Window owner, Action<string> reportStatus, CancellationToken token)
    {
        var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(20, 22, 28) };
        var caption = Ui.Label("Загружаю страницу входа Google…",
            13, Ui.White, FontWeights.Normal, Ui.Text);
        caption.Margin = new Thickness(14, 11, 14, 11);
        caption.TextWrapping = TextWrapping.Wrap;
        var panel = new DockPanel();
        DockPanel.SetDock(caption, Dock.Top);
        panel.Children.Add(caption);
        panel.Children.Add(web);
        var window = new Window
        {
            Title = "Вход в Google · YouTube Music", Owner = owner, ShowInTaskbar = false,
            Width = 560, Height = 720, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(20, 22, 28)), Content = panel
        };
        Action<string> showStatus = text =>
        {
            if (caption.Text == text) return;
            caption.Text = text;
            reportStatus(text);
        };
        using (var closed = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            string failure = null;
            bool musicLoaded = false;
            var accountErrors = new HashSet<int>();
            closed.CancelAfter(TimeSpan.FromMinutes(5));
            window.Closed += (s, e) => { closed.Cancel(); web.Dispose(); };
            window.Show();
            try
            {
                var options = await WithDeadline(EnvironmentForAccount(), 15000, closed.Token);
                await WithDeadline(web.EnsureCoreWebView2Async(options), 15000, closed.Token);
                var core = web.CoreWebView2;
                Configure(core, IsLoginPage, (address, popup) =>
                {
                    failure = "Плеер заблокировал переход на неподдерживаемую страницу входа Google.";
                    showStatus(failure);
                    string host = AllowedHost(address);
                    Station.Log("YouTube: вход Google — заблокирован переход (" +
                        (popup ? "новое окно" : "страница") + ", " +
                        (host.Length == 0 ? "адрес вне разрешённого HTTPS" : host) + ").");
                });
                core.NavigationStarting += (s, e) =>
                {
                    if (e.Cancel) return;
                    failure = null;
                    musicLoaded = false;
                    if (IsMusicPage(e.Uri)) showStatus("Открываю YouTube Music после входа…");
                };
                core.NavigationCompleted += (s, e) =>
                {
                    if (e.IsSuccess)
                    {
                        musicLoaded = IsMusicPage(core.Source);
                        showStatus(musicLoaded ? "Проверяю вход в YouTube Music…" :
                            "Завершите вход на странице Google. Когда откроется YouTube Music, плеер проверит аккаунт.");
                        return;
                    }
                    if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                    failure = "Не удалось загрузить страницу входа. Закройте окно и попробуйте ещё раз.";
                    showStatus(failure);
                    Station.Log("YouTube: вход Google — ошибка страницы: " + e.WebErrorStatus + ", HTTP " + e.HttpStatusCode);
                };
                core.WebResourceResponseReceived += (s, e) =>
                {
                    int status = e.Response.StatusCode;
                    if ((status == 429 || status >= 500) &&
                        AllowedHost(e.Request.Uri) == "accounts.google.com" && accountErrors.Add(status))
                        Station.Log("YouTube: страница аккаунта Google — HTTP " + status);
                };
                core.Navigate(LoginUrl);
                while (true)
                {
                    await Task.Delay(750, closed.Token);
                    if (!IsMusicPage(core.Source)) continue;
                    string logged = await WithDeadline(core.ExecuteScriptAsync("window.ytcfg?.get('LOGGED_IN') === true"), 5000, closed.Token);
                    if (logged != "true" || await Session(core, closed.Token) == null) continue;
                    File.WriteAllText(marker, "connected");
                    Connected = true;
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                if (!token.IsCancellationRequested && window.IsVisible)
                {
                    Station.Log("YouTube: вход Google — тайм-аут, страница YouTube Music " +
                        (musicLoaded ? "открылась." : "не открылась."));
                    throw new TimeoutException(failure ?? (musicLoaded ?
                        "YouTube Music открылся, но плеер не получил подтверждение входа." :
                        "Google не завершил вход за пять минут. Попробуйте ещё раз."));
                }
                throw;
            }
            finally { if (window.IsVisible) window.Close(); }
        }
    }

    public async Task<YouTubeCatalogPage> Browse(YouTubeCatalogItem entry, string more, CancellationToken token)
    {
        CoreWebView2 core = await SessionCore(token);
        YouTubeMusicSession session = await Session(core, token);
        if (session == null)
        {
            Connected = false;
            if (File.Exists(marker)) File.Delete(marker);
            throw new InvalidDataException("Сессия YouTube Music истекла. Войдите в Google ещё раз.");
        }
        return await YouTubeCatalog.Browse(entry, more, token, session);
    }

    public async Task Disconnect()
    {
        var core = await SessionCore(CancellationToken.None);
        core.CookieManager.DeleteAllCookies();
        if (File.Exists(marker)) File.Delete(marker);
        Connected = false;
    }

    async Task<CoreWebView2> SessionCore(CancellationToken token)
    {
        if (sessionView == null)
        {
            sessionView = new WebView2CompositionControl
            {
                Width = 1, Height = 1, IsHitTestVisible = false, Focusable = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            };
            host.Children.Insert(0, new Border
            {
                Opacity = 0, Child = sessionView, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            });
        }
        if (sessionView.CoreWebView2 == null)
        {
            var env = await WithDeadline(EnvironmentForAccount(), 15000, token);
            await WithDeadline(sessionView.EnsureCoreWebView2Async(env), 15000, token);
            Configure(sessionView.CoreWebView2, IsMusicPage);
        }
        return sessionView.CoreWebView2;
    }

    static async Task<YouTubeMusicSession> Session(CoreWebView2 core, CancellationToken token)
    {
        // WebView2 сам выбирает cookies по адресу запроса. Они передаются только обратно на этот origin.
        var cookies = await WithDeadline(core.CookieManager.GetCookiesAsync(BrowseUrl), 5000, token);
        var available = cookies.Where(c => c.IsSession || c.Expires > DateTime.UtcNow).ToList();
        var key = available.FirstOrDefault(c => c.Name == "SAPISID") ??
            available.FirstOrDefault(c => c.Name == "__Secure-3PAPISID");
        if (key == null || string.IsNullOrEmpty(key.Value)) return null;
        string time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        string digest;
        using (var sha = SHA1.Create())
            digest = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(time + " " + key.Value + " " + YouTubeCatalog.Site)))
                .Replace("-", "").ToLowerInvariant();
        string header = string.Join("; ", available.Select(c => c.Name + "=" + c.Value));
        return new YouTubeMusicSession(header, "SAPISIDHASH " + time + "_" + digest);
    }

    static void Configure(CoreWebView2 core, Func<string, bool> allowed, Action<string, bool> rejected = null)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.NavigationStarting += (s, e) =>
        {
            if (allowed(e.Uri)) return;
            e.Cancel = true;
            if (rejected != null) rejected(e.Uri, false);
        };
        core.NewWindowRequested += (s, e) =>
        {
            e.Handled = true;
            if (allowed(e.Uri)) core.Navigate(e.Uri);
            else if (rejected != null) rejected(e.Uri, true);
        };
        core.DownloadStarting += (s, e) => e.Cancel = true;
    }

    static bool IsMusicPage(string value) { return AllowedHost(value) == "music.youtube.com"; }

    static bool IsLoginPage(string value)
    {
        string host = AllowedHost(value);
        // После проверки аккаунта Google вызывает этот адрес, чтобы завершить вход на стороне YouTube.
        if (host == "accounts.youtube.com") return new Uri(value).AbsolutePath == "/accounts/SetSID";
        return host == "music.youtube.com" || host == "www.youtube.com" || host == "accounts.google.com" ||
            host == "myaccount.google.com" || host == "consent.google.com" || host == "consent.youtube.com";
    }

    static string AllowedHost(string value)
    {
        Uri url;
        return Uri.TryCreate(value, UriKind.Absolute, out url) && url.Scheme == "https" && url.IsDefaultPort &&
            url.UserInfo.Length == 0 ? url.Host : "";
    }

    static async Task WithDeadline(Task task, int milliseconds, CancellationToken token)
    {
        if (await Task.WhenAny(task, Task.Delay(milliseconds, token)) != task)
        {
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("Окно YouTube Music не ответило вовремя.");
        }
        token.ThrowIfCancellationRequested();
        await task;
    }

    static async Task<T> WithDeadline<T>(Task<T> task, int milliseconds, CancellationToken token)
    {
        await WithDeadline((Task)task, milliseconds, token);
        return await task;
    }
}
