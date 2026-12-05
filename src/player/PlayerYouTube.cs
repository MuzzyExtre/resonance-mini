using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

sealed partial class PlayerWindow
{
    static readonly Color YouTubeRed = Color.FromRgb(0xD6, 0x32, 0x40);
    static readonly Color YouTubeDark = Color.FromRgb(0x79, 0x1C, 0x29);
    StackPanel youtubePage;
    Uri youtubeSection = YouTubeSession.Songs, youtubePending;
    string youtubeTitle = "Мои песни", youtubeError;
    List<YouTubeItem> youtubeItems;
    int youtubeRequest;
    bool youtubeConnected, youtubeSigned, youtubePrepared, youtubeLoading, youtubeMore, youtubePlayingRequest;

    UIElement YouTubePage()
    {
        youtubePage = new StackPanel();
        DrawYouTube();
        if (youtubeConnected && youtubeSigned && youtubeItems == null && !youtubeLoading && youtubeError == null)
            ReadYouTube(false);
        return youtubePage;
    }

    async void RefreshYouTube()
    {
        await YouTubeSession.Poll();
        OnYouTubeUi(RefreshYouTubeState);
    }

    void OnYouTubeUi(Action action)
    {
        if (Dispatcher.CheckAccess()) action();
        else if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(action);
    }

    void RefreshYouTubeState()
    {
        bool connected = YouTubeBridge.Connected, signedIn = YouTubeSession.SignedIn;
        if (connected == youtubeConnected && signedIn == youtubeSigned) return;
        youtubeConnected = connected;
        youtubeSigned = signedIn;
        youtubeItems = null;
        youtubeError = null;
        youtubeLoading = false;
        youtubeRequest++;
        if (view == "ytm" && youtubePage != null)
        {
            if (signedIn) ReadYouTube(false);
            else DrawYouTube();
        }
    }

    void DrawYouTube()
    {
        youtubePage.Children.Clear();
        if (!youtubeConnected)
        {
            youtubePage.Children.Add(Paragraph("Подключите расширение Resonance в Chrome или Edge, чтобы открыть свою медиатеку."));
            youtubePage.Children.Add(Pill("Подготовить расширение", LinkGlyph, true, PrepareYouTube));
            if (youtubePrepared)
                youtubePage.Children.Add(Paragraph("Откройте chrome://extensions или edge://extensions. Включите режим разработчика, выберите «Загрузить распакованное расширение» и укажите открытую папку. Нажмите значок Resonance в браузере."));
            return;
        }
        if (!youtubeSigned)
        {
            youtubePage.Children.Add(Paragraph("Войдите в Google в подключённом браузере. Здесь появятся ваши песни и плейлисты."));
            youtubePage.Children.Add(Pill("Войти в Google", UserGlyph, true, SignInYouTube));
            return;
        }

        WrapPanel tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        tabs.Children.Add(Chip("Мои песни", youtubeSection == YouTubeSession.Songs, () => BrowseYouTube(YouTubeSession.Songs, "Мои песни")));
        tabs.Children.Add(Chip("Мне нравится", youtubeSection == YouTubeSession.Liked, () => BrowseYouTube(YouTubeSession.Liked, "Мне нравится")));
        tabs.Children.Add(Chip("Плейлисты", youtubeSection == YouTubeSession.Playlists, () => BrowseYouTube(YouTubeSession.Playlists, "Плейлисты")));
        youtubePage.Children.Add(tabs);
        if (youtubePending != null)
            youtubePage.Children.Add(Pill("Включить по ссылке", Ui.Play, true, () => PlayYouTube(youtubePending)));
        YouTubeItem firstSong = youtubeItems != null && youtubeSection.AbsolutePath == "/playlist"
            ? youtubeItems.Find(item => !item.Playlist) : null;
        if (firstSong != null)
            youtubePage.Children.Add(Pill("Слушать плейлист", Ui.Play, true, () => PlayYouTube(firstSong.Url)));
        TextBlock heading = Ui.Label(youtubeTitle, 18, Ui.White, FontWeights.Bold, Ui.Display);
        heading.Margin = new Thickness(0, 12, 0, 8);
        youtubePage.Children.Add(heading);
        if (youtubeItems != null)
            foreach (YouTubeItem item in youtubeItems) youtubePage.Children.Add(YouTubeRow(item));
        if (youtubeLoading) youtubePage.Children.Add(Paragraph("Загружаю…"));
        else if (youtubeError != null)
        {
            youtubePage.Children.Add(Paragraph(youtubeError));
            youtubePage.Children.Add(Pill("Повторить", AgainGlyph, false, () => ReadYouTube(false)));
        }
        else if (youtubeItems != null && youtubeItems.Count == 0) youtubePage.Children.Add(Paragraph("Здесь пока пусто."));
        else if (youtubeMore) youtubePage.Children.Add(Pill("Показать ещё", AddGlyph, false, () => ReadYouTube(true)));
    }

