using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

sealed partial class PlayerWindow
{
    static readonly Color YouTubeRed = Color.FromRgb(0xD6, 0x32, 0x40);
    static readonly Color YouTubeDark = Color.FromRgb(0x79, 0x1C, 0x29);
    const int YouTubePageSize = 75;
    YouTubeLibrary youtubeLibrary;
    YouTubePlaylist youtubePlaylist;
    volatile EmbeddedYouTube youtubePlayer;
    Border youtubeDock, youtubeSlot, youtubeExpandClip, youtubeCollapseClip, youtubeDownloadAudio;
    Window youtubeMiniWindow;
    Border youtubeMiniSlot;
    RoundPlay youtubeMiniPlay;
    bool movingYouTubeView;
    StackPanel youtubeRows, youtubeTools;
    YouTubeAccount youtubeAccount;
    YouTubeWebAccount youtubeWebAccount;
    CancellationTokenSource googleConnect;
    TextBlock youtubeStatus, youtubeDockStatus, youtubeDockTitle, youtubeDockArtist;
    RoundPlay youtubeDockPlay;
    readonly List<Tuple<Border, string>> youtubeCovers = new List<Tuple<Border, string>>();
    bool youtubeClipExpanded;
    bool youtubePlaylists, youtubeImporting;
    string youtubeFilter = "", youtubeMessage = "";
    int youtubeLimit = YouTubePageSize;

    UIElement YouTubePage()
    {
        if (youtubeLibrary == null) youtubeLibrary = YouTubeLibrary.Load();
        var body = new StackPanel();
        youtubeTools = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        if (youtubeAccount == null) youtubeAccount = YouTubeAccount.Load();
        if (youtubeWebAccount == null) youtubeWebAccount = new YouTubeWebAccount(rootGrid);
        body.Children.Add(youtubeTools);

        youtubeStatus = Paragraph(youtubeMessage);
        youtubeStatus.Visibility = youtubeMessage.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        body.Children.Add(youtubeStatus);
        youtubeRows = new StackPanel();
        body.Children.Add(youtubeRows);
        DrawYouTubeLibrary();
        return body;
    }

    void DrawYouTubeTools()
    {
        youtubeTools.Children.Clear();
        var actions = new WrapPanel();
        var library = new WrapPanel();
        actions.Children.Add(Pill("Включить по ссылке", LinkGlyph, true, PlayYouTubeClipboard));
        actions.Children.Add(Pill("Импорт Takeout", FolderGlyph, false, ImportYouTube));
        if (youtubeCatalog != null)
            library.Children.Add(Pill("Моя медиатека", FolderGlyph, false, () => SelectYouTube(false, null, "")));
        if (googleConnect != null)
            actions.Children.Add(Pill("Отменить вход", CloseGlyph, false, () => googleConnect.Cancel()));
        else if (youtubeAccount != null && youtubeAccount.Connected)
        {
            library.Children.Add(Pill("Мои плейлисты Google", ListGlyph, false, OpenGooglePlaylists));
            actions.Children.Add(Pill("Отключить Google", UserGlyph, false, DisconnectGoogle));
        }
        else if (youtubeAccount == null && youtubeWebAccount.Connected)
        {
            library.Children.Add(Pill("Плейлисты", ListGlyph, false,
                () => OpenWebLibrary("FEmusic_liked_playlists", "Плейлисты YouTube Music", YouTubeCatalogKind.Artist)));
            library.Children.Add(Pill("Сохранённые песни", Ui.Note, false,
                () => OpenWebLibrary("FEmusic_liked_videos", "Сохранённые песни", YouTubeCatalogKind.Playlist)));
            library.Children.Add(Pill("Понравившиеся", Ui.Heart, false,
                () => OpenWebLibrary("VLLM", "Понравившиеся", YouTubeCatalogKind.Playlist)));
            actions.Children.Add(Pill("Войти заново", UserGlyph, false, ConnectGoogle));
            actions.Children.Add(Pill("Отключить Google", CloseGlyph, false, DisconnectGoogle));
        }
        else actions.Children.Add(Pill("Войти в Google", UserGlyph, false, ConnectGoogle));
        AddYouTubeButtons(youtubeTools, library);
        AddYouTubeButtons(youtubeTools, actions);
    }

