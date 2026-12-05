using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

sealed partial class PlayerWindow
{
    static readonly Color YouTubeRed = Color.FromRgb(0xD6, 0x32, 0x40);
    static readonly Color YouTubeDark = Color.FromRgb(0x79, 0x1C, 0x29);
    const int YouTubePageSize = 75;
    YouTubeLibrary youtubeLibrary;
    YouTubePlaylist youtubePlaylist;
    EmbeddedYouTube youtubePlayer;
    Border youtubeDock, youtubeSlot, youtubeExpandClip, youtubeCollapseClip;
    StackPanel youtubeRows;
    TextBlock youtubeStatus, youtubeDockStatus, youtubeDockTitle;
    readonly List<Tuple<Border, string>> youtubeCovers = new List<Tuple<Border, string>>();
    bool youtubeClipExpanded;
    bool youtubePlaylists, youtubeImporting, youtubeStayLocal;
    string youtubeFilter = "", youtubeMessage = "";
    int youtubeLimit = YouTubePageSize;

    UIElement YouTubePage()
    {
        if (youtubeLibrary == null) youtubeLibrary = YouTubeLibrary.Load();
        YouTubeCatalog.LoadAuth();
        if (YouTubeCatalog.SignedIn && youtubeCatalog == null && !youtubeStayLocal && youtubeFilter.Length == 0 && !youtubePlaylists && youtubePlaylist == null)
            youtubeCatalog = new CatalogView { Entry = new YouTubeCatalogItem(YouTubeCatalogKind.Playlist, "FEmusic_liked_videos", "Понравившиеся", "", ""), Query = "" };
        var body = new StackPanel();
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        tools.Children.Add(Pill("Включить по ссылке", LinkGlyph, true, PlayYouTubeClipboard));
        tools.Children.Add(Pill("Импорт Takeout", FolderGlyph, false, ImportYouTube));
        if (!YouTubeCatalog.SignedIn)
            tools.Children.Add(Pill("Войти в Google", UserGlyph, false, LoginYouTubeGoogle));
        else
            tools.Children.Add(Pill("Выйти из Google", UserGlyph, false, LogoutYouTubeGoogle));
        body.Children.Add(tools);

        youtubeStatus = Paragraph(youtubeMessage);
        youtubeStatus.Visibility = youtubeMessage.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        body.Children.Add(youtubeStatus);
        youtubeRows = new StackPanel();
        body.Children.Add(youtubeRows);
        if (youtubeCatalog != null && youtubeCatalog.Items.Count == 0 && !youtubeCatalog.Loading && youtubeCatalog.Error.Length == 0)
            LoadYouTubeCatalog(false);
        else
            DrawYouTubeLibrary();
        return body;
    }

