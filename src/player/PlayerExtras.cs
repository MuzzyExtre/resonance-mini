// Справа — вкладки «Сейчас играет» и «Текст»: текст песни сбоку, а не на весь экран, нужная строка подсвечена
// и сама подъезжает, щелчок по строке перематывает к ней. Таймер сна и продолжение с того же места после перезапуска
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

sealed partial class PlayerWindow
{
    const string MicGlyph = "", MoonGlyph = "";

    string paneTab = "track";
    Border tabTrack, tabLyrics, lyricsBox;
    ScrollViewer trackScroll, lyricsScroll;
    StackPanel lyricsLines;
    TextBlock lyricsNote;
    SolidColorBrush lyricsTint;
    IconButton lyricsButton, sleepButton;
    TextBlock sleepLeft;
    DispatcherTimer lyricsGlide;
    Lyrics lyrics;
    string lyricsKey = "";
    int lyricsLine = -2;
    double lyricsTarget;
    DateTime lyricsTouched = DateTime.MinValue, lyricsRetry = DateTime.MinValue;

    bool LyricsOn { get { return paneTab == "lyrics" && Library.NowPane; } }

    // вкладка справа: «Сейчас играет» или «Текст»
    static Border TabChip(string text, Action act)
    {
        Border b = new Border
        {
            Child = Ui.Label(text, 13, Ui.White, FontWeights.SemiBold, Ui.Text), CornerRadius = new CornerRadius(15),
            Padding = new Thickness(13, 6, 13, 7), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent
        };
        b.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); };
        return b;
    }

    static void PaintTab(Border b, bool on)
    {
        b.Background = on ? Brushes.White : Ui.Brush(0x1F, 255, 255, 255);
        ((TextBlock)b.Child).Foreground = on ? Ink : Ui.White;
    }

    void PaneTab(string tab)
    {
        paneTab = tab;
        trackScroll.Visibility = tab == "track" ? Visibility.Visible : Visibility.Collapsed;
        lyricsBox.Visibility = tab == "lyrics" ? Visibility.Visible : Visibility.Collapsed;
        PaintTab(tabTrack, tab == "track");
        PaintTab(tabLyrics, tab == "lyrics");
        if (lyricsButton != null) lyricsButton.GlyphBrush = LyricsOn ? Gold : Ui.Dim;
        if (tab == "lyrics" && IsLoaded) Refresh();
    }

    // кнопка внизу: открыть текст справа или вернуться к треку
    void ToggleLyrics()
    {
        if (LyricsOn) { PaneTab("track"); return; }
        if (!Library.NowPane) ShowPane(true);
        PaneTab("lyrics");
    }

    UIElement LyricsView()
    {
        lyricsLines = new StackPanel { Margin = new Thickness(20, 18, 20, 140) };
        lyricsScroll = new ScrollViewer { Content = lyricsLines, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false };
        /* строки мягко тают у верхнего и нижнего края */
        LinearGradientBrush fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fade.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        fade.GradientStops.Add(new GradientStop(Colors.Black, 0.07));
        fade.GradientStops.Add(new GradientStop(Colors.Black, 0.88));
        fade.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        lyricsScroll.OpacityMask = fade;
        lyricsScroll.PreviewMouseWheel += (s, e) => lyricsTouched = DateTime.UtcNow;   // листают сами — четыре секунды не мешаем
        lyricsNote = Ui.Label("", 15, Ui.Dim, FontWeights.SemiBold, Ui.Text);
        lyricsNote.TextWrapping = TextWrapping.Wrap;
        lyricsNote.TextAlignment = TextAlignment.Center;
        lyricsNote.HorizontalAlignment = HorizontalAlignment.Center;
        lyricsNote.VerticalAlignment = VerticalAlignment.Center;
        lyricsNote.Margin = new Thickness(28);
        Grid g = new Grid();
        g.Children.Add(lyricsScroll);
        g.Children.Add(lyricsNote);
        lyricsTint = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255));
        lyricsBox = new Border { Child = g, Visibility = Visibility.Collapsed, Margin = new Thickness(12, 4, 12, 12), CornerRadius = new CornerRadius(18), Background = lyricsTint };
        lyricsBox.SizeChanged += (s, e) => lyricsBox.Clip = new RectangleGeometry(new Rect(0, 0, lyricsBox.ActualWidth, lyricsBox.ActualHeight), 18, 18);
        lyricsGlide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        lyricsGlide.Tick += (s, e) =>
        {
            double cur = lyricsScroll.VerticalOffset, d = lyricsTarget - cur;
            if (Math.Abs(d) < 1) { lyricsScroll.ScrollToVerticalOffset(lyricsTarget); lyricsGlide.Stop(); return; }
            lyricsScroll.ScrollToVerticalOffset(cur + d * 0.16);
        };
        return lyricsBox;
    }

    void LyricsNote(string text)
    {
        lyricsNote.Text = text;
        lyricsNote.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // каждый тик, пока открыт текст: тот ли трек и какая строка звучит
    void ShowLyrics(Snapshot s)
    {
        if (!s.HasTrack)
        {
            lyricsKey = "";
            lyrics = null;
            lyricsLines.Children.Clear();
            LyricsNote("Включите музыку — здесь появится её текст");
            return;
        }
        string key = LyricsBook.Key(s.Artist, s.Title, s.Duration);
        bool retry = lyrics == null && lyricsKey == key && lyricsRetry != DateTime.MinValue && DateTime.UtcNow > lyricsRetry;
        if (key != lyricsKey || retry)
        {
            lyricsKey = key;
            lyrics = null;
            lyricsLine = -2;
            lyricsRetry = DateTime.MinValue;
            lyricsLines.Children.Clear();
            LyricsNote("Ищу текст…");
            string file = s.Source == Engine.Id && Engine.Current != null ? Engine.Current.Location : "", artist = s.Artist, title = s.Title;
            double length = s.Duration;
            Task.Run(() =>
            {
                Lyrics got = null;
                try { got = LyricsBook.Find(file, artist, title, length); } catch (Exception e) { Station.Log("тексты: " + e.Message); }
                Dispatcher.BeginInvoke(new Action(() => { if (lyricsKey == key) FillLyrics(got); }));
            });
            return;
        }
        if (lyrics == null || lyrics.Lines.Count == 0) return;
        int at = lyrics.LineAt(s.Progress + 0.25);
        if (at != lyricsLine) MarkLyric(at);
    }

    void FillLyrics(Lyrics got)
    {
        lyrics = got;
        lyricsLines.Children.Clear();
        lyricsLine = -2;
        lyricsScroll.ScrollToTop();
        if (got == null) { lyricsRetry = DateTime.UtcNow.AddSeconds(30); LyricsNote("База текстов не ответила — попробую ещё раз через полминуты"); return; }
        if (got.Instrumental) { LyricsNote("Без слов — это инструментальная музыка"); return; }
        if (!got.Found) { LyricsNote("Текст для этой песни не нашёлся"); return; }
        LyricsNote("");
        if (got.Lines.Count == 0)
        {
            TextBlock hint = Ui.Label("Текст без привязки ко времени", 12, Ui.Dim, FontWeights.SemiBold, Ui.Text);
            hint.Margin = new Thickness(0, 0, 0, 12);
            TextBlock all = Ui.Label(got.Plain, 18, Ui.White, FontWeights.SemiBold, Ui.Text);
            all.TextWrapping = TextWrapping.Wrap;
            all.TextTrimming = TextTrimming.None;
            all.LineHeight = 30;
            lyricsLines.Children.Add(hint);
            lyricsLines.Children.Add(all);
            return;
        }
        foreach (LyricLine line in got.Lines)
        {
            LyricLine ln = line;
            TextBlock t = Ui.Label(ln.Text.Length > 0 ? ln.Text : "♪", 21, Ui.White, FontWeights.Bold, Ui.Display);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            t.Margin = new Thickness(0, 0, 0, 14);
            t.Opacity = 0.42;
            t.Cursor = Cursors.Hand;
            t.MouseLeftButtonUp += (x, e) =>
            {
                if (!now.HasTrack) return;
                Send("seek", ln.At);
                lyricsTouched = DateTime.MinValue;
            };
            lyricsLines.Children.Add(t);
        }
    }

    // звучащая строка — яркая, спетое — приглушено, впереди — тусклее; строка подъезжает к трети высоты
    void MarkLyric(int at)
    {
        for (int i = 0; i < lyricsLines.Children.Count; i++)
        {
            double o = i == at ? 1 : i < at ? 0.6 : 0.42;
            UIElement el = lyricsLines.Children[i];
            if (Math.Abs(el.Opacity - o) < 0.01) continue;
            if (instant) el.Opacity = o; else Ui.Fade(el, o, 260);
        }
        lyricsLine = at;
        if (at < 0 || at >= lyricsLines.Children.Count || (DateTime.UtcNow - lyricsTouched).TotalSeconds < 4) return;
        FrameworkElement line = (FrameworkElement)lyricsLines.Children[at];
        Point p = line.TranslatePoint(new Point(0, 0), lyricsLines);
        lyricsTarget = Math.Max(0, p.Y + lyricsLines.Margin.Top - lyricsScroll.ViewportHeight * 0.3);
        if (instant) lyricsScroll.ScrollToVerticalOffset(lyricsTarget); else lyricsGlide.Start();
    }

    // ---------- таймер сна ----------
    DateTime sleepAt = DateTime.MinValue;    // MinValue — по времени не стоит
    bool sleepAfterTrack;
    string sleepTrack = "";

    bool SleepOn { get { return sleepAt != DateTime.MinValue || sleepAfterTrack; } }

    StackPanel SleepPage()
    {
        StackPanel items = new StackPanel { MinWidth = 260 };
        items.Children.Add(Caption("Таймер сна — пауза через"));
        foreach (int m in new[] { 15, 30, 45, 60, 90 })
        {
            int min = m;
            items.Children.Add(Item(min < 60 ? min + " минут" : min == 60 ? "1 час" : "1,5 часа", () => SetSleep(min), true));
        }
        items.Children.Add(Check("В конце этого трека", sleepAfterTrack, SleepAfterTrack));
        if (SleepOn)
        {
            items.Children.Add(Rule());
            items.Children.Add(Item("Отменить таймер" + (sleepAt != DateTime.MinValue ? " (осталось " + SleepLeft() + ")" : ""), CancelSleep, true));
        }
        return items;
    }

    void SetSleep(int minutes)
    {
        sleepAfterTrack = false;
        sleepAt = DateTime.UtcNow.AddMinutes(minutes);
        ShowSleep();
        Toast("Пауза через " + SleepLeft(), true);
    }

    void SleepAfterTrack()
    {
        if (sleepAfterTrack) { CancelSleep(); return; }
        sleepAt = DateTime.MinValue;
        sleepAfterTrack = true;
        sleepTrack = TrackKey(now);
        ShowSleep();
        Toast("Пауза в конце этого трека", true);
    }

    void CancelSleep()
    {
        sleepAt = DateTime.MinValue;
        sleepAfterTrack = false;
        ShowSleep();
        Toast("Таймер сна выключен", true);
    }

    static string TrackKey(Snapshot s) { return s.HasTrack ? s.Source + "|" + s.Title + "|" + s.Artist : ""; }

    string SleepLeft()
    {
        TimeSpan t = sleepAt - DateTime.UtcNow;
        return t.TotalSeconds >= 60 ? (int)Math.Ceiling(t.TotalMinutes) + " мин" : Math.Max(0, (int)t.TotalSeconds) + " с";
    }

    // каждый тик: не пора ли на паузу
    void CheckSleep(Snapshot s)
    {
        if (!SleepOn) return;
        bool due = sleepAt != DateTime.MinValue && DateTime.UtcNow >= sleepAt;
        if (sleepAfterTrack && s.HasTrack)
        {
            string key = TrackKey(s);
            if (sleepTrack.Length == 0) sleepTrack = key;
            /* под самый конец трека — или следующий уже начался */
            if (key != sleepTrack || (s.Playing && s.Duration > 0 && s.Duration - s.Progress < 0.7)) due = true;
        }
        if (!due) { ShowSleep(); return; }
        sleepAt = DateTime.MinValue;
        sleepAfterTrack = false;
        if (s.HasTrack && s.Playing)
        {
            if (s.Source == Engine.Id) Engine.FadeOut();
            else Send("pause", 0);
        }
        ShowSleep();
        Toast("Таймер сна: музыка на паузе", true);
    }

    void ShowSleep()
    {
        bool on = SleepOn;
        sleepButton.GlyphBrush = on ? Gold : Ui.Dim;
        sleepLeft.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        sleepLeft.Foreground = Gold;
        sleepLeft.Text = sleepAfterTrack ? "трек" : on ? SleepLeft() : "";
    }

    // ---------- продолжить с того же места ----------
    // после перезапуска плеера — тот же трек и то же место, на паузе
    public void Resume()
    {
        string file = Library.ResumeFile, from = Library.ResumeContext;
        if (file.Length == 0 || Engine.Current != null || !File.Exists(file)) return;
        List<Song> list = null;
        if (from == "all") list = Library.Songs;
        else if (from == "saved") list = Downloads.Songs();
        else if (from.StartsWith("pl:"))
        {
            LocalList l = FindList(from.Substring(3));
            if (l != null) list = Library.SongsOf(l);
        }
        int i = list == null ? -1 : list.FindIndex(x => string.Equals(x.Location, file, StringComparison.OrdinalIgnoreCase));
        if (i < 0) { list = new List<Song> { Library.FromFile(file) }; i = 0; from = ""; }
        Engine.Restore(list, i, Library.ResumeAt, from);
    }
}