    static void AddYouTubeButtons(Panel parent, WrapPanel buttons)
    {
        if (buttons.Children.Count == 0) return;
        foreach (FrameworkElement button in buttons.Children)
            button.Margin = new Thickness(0, 0, 8, 8);
        parent.Children.Add(buttons);
    }

    async void ConnectGoogle()
    {
        if (googleConnect != null) return;
        var request = new CancellationTokenSource();
        googleConnect = request;
        DrawYouTubeTools();
        SetYouTubeStatus(youtubeAccount == null ? "Открываю окно входа Google…" : "Подтвердите доступ в открывшемся браузере.");
        try
        {
            if (youtubeAccount == null) await youtubeWebAccount.Connect(this, SetYouTubeStatus, request.Token);
            else await youtubeAccount.Connect(request.Token);
            SetYouTubeStatus("");
            if (view == "ytm")
            {
                if (youtubeAccount == null)
                    OpenWebLibrary("FEmusic_liked_playlists", "Плейлисты YouTube Music", YouTubeCatalogKind.Artist);
                else OpenGooglePlaylists();
            }
        }
        catch (OperationCanceledException)
        {
            SetYouTubeStatus(youtubeAccount != null && !request.IsCancellationRequested
                ? "Google не ответил вовремя. Попробуйте ещё раз." : "");
        }
        catch (TimeoutException ex) { SetYouTubeStatus(ex.Message); }
        catch (System.IO.InvalidDataException ex) { SetYouTubeStatus(ex.Message); }
        catch (Exception ex)
        {
            Station.Log("YouTube: подключение Google — " + ex.GetType().Name);
            SetYouTubeStatus("Не удалось подключить Google.");
        }
        finally
        {
            googleConnect = null;
            request.Dispose();
            DrawYouTubeTools();
        }
    }

    async void DisconnectGoogle()
    {
        CancelYouTubeCatalog();
        try
        {
            if (youtubeAccount == null) await youtubeWebAccount.Disconnect();
            else await youtubeAccount.Disconnect();
            SetYouTubeStatus("");
            if (youtubeCatalog != null && youtubeCatalog.Account) SelectYouTube(false, null, "");
            DrawYouTubeTools();
        }
        catch (Exception ex)
        {
            Station.Log("YouTube: отключение Google — " + ex.GetType().Name);
            SetYouTubeStatus("Не удалось отключить Google.");
        }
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
        details.Children.Add(Ui.Label(YouTubeMusic.Name, 12, Ui.Faint, FontWeights.SemiBold, Ui.Text));
        youtubeDockTitle = Ui.Label("", 17, Ui.White, FontWeights.SemiBold, Ui.Text);
        youtubeDockTitle.Margin = new Thickness(0, 4, 0, 2);
        details.Children.Add(youtubeDockTitle);
        youtubeDockArtist = Ui.Label("", 12.5, Ui.Dim, FontWeights.Normal, Ui.Text);
        youtubeDockArtist.Visibility = Visibility.Collapsed;
        details.Children.Add(youtubeDockArtist);
        var playback = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        youtubeDockPlay = new RoundPlay(36, Brushes.White, Ink) { Margin = new Thickness(0, 0, 8, 0) };
        Ui.Tip(youtubeDockPlay, "Воспроизвести или поставить на паузу");
        youtubeDockPlay.Click += () => YouTubeCommand("playpause", 0);
        playback.Children.Add(youtubeDockPlay);
        youtubeExpandClip = Pill("Развернуть клип", "", false, () => SetYouTubeClipExpanded(true));
        youtubeCollapseClip = Pill("Свернуть клип", "", false, () => SetYouTubeClipExpanded(false));
        playback.Children.Add(youtubeExpandClip);
        playback.Children.Add(youtubeCollapseClip);
        youtubeDownloadAudio = Pill("Скачать аудио", DownloadGlyph, false, DownloadCurrentYouTube);
        youtubeDownloadAudio.Visibility = Visibility.Collapsed;
        playback.Children.Add(youtubeDownloadAudio);
        playback.Children.Add(Pill("Закрыть видео", CloseGlyph, false, CloseYouTube));
        foreach (FrameworkElement button in playback.Children) button.Margin = new Thickness(0, 0, 8, 6);
        details.Children.Add(playback);
        youtubeDockStatus = Ui.Label("", 12, Ui.Faint, FontWeights.Normal, Ui.Text);
        youtubeDockStatus.TextWrapping = TextWrapping.Wrap;
        youtubeDockStatus.Margin = new Thickness(0, 8, 0, 0);
        youtubeDockStatus.Visibility = Visibility.Collapsed;
        details.Children.Add(youtubeDockStatus);
        Grid.SetColumn(details, 1);
        dock.Children.Add(details);

        youtubeDock = new Border
        {
            Child = dock, Background = PanelBack, BorderBrush = Edge(), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(10, 8, 10, 8), Visibility = Visibility.Collapsed
        };
        return youtubeDock;
    }

