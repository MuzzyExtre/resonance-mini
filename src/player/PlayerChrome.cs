// Окно без системной полосы с названием: свои кнопки «свернуть, развернуть, закрыть», окно двигается за верхнюю
// полосу. В ней же — назад и вперёд по разделам и поиск по всей музыке: своей и Яндекс Музыке
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

sealed partial class PlayerWindow
{
    const double TopHeight = 52;
    const string BackGlyph = "", ForwardGlyph = "", MinGlyph = "", MaxGlyph = "", RestoreGlyph = "", ShutGlyph = "";

    Grid rootGrid;
    TextBlock maxGlyph, searchHint;
    Border searchClear;
    IconButton backButton, forwardButton;
    DispatcherTimer searchWait;
    readonly List<string> trail = new List<string>();
    int trailAt = -1;
    bool travelling, quietSearch;
    string query = "", beforeSearch = "all";

    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr h, int msg, IntPtr w, IntPtr l);

    /* стекло Windows 11 — акрил под всем окном: размыто то, что под ним, как у виджета. Без системного меню Windows
       не рисует свои кнопки окна поверх наших. false — акрила нет (Windows 10), тогда фон плотный */
    static bool Frost(Window w)
    {
        IntPtr h = new WindowInteropHelper(w).Handle;
        int acrylic = 3, dark = 1;
        try
        {
            Glass.DwmSetWindowAttribute(h, 20, ref dark, 4);
            if (Glass.DwmSetWindowAttribute(h, 38, ref acrylic, 4) != 0) return false;
        }
        catch { return false; }
        SetWindowLong(h, -16, GetWindowLong(h, -16) & ~0x00080000);   // без WS_SYSMENU
        /* свой цвет заголовка на стекле Windows рисует отдельной полосой сверху — возвращаем обычный */
        int plain = unchecked((int)0xFFFFFFFF);
        Glass.DwmSetWindowAttribute(h, 35, ref plain, 4);
        HwndSource src = HwndSource.FromHwnd(h);
        if (src != null) src.AddHook(KeepLit);
        return true;
    }

    // Windows гасит акрил у окна не в фокусе — для неё окно всегда «активно», стекло не пропадает
    static IntPtr KeepLit(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != 0x86) return IntPtr.Zero;   // WM_NCACTIVATE
        handled = true;
        return DefWindowProc(h, msg, (IntPtr)1, (IntPtr)(-1));
    }

    // своя рамка: Windows рисует тень, скругление, края для растягивания и размытие под всем окном (стекло), остальное — окно само
    void Frameless()
    {
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = TopHeight, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(-1),
            UseAeroCaptionButtons = false
        });
        StateChanged += (s, e) => FitState();
    }

    // развёрнутое окно Windows ставит чуть за края экрана — отступаем на ширину рамки
    void FitState()
    {
        bool max = WindowState == WindowState.Maximized;
        rootGrid.Margin = max ? Overhang() : new Thickness(0);
        maxGlyph.Text = max ? RestoreGlyph : MaxGlyph;
    }

    Thickness Overhang()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX, px = 8 * scale;
        try
        {
            uint dpi = (uint)Math.Round(96 * scale);
            px = GetSystemMetricsForDpi(32, dpi) + GetSystemMetricsForDpi(92, dpi);   // рамка и её запас
        }
        catch { }
        return new Thickness(px / scale);
    }

    // верхняя полоса вместо заголовка: назад и вперёд, поиск, кнопки окна. За пустое место окно тянется
    UIElement TopRow()
    {
        Grid row = new Grid { Height = TopHeight };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });

        StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        backButton = new IconButton(BackGlyph, 34, 13, false);
        forwardButton = new IconButton(ForwardGlyph, 34, 13, false);
        backButton.Margin = new Thickness(0, 0, 2, 0);
        Ui.Tip(backButton, "Назад (Alt + ←)");
        Ui.Tip(forwardButton, "Вперёд (Alt + →)");
        backButton.Click += () => Travel(-1);
        forwardButton.Click += () => Travel(1);
        WindowChrome.SetIsHitTestVisibleInChrome(backButton, true);
        WindowChrome.SetIsHitTestVisibleInChrome(forwardButton, true);
        left.Children.Add(backButton);
        left.Children.Add(forwardButton);
        row.Children.Add(left);

        searchWait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        searchWait.Tick += (s, e) => { searchWait.Stop(); RunSearch(); };
        searchBox = new Grid { Width = 440, Height = 38, VerticalAlignment = VerticalAlignment.Center };
        search = new TextBox { Padding = new Thickness(40, 0, 36, 1) };
        TextBlock glass = Ui.Label(SearchGlyph, 15, Ui.Dim, FontWeights.Normal, Ui.Icons);
        glass.Margin = new Thickness(15, 0, 0, 0);
        glass.VerticalAlignment = VerticalAlignment.Center;
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.IsHitTestVisible = false;
        searchHint = Ui.Label("Что хотите послушать?", 14, Ui.Faint, FontWeights.Normal, Ui.Text);
        searchHint.Margin = new Thickness(42, 0, 0, 1);
        searchHint.VerticalAlignment = VerticalAlignment.Center;
        searchHint.IsHitTestVisible = false;
        searchClear = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 6, 0), Visibility = Visibility.Collapsed,
            Child = Centered(Ui.Label(CloseGlyph, 10, Ui.Dim, FontWeights.Normal, Ui.Icons))
        };
        searchClear.MouseLeftButtonUp += (s, e) => { e.Handled = true; ClearSearch(); };
        search.TextChanged += (s, e) =>
        {
            bool none = search.Text.Length == 0;
            searchHint.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            searchClear.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
            if (quietSearch) return;
            searchWait.Stop();
            searchWait.Start();
        };
        search.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; searchWait.Stop(); RunSearch(); } };
        searchBox.Children.Add(search);
        searchBox.Children.Add(glass);
        searchBox.Children.Add(searchHint);
        searchBox.Children.Add(searchClear);
        Ui.Tip(searchBox, "Поиск музыки (Ctrl + F)");
        WindowChrome.SetIsHitTestVisibleInChrome(searchBox, true);
        Grid.SetColumn(searchBox, 1);
        row.Children.Add(searchBox);

        StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        right.Children.Add(WindowButton(MinGlyph, false, () => WindowState = WindowState.Minimized, "Свернуть"));
        Border max = WindowButton(MaxGlyph, false, () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized, "Развернуть");
        maxGlyph = (TextBlock)max.Child;
        right.Children.Add(max);
        right.Children.Add(WindowButton(ShutGlyph, true, Close, "Закрыть"));
        Grid.SetColumn(right, 2);
        row.Children.Add(right);
        return row;
    }

    // кнопка окна в углу — как у Windows, только в цвет плеера
    static Border WindowButton(string glyph, bool danger, Action act, string tip)
    {
        TextBlock t = Centered(Ui.Label(glyph, 10, Ui.Dim, FontWeights.Normal, Ui.Icons));
        SolidColorBrush bg = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
        Border b = new Border { Width = 46, Height = 38, Background = bg, Child = t };
        b.MouseEnter += (s, e) => { bg.Color = danger ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromArgb(0x1A, 255, 255, 255); t.Foreground = Ui.White; };
        b.MouseLeave += (s, e) => { bg.Color = Color.FromArgb(0, 255, 255, 255); t.Foreground = Ui.Dim; };
        b.MouseLeftButtonDown += (s, e) => e.Handled = true;
        b.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (b.IsMouseOver) act(); };
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        Ui.Tip(b, tip);
        return b;
    }

    // ---------- назад и вперёд по разделам ----------
    void Trail(string key)
    {
        if (travelling || key == "search" || key == "login") { PaintTrail(); return; }
        if (trailAt >= 0 && trail[trailAt] == key) { PaintTrail(); return; }
        if (trailAt < trail.Count - 1) trail.RemoveRange(trailAt + 1, trail.Count - trailAt - 1);
        trail.Add(key);
        if (trail.Count > 50) trail.RemoveAt(0);
        trailAt = trail.Count - 1;
        PaintTrail();
    }

    void Travel(int step)
    {
        if (view == "search" && step < 0) { ClearSearch(); return; }
        int to = trailAt + step;
        if (to < 0 || to >= trail.Count) return;
        trailAt = to;
        travelling = true;
        Go(trail[to]);
        travelling = false;
        PaintTrail();
    }

    void PaintTrail()
    {
        backButton.Opacity = trailAt > 0 || view == "search" ? 1 : 0.35;
        forwardButton.Opacity = trailAt < trail.Count - 1 ? 1 : 0.35;
    }

    // ---------- поиск по всей музыке ----------
    void RunSearch()
    {
        string q = search.Text.Trim();
        if (view == "ytm") { SearchYouTube(q); return; }
        if (q.Length == 0) { if (view == "search") Go(beforeSearch); return; }
        query = q;
        if (view != "search") beforeSearch = view;
        Go("search");
    }

    void ClearSearch()
    {
        searchWait.Stop();
        quietSearch = true;
        search.Text = "";
        quietSearch = false;
        if (view == "search") Go(beforeSearch);
        else if (view == "ytm") SelectYouTube(false, null, "");
    }

    // своё — сразу; Яндекс Музыка — когда ответит
    void SearchView()
    {
        Head("Поиск · своя музыка и Яндекс Музыка", "«" + query + "»", SearchGlyph, Color.FromRgb(0x5A, 0x5F, 0x78), Color.FromRgb(0x22, 0x25, 0x33));
        songs = LocalMatches(query);
        if (!Station.LoggedIn || query.Length < 2) return;
        listLoading = true;
        int mine = ticket;
        string q = query;
        Task.Run(() =>
        {
            List<Song> got = null;
            try { got = Station.YmSearch(q); }
            catch (Exception e) { Station.Log("плеер: поиск — " + e.Message); }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (mine != ticket) return;
                listLoading = false;
                if (got == null) listFailed = true;
                else
                {
                    HashSet<string> seen = new HashSet<string>();
                    foreach (Song s in songs) seen.Add(s.Key);
                    List<Song> all = new List<Song>(songs);
                    foreach (Song s in got) if (seen.Add(s.Key)) all.Add(s);
                    songs = all;
                }
                KeepPlace(Rows);
            }));
        });
    }

    // своя музыка и уже открытые плейлисты Яндекса: все слова запроса — в названии, исполнителе или альбоме
    List<Song> LocalMatches(string q)
    {
        string[] words = Fold(q).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        List<Song> pool = Library.Songs, res = new List<Song>();
        foreach (List<Song> l in ymSongs.Values) pool.AddRange(l);
        HashSet<string> seen = new HashSet<string>();
        foreach (Song s in pool)
        {
            string hay = Fold(s.Title + " " + s.Artist + " " + s.Album);
            bool all = true;
            foreach (string w in words) if (hay.IndexOf(w, StringComparison.Ordinal) < 0) { all = false; break; }
            if (all && seen.Add(s.Key)) res.Add(s);
            if (res.Count >= 300) break;
        }
        return res;
    }

    static string Fold(string s) { return (s ?? "").ToLowerInvariant().Replace('ё', 'е'); }
}
