using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

sealed partial class PlayerWindow
{
    sealed class CatalogView
    {
        public YouTubeCatalogItem Entry;
        public YouTubeCatalogKind? Filter;
        public string Query = "", Error = "", More = "";
        public bool Loading, Account;
        public readonly List<YouTubeCatalogItem> Items = new List<YouTubeCatalogItem>();
    }

    CatalogView youtubeCatalog;
    readonly Stack<CatalogView> youtubeCatalogBack = new Stack<CatalogView>();
    CancellationTokenSource youtubeCatalogRequest;

    void CancelYouTubeCatalog()
    {
        if (youtubeCatalogRequest == null) return;
        youtubeCatalogRequest.Cancel();
        youtubeCatalogRequest = null;
        if (youtubeCatalog != null) youtubeCatalog.Loading = false;
    }

    void ClearYouTubeCatalog()
    {
        CancelYouTubeCatalog();
        youtubeCatalog = null;
        youtubeCatalogBack.Clear();
    }

    void SearchYouTube(string text)
    {
        string q = text.Trim();
        if (q.Length > 200) q = q.Substring(0, 200);
        if (q.Length == 0) { SelectYouTube(false, null, ""); return; }
        if (youtubeCatalog != null && !youtubeCatalog.Account && youtubeCatalog.Entry == null && q == youtubeCatalog.Query &&
            (youtubeCatalog.Error.Length == 0 || youtubeCatalog.Loading))
        {
            if (view != "ytm") Go("ytm");
            return;
        }

        ClearYouTubeCatalog();
        youtubeCatalog = new CatalogView { Query = q };
        if (view != "ytm") Go("ytm");
        else page.ScrollToTop();
        LoadYouTubeCatalog(false);
    }

    void OpenGooglePlaylists()
    {
        ClearYouTubeCatalog();
        youtubeCatalog = new CatalogView { Account = true };
        SyncYouTubeSearchText();
        page.ScrollToTop();
        LoadYouTubeCatalog(false);
    }

    void OpenWebLibrary(string id, string title, YouTubeCatalogKind kind)
    {
        ClearYouTubeCatalog();
        youtubeCatalog = new CatalogView { Account = true, Entry = new YouTubeCatalogItem(kind, id, title, "", "") };
        SyncYouTubeSearchText();
        page.ScrollToTop();
        LoadYouTubeCatalog(false);
    }

    void OpenYouTubeCatalog(YouTubeCatalogItem item)
    {
        CancelYouTubeCatalog();
        youtubeCatalogBack.Push(youtubeCatalog);
        string query = youtubeCatalog.Query;
        youtubeCatalog = new CatalogView { Entry = item, Query = query, Account = youtubeCatalog.Account };
        page.ScrollToTop();
        LoadYouTubeCatalog(false);
    }

    void BackYouTubeCatalog()
    {
        if (youtubeCatalogBack.Count == 0) return;
        CancelYouTubeCatalog();
        youtubeCatalog = youtubeCatalogBack.Pop();
        DrawYouTubeLibrary();
    }

    async void LoadYouTubeCatalog(bool more)
    {
        CatalogView current = youtubeCatalog;
        if (current == null || current.Loading) return;
        var request = new CancellationTokenSource();
        youtubeCatalogRequest = request;
        current.Loading = true;
        current.Error = "";
        if (more) KeepPage(DrawYouTubeLibrary);
        else DrawYouTubeLibrary();

        try
        {
            string next = more ? current.More : "";
            YouTubeCatalogPage found = current.Account
                ? (youtubeAccount == null
                    ? await youtubeWebAccount.Browse(current.Entry, next, request.Token)
                    : await youtubeAccount.Playlists(current.Entry, next, request.Token))
                : current.Entry == null
                    ? await YouTubeCatalog.Search(current.Query, request.Token)
                    : await YouTubeCatalog.Browse(current.Entry, next, request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(youtubeCatalog, current)) return;
            if (!more) current.Items.Clear();
            var known = new HashSet<string>(current.Items.Select(item => item.Id), StringComparer.Ordinal);
            foreach (YouTubeCatalogItem item in found.Items)
                if (known.Add(item.Id)) current.Items.Add(item);
            current.More = more && found.More == current.More ? "" : found.More;
        }
        catch (Exception e)
        {
            if (!request.IsCancellationRequested && ReferenceEquals(youtubeCatalog, current))
            {
                current.Error = current.Account && e is System.IO.InvalidDataException
                    ? e.Message : "Не удалось загрузить каталог YouTube Music.";
                Station.Log("YouTube: каталог — " + e.GetType().Name);
            }
        }
        finally
        {
            if (ReferenceEquals(youtubeCatalogRequest, request))
            {
                youtubeCatalogRequest = null;
                current.Loading = false;
                if (view == "ytm" && ReferenceEquals(youtubeCatalog, current))
                {
                    if (more) KeepPage(DrawYouTubeLibrary);
                    else DrawYouTubeLibrary();
                }
            }
            request.Dispose();
        }
    }