    void AttachYouTubeView()
    {
        youtubeSlot.Child = youtubePlayer != null && youtubeMiniWindow == null ? youtubePlayer.View : null;
        youtubeDock.Visibility = youtubePlayer == null ? Visibility.Collapsed : Visibility.Visible;
        youtubeClipButton.Visibility = youtubeDock.Visibility;
        SetYouTubeClipExpanded(youtubeClipExpanded);
    }

    void SetYouTubeClipExpanded(bool expanded)
    {
        youtubeClipExpanded = expanded;
        youtubeExpandClip.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        youtubeCollapseClip.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        youtubeClipButton.GlyphBrush = expanded ? Gold : Ui.Dim;
        if (youtubePlayer == null || youtubeMiniWindow != null) return;
        youtubePlayer.View.Width = expanded ? double.NaN : 220;
        youtubePlayer.View.Height = expanded ? 284 : 200;
        ((Grid)youtubeDock.Child).ColumnDefinitions[0].Width = expanded ? Star(2) : GridLength.Auto;
    }

    void ShowYouTubeDock()
    {
        Snapshot track = YouTubeSnapshot();
        bool playing = track != null && track.Playing;
        youtubeDockPlay.Playing = playing;
        youtubeDownloadAudio.Visibility = track != null ? Visibility.Visible : Visibility.Collapsed;
        if (youtubeMiniPlay != null) youtubeMiniPlay.Playing = playing;
        if (track != null) SetYouTubeDockTrack(track.Title, track.Artist);
    }

    void SetYouTubeDockTrack(string title, string artist)
    {
        youtubeDockTitle.Text = title;
        youtubeDockArtist.Text = artist;
        youtubeDockArtist.Visibility = artist.Length > 0 && artist != YouTubeMusic.Name ? Visibility.Visible : Visibility.Collapsed;
    }