    UIElement YouTubeDock()
    {
        var dock = new Grid();
        dock.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dock.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        youtubeSlot = new Border();
        youtubeSlot.SizeChanged += (s, e) => UpdateYouTubeVisibility();
        dock.Children.Add(youtubeSlot);

        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 8, 4, 8) };
        details.Children.Add(Ui.Label(YouTubeMusic.Name, 12, Ui.Faint, FontWeights.Normal, Ui.Text));
        youtubeDockTitle = Ui.Label("", 15, Ui.White, FontWeights.SemiBold, Ui.Text);
        youtubeDockTitle.Margin = new Thickness(0, 4, 0, 8);
        details.Children.Add(youtubeDockTitle);
        youtubeExpandClip = Pill("Развернуть клип", "", false, () => SetYouTubeClipExpanded(true));
        youtubeCollapseClip = Pill("Свернуть клип", "", false, () => SetYouTubeClipExpanded(false));
        youtubeExpandClip.HorizontalAlignment = youtubeCollapseClip.HorizontalAlignment = HorizontalAlignment.Left;
        details.Children.Add(youtubeExpandClip);
        details.Children.Add(youtubeCollapseClip);
        youtubeDockStatus = Ui.Label("", 12, Ui.Faint, FontWeights.Normal, Ui.Text);
        youtubeDockStatus.TextWrapping = TextWrapping.Wrap;
        youtubeDockStatus.Margin = new Thickness(0, 8, 0, 0);
        details.Children.Add(youtubeDockStatus);
        Grid.SetColumn(details, 1);
        dock.Children.Add(details);

        youtubeDock = new Border
        {
            Child = dock, Background = PanelBack, BorderBrush = Edge(), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(10, 8, 10, 8), Visibility = Visibility.Collapsed, ClipToBounds = true
        };
        return youtubeDock;
    }

    void AttachYouTubeView()
    {
        youtubeSlot.Child = youtubePlayer != null ? youtubePlayer.View : null;
        SetYouTubeClipExpanded(youtubePlayer != null && youtubeClipExpanded);
        if (youtubeClipButton != null) youtubeClipButton.Visibility = youtubePlayer != null ? Visibility.Visible : Visibility.Collapsed;
    }

    void SetYouTubeClipExpanded(bool expanded)
    {
        youtubeClipExpanded = expanded;
        youtubeExpandClip.Visibility = Visibility.Collapsed;
        youtubeCollapseClip.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        youtubeDock.Visibility = youtubePlayer != null ? Visibility.Visible : Visibility.Collapsed;
        if (expanded)
        {
            youtubeDock.Height = double.NaN;
            youtubeDock.Margin = new Thickness(0, 8, 0, 0);
            youtubeDock.Padding = new Thickness(10, 8, 10, 8);
            youtubeDock.BorderThickness = new Thickness(1);
            youtubeDock.Opacity = 1;
            youtubeDock.IsHitTestVisible = true;
        }
        else
        {
            youtubeDock.Height = 0;
            youtubeDock.Margin = new Thickness(0);
            youtubeDock.Padding = new Thickness(0);
            youtubeDock.BorderThickness = new Thickness(0);
            youtubeDock.Opacity = 0;
            youtubeDock.IsHitTestVisible = false;
        }
        if (youtubeClipButton != null)
        {
            youtubeClipButton.Visibility = youtubePlayer != null ? Visibility.Visible : Visibility.Collapsed;
            youtubeClipButton.GlyphBrush = expanded ? Gold : Ui.Dim;
        }
        if (youtubePlayer == null) return;
        youtubePlayer.View.Width = expanded ? double.NaN : 220;
        youtubePlayer.View.Height = expanded ? 284 : 200;
        ((Grid)youtubeDock.Child).ColumnDefinitions[0].Width = expanded ? Star(2) : GridLength.Auto;
    }

    void ShowYouTubeDock()
    {
        Snapshot track = YouTubeSnapshot();
        if (track != null) youtubeDockTitle.Text = track.Title;
    }

    UIElement YouTubeRow(string glyph, string title, string artist, string cover, Action action)
    {
        var picture = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(7), Background = TileBack,
            Margin = new Thickness(6, 3, 8, 3),
            Child = Centered(Ui.Label(glyph, 13, Ui.White, FontWeights.Normal, Ui.Icons))
        };
        if (YouTubeMusic.CoverUrl(cover)) youtubeCovers.Add(Tuple.Create(picture, cover));
        return MenuRow(glyph, title, artist, action, false, picture);
    }

    void LoadYouTubeCovers()
    {
        if (view != "ytm" || youtubeRows == null || !youtubeRows.IsVisible) return;
        for (int i = youtubeCovers.Count - 1; i >= 0; i--)
        {
            var item = youtubeCovers[i];
            Border picture = item.Item1;
            if (picture.ActualHeight <= 0) continue;
            double y = picture.TranslatePoint(new Point(), page).Y;
            if (y + picture.ActualHeight <= 0 || y >= page.ViewportHeight) continue;
            youtubeCovers.RemoveAt(i);
            Action<ImageSource> show = image =>
            {
                picture.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                picture.Child = null;
            };
            string url = item.Item2;
            ImageSource known = Thumbs.Get(url, () => Station.YouTubeCover(url), show);
            if (known != null) show(known);
        }
    }

    void AddYouTubeTracks(List<YouTubeTrack> tracks, int limit)
    {
        for (int i = 0; i < Math.Min(tracks.Count, limit); i++)
        {
            int index = i;
            YouTubeTrack track = tracks[i];
            string cover = YouTubeMusic.CoverUrl(track.Cover) ? track.Cover : YouTubeMusic.VideoCover(track.Id);
            youtubeRows.Children.Add(YouTubeRow(Ui.Play, track.Title, track.Artist, cover, () => PlayYouTube(tracks, index, "")));
        }
    }

    void DrawYouTubeLibrary()
    {
        if (youtubeRows == null) return;
        youtubeCovers.Clear();
        youtubeRows.Children.Clear();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(LoadYouTubeCovers));
        YouTubeCatalogItem entry = youtubeCatalog == null ? null : youtubeCatalog.Entry;
        string label = youtubeCatalog == null ? "Медиатека" : entry == null ? "Поиск · YouTube Music" : YouTubeMusic.Name;
        string title = youtubeCatalog == null ? YouTubeMusic.Name : entry == null ? "«" + youtubeCatalog.Query + "»" : entry.Title;
        if (heading.Text != title || kindText.Text != label)
            Head(label, title, Ui.Play, YouTubeRed, YouTubeDark);
        if (youtubeCatalog != null) { DrawYouTubeCatalog(); return; }
        if (youtubeLibrary.Tracks.Count == 0)
        {
            if (YouTubeCatalog.SignedIn)
            {
                var googleTabs = new WrapPanel { Margin = new Thickness(0, 4, 0, 12) };
                googleTabs.Children.Add(Chip("Понравившиеся", false, () => OpenYouTubeBrowse("FEmusic_liked_videos", "Понравившиеся", YouTubeCatalogKind.Playlist)));
                googleTabs.Children.Add(Chip("Плейлисты", false, () => OpenYouTubeBrowse("FEmusic_liked_playlists", "Плейлисты", YouTubeCatalogKind.Artist)));
                googleTabs.Children.Add(Chip("Подборки", false, () => OpenYouTubeBrowse("FEmusic_home", "Подборки", YouTubeCatalogKind.Artist)));
                youtubeRows.Children.Add(googleTabs);
            }
            youtubeRows.Children.Add(Paragraph("Введите исполнителя или трек в поиске вверху. Свои песни и плейлисты можно импортировать из Google Takeout."));
            return;
        }

        var tabs = new WrapPanel { Margin = new Thickness(0, 4, 0, 12) };
        if (YouTubeCatalog.SignedIn)
        {
            tabs.Children.Add(Chip("Понравившиеся", false, () => OpenYouTubeBrowse("FEmusic_liked_videos", "Понравившиеся", YouTubeCatalogKind.Playlist)));
            tabs.Children.Add(Chip("Плейлисты Google", false, () => OpenYouTubeBrowse("FEmusic_liked_playlists", "Плейлисты", YouTubeCatalogKind.Artist)));
            tabs.Children.Add(Chip("Подборки", false, () => OpenYouTubeBrowse("FEmusic_home", "Подборки", YouTubeCatalogKind.Artist)));
        }
        bool songsSelected = !youtubePlaylists && youtubePlaylist == null && youtubeFilter.Length == 0;
        tabs.Children.Add(Chip("Импорт · Песни", songsSelected, () => SelectYouTube(false, null, "")));
        tabs.Children.Add(Chip("Импорт · Плейлисты", youtubePlaylists, () => SelectYouTube(true, null, "")));
        youtubeRows.Children.Add(tabs);
        if (youtubePlaylists)
        {
            foreach (YouTubePlaylist list in youtubeLibrary.Playlists)
                youtubeRows.Children.Add(MenuRow(ListGlyph, list.Name, Count(list.Ids.Count), () => SelectYouTube(false, list, ""), false));
            if (youtubeLibrary.Playlists.Count == 0) youtubeRows.Children.Add(Paragraph("В импорте пока нет плейлистов."));
            return;
        }

        List<YouTubeTrack> tracks = youtubeLibrary.Tracks;
        if (youtubePlaylist != null)
        {
            var byId = new Dictionary<string, YouTubeTrack>(StringComparer.Ordinal);
            foreach (YouTubeTrack track in tracks) byId[track.Id] = track;
            tracks = youtubePlaylist.Ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            youtubeRows.Children.Add(Paragraph(youtubePlaylist.Name));
            if (tracks.Count > 0)
                youtubeRows.Children.Add(Pill("Слушать плейлист", Ui.Play, true, () => PlayYouTube(tracks, 0, "")));
        }
        else if (youtubeFilter.Length > 0)
        {
            tracks = tracks.Where(t => Has(t.Title, youtubeFilter) || Has(t.Artist, youtubeFilter)).ToList();
            youtubeRows.Children.Add(Paragraph("Поиск по импорту · " + youtubeFilter));
        }

        AddYouTubeTracks(tracks, youtubeLimit);
        if (tracks.Count == 0) youtubeRows.Children.Add(Paragraph("Треки не найдены."));
        if (tracks.Count > youtubeLimit)
            youtubeRows.Children.Add(Pill("Показать ещё", AddGlyph, false, () => { youtubeLimit += YouTubePageSize; KeepPage(DrawYouTubeLibrary); }));
    }

    void SelectYouTube(bool playlists, YouTubePlaylist list, string filter)
    {
        ClearYouTubeCatalog();
        youtubePlaylists = playlists;
        youtubePlaylist = list;
        youtubeFilter = filter;
        youtubeLimit = YouTubePageSize;
        if (view == "ytm") { SyncYouTubeSearchText(); DrawYouTubeLibrary(); }
        else Go("ytm");
    }

    async void ImportYouTube()
    {
        if (youtubeImporting) return;
        var dialog = new OpenFileDialog
        {
            Title = "Импорт медиатеки YouTube",
            Filter = "Google Takeout (*.zip;*.csv)|*.zip;*.csv"
        };
        if (dialog.ShowDialog(this) != true) return;
        youtubeImporting = true;
        SetYouTubeStatus("Читаю медиатеку…");
        try
        {
            string input = dialog.FileName;
            youtubeLibrary = await Task.Run(() => YouTubeLibrary.Import(input));
            youtubePlaylist = null;
            SetYouTubeStatus("Импортировано · " + Count(youtubeLibrary.Tracks.Count));
            if (view == "ytm") DrawYouTubeLibrary();
        }
        catch (Exception e)
        {
            Station.Log("YouTube: импорт — " + e.GetType().Name);
            SetYouTubeStatus(e is System.IO.InvalidDataException ? e.Message : "Не удалось прочитать архив YouTube.");
        }
        finally { youtubeImporting = false; }
    }

    void PlayYouTubeClipboard()
    {
        string input;
        try { input = Clipboard.GetText(); }
        catch { Toast("Буфер обмена занят — попробуйте ещё раз", false); return; }
        Uri url = YouTubeMusic.Link(input);
        if (url == null) { Toast("Скопируйте ссылку на трек или плейлист YouTube", false); return; }
        OpenYouTubeLink(url);
    }

    void OpenYouTubeLink(Uri url)
    {
        string video = YouTubeMusic.VideoId(url);
        var tracks = new List<YouTubeTrack>();
        if (YouTubeMusic.IsVideoId(video)) tracks.Add(new YouTubeTrack { Id = video, Title = video });
        PlayYouTube(tracks, 0, YouTubeMusic.PlaylistId(url));
    }

    async void PlayYouTube(IList<YouTubeTrack> tracks, int index, string playlist)
    {
        activeSourceView = "ytm";
        activeWaveId = "";
        if (view != "ytm") Go("ytm");
        try
        {
            if (youtubePlayer != null && youtubePlayer.Failed)
            {
                youtubeSlot.Child = null;
                youtubePlayer.Dispose();
                youtubePlayer = null;
            }
            bool create = youtubePlayer == null;
            if (create)
            {
                youtubePlayer = new EmbeddedYouTube(SetYouTubeStatus, YouTubeBeganPlaying);
                youtubePlayer.View.IsVisibleChanged += (s, e) => UpdateYouTubeVisibility();
                AttachYouTubeView();
            }
            YouTubeTrack selected = index >= 0 && index < tracks.Count ? tracks[index] : null;
            SetYouTubeClipExpanded(selected != null && selected.IsClip);
            youtubeDockTitle.Text = selected == null ? "" : selected.Title;
            SetYouTubeStatus(create ? "Открываю проигрыватель YouTube…" : "");
            youtubeDock.UpdateLayout();
            UpdateYouTubeVisibility();
            youtubePlayer.Load(tracks, index, playlist);
            if (create) await youtubePlayer.Initialize();
        }
        catch (Exception e)
        {
            if (youtubePlayer != null) youtubePlayer.Dispose();
            youtubePlayer = null;
            AttachYouTubeView();
            Station.Log("YouTube: WebView2 — " + e.GetType().Name + ": " + e.Message);
            SetYouTubeStatus(e.GetType().Name == "WebView2RuntimeNotFoundException"
                ? "Для встроенного проигрывателя нужен Microsoft Edge WebView2 Runtime."
                : "Не удалось открыть встроенный проигрыватель. Откройте трек ещё раз.");
        }
    }

    void YouTubeBeganPlaying()
    {
        PauseOwn();
        activeSourceView = "ytm";
        activeWaveId = "";
        if (Sources.Choice != YouTubeMusic.Source) Choose(YouTubeMusic.Source);
    }

    void SetYouTubeStatus(string text)
    {
        youtubeMessage = text;
        youtubeDockStatus.Text = youtubePlayer == null || youtubeImporting ? "" : text;
        if (youtubeStatus == null) return;
        youtubeStatus.Text = text;
        youtubeStatus.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateYouTubeVisibility()
    {
        if (youtubePlayer == null) return;
        bool shown = IsVisible && WindowState != WindowState.Minimized && youtubeSlot.IsVisible &&
            youtubeSlot.ActualWidth >= 200 && youtubeSlot.ActualHeight >= 200;
        youtubePlayer.SetVisible(shown);
    }

    void PauseYouTube()
    {
        Snapshot track = YouTubeSnapshot();
        if (track != null && track.Playing) youtubePlayer.Command("pause", 0);
    }

    public Snapshot YouTubeSnapshot() { return youtubePlayer == null ? null : youtubePlayer.Current; }

    public void YouTubeCommand(string command, double value)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => YouTubeCommand(command, value)));
            return;
        }

        if (youtubePlayer == null) return;
        youtubePlayer.Command(command, value);
    }

    void OpenYouTubeBrowse(string browseId, string title, YouTubeCatalogKind kind)
    {
        youtubeStayLocal = false;
        ClearYouTubeCatalog();
        youtubeCatalog = new CatalogView { Entry = new YouTubeCatalogItem(kind, browseId, title, "", ""), Query = "" };
        if (view != "ytm") Go("ytm");
        else page.ScrollToTop();
        LoadYouTubeCatalog(false);
    }

    async void LoginYouTubeGoogle()
    {
        var win = new Window
        {
            Title = "Вход в аккаунт Google",
            Width = 460, Height = 640,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x1C))
        };
        var host = new Grid();
        var web = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.FromArgb(20, 22, 28) };
        var splash = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x1C)), Visibility = Visibility.Collapsed };
        splash.Children.Add(Centered(Ui.Label("Подключаю аккаунт Google…", 15, Ui.White, FontWeights.SemiBold, Ui.Text)));
        host.Children.Add(web);
        host.Children.Add(splash);
        win.Content = host;
        bool done = false;
        win.Closed += (s, e) => { try { web.Dispose(); } catch { } };
        win.Show();
        try
        {
            var env = await EmbeddedYouTube.GetEnvironmentAsync();
            if (!win.IsVisible) return;
            await web.EnsureCoreWebView2Async(env);
            if (!win.IsVisible) return;
            var core = web.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationStarting += (s, e) =>
            {
                if (e.Uri != null && e.Uri.StartsWith("https://music.youtube.com", StringComparison.OrdinalIgnoreCase))
                    splash.Visibility = Visibility.Visible;
            };
            core.NavigationCompleted += async (s, e) =>
            {
                if (done) return;
                string url = core.Source ?? "";
                if (!url.StartsWith("https://music.youtube.com", StringComparison.OrdinalIgnoreCase)) return;
                // после входа куки могут появиться на мгновение позже самой страницы — пробуем несколько раз
                for (int i = 0; i < 6 && !done; i++)
                {
                    if (await EmbeddedYouTube.SyncCookiesAsync(core))
                    {
                        done = true;
                        youtubeStayLocal = false;
                        Toast("Аккаунт Google подключён", true);
                        win.Close();
                        OpenYouTubeBrowse("FEmusic_liked_videos", "Понравившиеся", YouTubeCatalogKind.Playlist);
                        return;
                    }
                    await Task.Delay(500);
                }
                splash.Visibility = Visibility.Collapsed;
            };
            core.Navigate("https://accounts.google.com/ServiceLogin?service=youtube&continue=https://music.youtube.com/");
        }
        catch (Exception ex)
        {
            Station.Log("YouTube: вход Google — " + ex.GetType().Name + ": " + ex.Message);
            Toast("Не удалось открыть окно входа Google", false);
            try { win.Close(); } catch { }
        }
    }

    async void LogoutYouTubeGoogle()
    {
        YouTubeCatalog.SetAuth("", "");
        youtubeStayLocal = false;
        ClearYouTubeCatalog();
        try
        {
            if (youtubePlayer != null && youtubePlayer.View.CoreWebView2 != null)
                youtubePlayer.View.CoreWebView2.CookieManager.DeleteAllCookies();
            else
            {
                var env = await EmbeddedYouTube.GetEnvironmentAsync();
                var tmp = new WebView2CompositionControl();
                await tmp.EnsureCoreWebView2Async(env);
                tmp.CoreWebView2.CookieManager.DeleteAllCookies();
                tmp.Dispose();
            }
        }
        catch { }
        Toast("Вышли из аккаунта Google", true);
        if (view == "ytm") Go("ytm");
    }
}