    void DrawYouTubeCatalog()
    {
        CatalogView current = youtubeCatalog;
        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        if (youtubeCatalogBack.Count > 0) buttons.Children.Add(Pill("Назад", "", false, BackYouTubeCatalog));
        if (!current.Account && current.Entry == null && current.Items.Count > 0)
        {
            AddCatalogFilter(buttons, current, null, "Все");
            AddCatalogFilter(buttons, current, YouTubeCatalogKind.Track, "Треки");
            AddCatalogFilter(buttons, current, YouTubeCatalogKind.Clip, "Клипы");
            AddCatalogFilter(buttons, current, YouTubeCatalogKind.Album, "Альбомы");
            AddCatalogFilter(buttons, current, YouTubeCatalogKind.Playlist, "Плейлисты");
            AddCatalogFilter(buttons, current, YouTubeCatalogKind.Artist, "Исполнители");
        }
        AddYouTubeButtons(youtubeRows, buttons);

        if (current.Entry != null && current.Entry.Kind != YouTubeCatalogKind.Artist)
        {
            var tracks = CatalogTracks(current, null);
            if (tracks.Count > 0)
            {
                var play = Pill("Слушать", Ui.Play, true, () =>
                {
                    if (!current.Account && current.Entry.Kind == YouTubeCatalogKind.Playlist && current.More.Length > 0)
                        PlayYouTube(new List<YouTubeTrack>(), 0, current.Entry.Id.Substring(2));
                    else PlayYouTube(tracks, 0, "");
                });
                play.Margin = new Thickness(0, 0, 0, 8);
                youtubeRows.Children.Add(play);
                AddYouTubeTracks(tracks, tracks.Count);
            }
        }
        else
        {
            CatalogTrackGroup(current, YouTubeCatalogKind.Track, "Треки");
            CatalogTrackGroup(current, YouTubeCatalogKind.Clip, "Клипы");
        }
        CatalogGroup(current, YouTubeCatalogKind.Album, "Альбомы", Ui.Note);
        CatalogGroup(current, YouTubeCatalogKind.Playlist, "Плейлисты", ListGlyph);
        CatalogGroup(current, YouTubeCatalogKind.Artist, "Исполнители", UserGlyph);

        if (current.Loading) youtubeRows.Children.Add(Paragraph("Загружаю YouTube Music…"));
        else if (current.Error.Length > 0)
        {
            youtubeRows.Children.Add(Paragraph(current.Error));
            youtubeRows.Children.Add(Pill("Повторить", AgainGlyph, false, () => LoadYouTubeCatalog(current.Items.Count > 0)));
        }
        else if (current.Items.Count == 0) youtubeRows.Children.Add(Paragraph("Ничего не нашлось."));
        else if (current.More.Length > 0)
            youtubeRows.Children.Add(Pill("Показать ещё", AddGlyph, false, () => LoadYouTubeCatalog(true)));
    }

    static List<YouTubeTrack> CatalogTracks(CatalogView current, YouTubeCatalogKind? kind)
    {
        return current.Items.Where(item => item.Playable && (!kind.HasValue || item.Kind == kind.Value))
            .Select(item => new YouTubeTrack
            {
                Id = item.Id, Title = item.Title, Artist = item.Artist, Cover = item.Cover,
                IsClip = item.Kind == YouTubeCatalogKind.Clip
            }).ToList();
    }

    void CatalogTrackGroup(CatalogView current, YouTubeCatalogKind kind, string label)
    {
        if (current.Filter.HasValue && current.Filter.Value != kind) return;
        var tracks = CatalogTracks(current, kind);
        if (tracks.Count == 0) return;
        if (!current.Filter.HasValue) CatalogHeading(label);
        AddYouTubeTracks(tracks, tracks.Count);
    }

    void AddCatalogFilter(WrapPanel filters, CatalogView current, YouTubeCatalogKind? kind, string label)
    {
        if (kind.HasValue && !current.Items.Any(item => item.Kind == kind.Value)) return;
        filters.Children.Add(Chip(label, current.Filter == kind, () =>
        {
            current.Filter = kind;
            DrawYouTubeLibrary();
        }));
    }

    void CatalogGroup(CatalogView current, YouTubeCatalogKind kind, string title, string glyph)
    {
        if (current.Filter.HasValue && current.Filter.Value != kind) return;
        var items = current.Items.Where(item => item.Kind == kind).ToList();
        if (items.Count == 0) return;
        if (!current.Filter.HasValue) CatalogHeading(title);
        foreach (YouTubeCatalogItem item in items)
            youtubeRows.Children.Add(YouTubeRow(glyph, item.Title, item.Artist, item.Cover, () => OpenYouTubeCatalog(item)));
    }

    void CatalogHeading(string label)
    {
        TextBlock heading = Ui.Label(label, 15, Ui.White, FontWeights.SemiBold, Ui.Display);
        heading.Margin = new Thickness(0, 8, 0, 6);
        youtubeRows.Children.Add(heading);
    }

    void SyncYouTubeSearchText()
    {
        string text = youtubeCatalog == null ? youtubeFilter : youtubeCatalog.Query;
        if (search.Text == text) return;
        searchWait.Stop();
        quietSearch = true;
        search.Text = text;
        quietSearch = false;
    }
}