    UIElement YouTubeRow(string glyph, string title, string artist, string cover, Action action)
    {
        var picture = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(7), Background = TileBack,
            Margin = new Thickness(0, 3, 10, 3),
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
            var row = YouTubeRow(Ui.Play, track.Title, track.Artist, cover, () => PlayYouTube(tracks, index, ""));
            row.MouseRightButtonUp += (s, e) =>
            {
                e.Handled = true;
                var items = new StackPanel { MinWidth = 210 };
                string path = Downloads.FindYouTube(track.Id);
                if (path == null) items.Children.Add(Item("Скачать аудио", () => DownloadYouTube(track.Id, track.Title, track.Artist), true));
                else items.Children.Add(Item("Показать файл в папке", () => ShowFile(path), true));
                ShowMenu(items, null, System.Windows.Controls.Primitives.PlacementMode.MousePoint);
            };
            youtubeRows.Children.Add(row);
        }
    }

    void DownloadCurrentYouTube()
    {
        Snapshot track = YouTubeSnapshot();
        if (track == null) return;
        string id = track.Id.Substring(YouTubeMusic.Source.Length + 1);
        DownloadYouTube(id, track.Title, track.Artist == YouTubeMusic.Name ? "" : track.Artist);
    }

    async void DownloadYouTube(string id, string title, string artist)
    {
        if (Downloads.FindYouTube(id) != null) { Toast("Трек уже есть в разделе «Скачанное»", true); return; }
        Toast("Скачиваю аудио YouTube Music…", true);
        try
        {
            await Downloads.AddYouTube(id, title, artist);
            Toast("Аудио сохранено в разделе «Скачанное»", true);
        }
        catch (Exception e)
        {
            Station.Log("YouTube Music: скачивание — " + e.GetType().Name);
            Toast(e is System.IO.InvalidDataException || e is TimeoutException ? e.Message : "Не удалось сохранить аудио YouTube Music.", false);
        }
    }

    void DrawYouTubeLibrary()
    {
        if (youtubeRows == null) return;
        DrawYouTubeTools();
        youtubeCovers.Clear();
        youtubeRows.Children.Clear();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(LoadYouTubeCovers));
        YouTubeCatalogItem entry = youtubeCatalog == null ? null : youtubeCatalog.Entry;
        string label = youtubeCatalog == null ? "Медиатека" : entry == null && !youtubeCatalog.Account ? "Поиск · YouTube Music" : YouTubeMusic.Name;
        string title = youtubeCatalog == null ? YouTubeMusic.Name : entry != null ? entry.Title :
            youtubeCatalog.Account ? "Мои плейлисты Google" : "«" + youtubeCatalog.Query + "»";
        if (heading.Text != title || kindText.Text != label)
            Head(label, title, Ui.Play, YouTubeRed, YouTubeDark);
        if (youtubeCatalog != null) { DrawYouTubeCatalog(); return; }
        if (youtubeLibrary.Tracks.Count == 0)
        {
            youtubeRows.Children.Add(Paragraph("Введите исполнителя или трек в поиске вверху."));
            return;
        }

        var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        bool songsSelected = !youtubePlaylists && youtubePlaylist == null && youtubeFilter.Length == 0;
        tabs.Children.Add(Chip("Песни", songsSelected, () => SelectYouTube(false, null, "")));
        tabs.Children.Add(Chip("Плейлисты", youtubePlaylists, () => SelectYouTube(true, null, "")));
        AddYouTubeButtons(youtubeRows, tabs);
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
        if (view != "ytm") Go("ytm");
        EmbeddedYouTube player = youtubePlayer;
        try
        {
            if (player != null && player.Failed)
            {
                ReleaseYouTubePlayer();
                player = null;
            }
            bool create = youtubePlayer == null;
            if (create)
            {
                player = youtubePlayer = new EmbeddedYouTube(SetYouTubeStatus, YouTubeBeganPlaying);
                AttachYouTubeView();
            }
            YouTubeTrack selected = index >= 0 && index < tracks.Count ? tracks[index] : null;
            SetYouTubeClipExpanded(selected != null && selected.IsClip);
            SetYouTubeDockTrack(selected == null ? "" : selected.Title, selected == null ? "" : selected.Artist);
            SetYouTubeStatus(create ? "Открываю проигрыватель YouTube…" : "");
            youtubeDock.UpdateLayout();
            UpdateYouTubeVisibility();
            player.Load(tracks, index, playlist);
            if (create) await player.Initialize();
        }
        catch (Exception e)
        {
            if (player != null && !ReferenceEquals(youtubePlayer, player)) return;
            ReleaseYouTubePlayer();
            Station.Log("YouTube: WebView2 — " + e.GetType().Name + ": " + e.Message);
            SetYouTubeStatus(e.GetType().Name == "WebView2RuntimeNotFoundException"
                ? "Для встроенного проигрывателя нужен Microsoft Edge WebView2 Runtime."
                : "Не удалось открыть встроенный проигрыватель. Откройте трек ещё раз.");
        }
    }

    void YouTubeBeganPlaying()
    {
        PauseOwn();
        /* заиграл YouTube — показываем его через «Авто», а не закрепляем источник: включат свою музыку —
           внизу снова она, а не YouTube на паузе */
        if (Sources.Choice != Sources.Auto && Sources.Choice != YouTubeMusic.Source) Choose(Sources.Auto);
        Sources.Follow(YouTubeMusic.Source);
        Refresh();
    }

    void SetYouTubeStatus(string text)
    {
        youtubeMessage = text;
        youtubeDockStatus.Text = youtubePlayer == null || youtubeImporting ? "" : text;
        youtubeDockStatus.Visibility = youtubeDockStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (youtubeStatus == null) return;
        youtubeStatus.Text = text;
        youtubeStatus.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateYouTubeVisibility()
    {
        if (youtubePlayer == null || movingYouTubeView) return;
        Border slot = youtubeMiniSlot ?? youtubeSlot;
        bool hostVisible = youtubeMiniWindow != null ? youtubeMiniWindow.IsVisible : IsVisible && WindowState != WindowState.Minimized;
        bool shown = hostVisible && slot.IsVisible && slot.ActualWidth >= 200 && slot.ActualHeight >= 200;
        youtubePlayer.SetVisible(shown);
    }

    void SyncYouTubeWindow()
    {
        if (youtubePlayer == null || movingYouTubeView) return;
        if (IsVisible && WindowState == WindowState.Minimized)
        {
            Snapshot track = YouTubeSnapshot();
            if (youtubeMiniWindow == null && (track == null || track.Playing)) ShowYouTubeMiniWindow();
        }
        else if (youtubeMiniWindow != null) CloseYouTubeMiniWindow(true);
        UpdateYouTubeVisibility();
    }

    void ShowYouTubeMiniWindow()
    {
        const double width = 360, videoHeight = 202.5;
        var slot = new Border { Width = width, Height = videoHeight, Background = Brushes.Black };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 8) };
        youtubeMiniPlay = new RoundPlay(34, Brushes.White, Ink) { Margin = new Thickness(0, 0, 8, 0) };
        Ui.Tip(youtubeMiniPlay, "Воспроизвести или поставить на паузу");
        youtubeMiniPlay.Click += () => YouTubeCommand("playpause", 0);
        footer.Children.Add(youtubeMiniPlay);
        footer.Children.Add(Pill("Вернуть плеер", "", false, Open));
        footer.Children.Add(Pill("Закрыть видео", CloseGlyph, false, CloseYouTube));
        var content = new StackPanel();
        content.Children.Add(slot);
        content.Children.Add(footer);
        Rect area = SystemParameters.WorkArea;
        var mini = new Window
        {
            Title = YouTubeMusic.Name, Content = content, Background = PanelBack,
            WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = Math.Max(area.Left, area.Right - width - 24), Top = Math.Max(area.Top, area.Bottom - videoHeight - 106)
        };
        mini.Closed += (s, e) => { if (youtubeMiniWindow == mini) CloseYouTube(); };
        movingYouTubeView = true;
        try
        {
            youtubeMiniWindow = mini;
            youtubeMiniSlot = slot;
            youtubeSlot.Child = null;
            youtubePlayer.View.Width = width;
            youtubePlayer.View.Height = videoHeight;
            slot.Child = youtubePlayer.View;
            mini.Show();
            mini.UpdateLayout();
            ShowYouTubeDock();
        }
        finally { movingYouTubeView = false; }
    }

    void CloseYouTubeMiniWindow(bool returnToDock)
    {
        Window mini = youtubeMiniWindow;
        if (mini == null) return;
        movingYouTubeView = true;
        try
        {
            youtubeMiniSlot.Child = null;
            youtubeMiniWindow = null;
            youtubeMiniSlot = null;
            youtubeMiniPlay = null;
            if (returnToDock)
            {
                AttachYouTubeView();
                youtubeDock.UpdateLayout();
            }
            if (mini.IsVisible) mini.Close();
        }
        finally { movingYouTubeView = false; }
    }

    internal void ReleaseYouTubePlayer()
    {
        EmbeddedYouTube player = youtubePlayer;
        youtubePlayer = null;
        CloseYouTubeMiniWindow(false);
        AttachYouTubeView();
        if (player != null) player.Dispose();
    }

    void CloseYouTube()
    {
        if (youtubePlayer == null) return;
        ReleaseYouTubePlayer();
        SetYouTubeStatus("");
        if (Sources.Choice == YouTubeMusic.Source) Choose(Sources.Auto);
    }

    void PauseYouTube()
    {
        Snapshot track = YouTubeSnapshot();
        if (track != null && track.Playing) youtubePlayer.Command("pause", 0);
    }

    public Snapshot YouTubeSnapshot()
    {
        EmbeddedYouTube player = youtubePlayer;
        return player == null ? null : player.Current;
    }

    public void YouTubeCommand(string command, double value)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => YouTubeCommand(command, value)));
            return;
        }

        if (youtubePlayer == null) return;
        if (command == "play" || (command == "playpause" && (youtubePlayer.Current == null || !youtubePlayer.Current.Playing)))
        {
            if (IsVisible && WindowState == WindowState.Minimized && youtubeMiniWindow == null) ShowYouTubeMiniWindow();
            else if (!IsVisible) Open();
            if (youtubeMiniWindow == null) youtubeDock.UpdateLayout();
            UpdateYouTubeVisibility();
        }
        youtubePlayer.Command(command, value);
    }
}