    UIElement YouTubeRow(YouTubeItem item)
    {
        Action open = item.Playlist ? (Action)(() => BrowseYouTube(item.Url, item.Title)) : () => PlayYouTube(item.Url);
        return MenuRow(item.Playlist ? ListGlyph : Ui.Play, item.Title, item.Artist, open, false);
    }

    void PrepareYouTube()
    {
        try
        {
            YouTubeBridge.Register();
            youtubePrepared = true;
            Process.Start("explorer.exe", "\"" + YouTubeBridge.ExtensionFolder + "\"");
            DrawYouTube();
        }
        catch (Exception e)
        {
            Station.Log("YouTube Music: настройка расширения — " + e.GetType().Name);
            Toast("Не удалось подготовить расширение YouTube Music", false);
        }
    }

    async void SignInYouTube()
    {
        string error = YouTubeSession.Error(await YouTubeBridge.Request("signin"));
        if (error != null) Toast(error, false);
    }

    void BrowseYouTube(Uri url, string title)
    {
        youtubeSection = url;
        youtubeTitle = title;
        youtubeItems = null;
        youtubeError = null;
        youtubeMore = false;
        youtubeLoading = false;
        youtubeRequest++;
        if (view != "ytm") Go("ytm");
        else ReadYouTube(false);
    }

    async void ReadYouTube(bool more)
    {
        int mine = ++youtubeRequest;
        youtubeLoading = true;
        youtubeError = null;
        DrawYouTube();
        List<YouTubeItem> found = null;
        string error = null;
        try { found = await YouTubeSession.ReadLibrary(youtubeSection, more); }
        catch (Exception e) { error = e.Message; }

        OnYouTubeUi(() =>
        {
            if (mine != youtubeRequest) return;
            if (found != null)
            {
                if (more && youtubeItems != null)
                {
                    var seen = new HashSet<Uri>();
                    foreach (YouTubeItem item in youtubeItems) seen.Add(item.Url);
                    int previous = seen.Count;
                    foreach (YouTubeItem item in found)
                        if (seen.Add(item.Url)) youtubeItems.Add(item);
                    youtubeMore = seen.Count > previous;
                }
                else
                {
                    youtubeItems = found;
                    youtubeMore = found.Count > 0;
                }
            }
            youtubeError = error;
            youtubeLoading = false;
            if (view == "ytm") KeepPage(DrawYouTube);
        });
    }

    void OpenYouTubeLink(Uri url)
    {
        if (url.AbsolutePath == "/playlist") { BrowseYouTube(url, "Плейлист"); return; }
        if (url.AbsolutePath == "/search") { BrowseYouTube(url, "Поиск YouTube Music"); return; }
        if (url.AbsolutePath.StartsWith("/browse/", StringComparison.Ordinal)) { BrowseYouTube(url, "YouTube Music"); return; }
        if (url.AbsolutePath == "/watch")
        {
            if (YouTubeBridge.Connected && YouTubeSession.SignedIn) { PlayYouTube(url); return; }
            youtubePending = url;
        }
        Go("ytm");
    }

    async void PlayYouTube(Uri url)
    {
        if (url == null || youtubePlayingRequest) return;
        youtubePlayingRequest = true;
        try
        {
            string error = await YouTubeSession.Start(url);
            if (error != null)
            {
                Toast(error, false);
                if (YouTubeBridge.Connected) await YouTubeBridge.Request("focus");
                return;
            }
            youtubePending = null;
            PauseOwn();
            Choose(YouTubeMusic.Source);
            if (view == "ytm") KeepPage(DrawYouTube);
        }
        finally { youtubePlayingRequest = false; }
    }
}
