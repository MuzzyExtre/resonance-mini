// Окно плеера в духе Spotify: слева библиотека и плейлисты, в центре треки, справа — что играет сейчас,
// внизу — управление. Управляет тем, что играет где угодно: этим плеером, Станцией, Spotify или браузером.
// Всё, что умеет виджет, есть и здесь: выбор источника, лайк и дизлайк, «поделиться», громкость колесом,
// «Моя волна» и «Мне нравится» на Станции, включение на Станции по ссылке
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

// строка списка треков (открытая — на неё ссылается шаблон строки)
public sealed class SongRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;
    public string Number { get; set; }
    public string Title { get; set; }
    public string Artist { get; set; }
    public string Album { get; set; }
    public string Time { get; set; }
    public double Shade { get; set; }
    internal Song Song;
    bool current, live;
    ImageSource art;

    public bool Current { get { return current; } set { if (current != value) { current = value; Raise("Current"); } } }
    public bool Live { get { return live; } set { if (live != value) { live = value; Raise("Live"); } } }   // играет прямо сейчас
    public bool Saved { get { return Song != null && !Song.Local && Downloads.Has(Song.Id); } }        // скачан — играет без сети
    internal void Recheck() { Raise("Saved"); }

    // маленькая обложка: просим её, только когда строку показали
    public ImageSource Art
    {
        get
        {
            if (art == null && Song != null) art = Thumbs.Get(Song, img => { art = img; Raise("Art"); });
            return art;
        }
    }

    void Raise(string name)
    {
        PropertyChangedEventHandler h = PropertyChanged;
        if (h != null) h(this, new PropertyChangedEventArgs(name));
    }
}

// служебная строка списка: шапка раздела, заголовки столбцов, «пусто». Не выделяется и не берёт фокус
sealed class PlainItem : ListBoxItem
{
    public PlainItem() { Focusable = false; }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e) { }
}

// круглая кнопка «играть/пауза» с залитым значком
sealed class RoundPlay : Border
{
    readonly System.Windows.Shapes.Path tri, bars;
    readonly ScaleTransform scale = new ScaleTransform(1, 1);
    bool playing;
    public event Action Click;

    public RoundPlay(double size, Brush back, Brush fore)
    {
        Width = Height = size;
        CornerRadius = new CornerRadius(size / 2);
        Background = back;
        Cursor = Cursors.Hand;
        double k = size * 0.34;
        tri = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 0,0 L 0,12 L 10.4,6 Z"), Fill = fore, Stroke = fore, StrokeThickness = size / 26, StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform, Width = k, Height = k * 1.1, Margin = new Thickness(k * 0.22, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        GeometryGroup two = new GeometryGroup();
        two.Children.Add(new RectangleGeometry(new Rect(0, 0, 3.4, 12), 0.8, 0.8));
        two.Children.Add(new RectangleGeometry(new Rect(6.6, 0, 3.4, 12), 0.8, 0.8));
        bars = new System.Windows.Shapes.Path
        {
            Data = two, Fill = fore, Stretch = Stretch.Uniform, Width = k * 0.86, Height = k, Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        Grid g = new Grid();
        g.Children.Add(tri);
        g.Children.Add(bars);
        Child = g;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = scale;
        MouseEnter += (s, e) => Zoom(1.05);
        MouseLeave += (s, e) => Zoom(1);
        MouseLeftButtonDown += (s, e) => { e.Handled = true; Zoom(0.93); CaptureMouse(); };
        MouseLeftButtonUp += (s, e) =>
        {
            e.Handled = true;
            ReleaseMouseCapture();
            Zoom(IsMouseOver ? 1.05 : 1);
            if (IsMouseOver && Click != null) Click();
        };
    }

    public bool Playing
    {
        get { return playing; }
        set
        {
            if (playing == value) return;
            playing = value;
            tri.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            bars.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            DoubleAnimation a = new DoubleAnimation(0.84, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = new QuadraticEase() };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
    }

    public void PerformClick() { if (Click != null) Click(); }

    void Zoom(double k)
    {
        DoubleAnimation a = new DoubleAnimation(k, TimeSpan.FromMilliseconds(120)) { EasingFunction = new QuadraticEase() };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }
}

// маленькие обложки треков и плейлистов: грузятся в фоне, сначала — попрошенные последними (их сейчас видно)
static class Thumbs
{
    static readonly object sync = new object();
    static readonly Dictionary<string, ImageSource> ready = new Dictionary<string, ImageSource>();
    static readonly Queue<string> age = new Queue<string>();
    static readonly HashSet<string> none = new HashSet<string>();
    static readonly Dictionary<string, List<Action<ImageSource>>> waiting = new Dictionary<string, List<Action<ImageSource>>>();
    static readonly Dictionary<string, Func<byte[]>> loaders = new Dictionary<string, Func<byte[]>>();
    static readonly List<string> stack = new List<string>();
    static int workers;
    public static Dispatcher Ui;

    public static ImageSource Get(Song s, Action<ImageSource> done)
    {
        if (s.Local)
        {
            string file = s.Location;
            return Get("f:" + file.ToLowerInvariant(), () => Library.Art(file), done);
        }
        string uri = s.CoverUri;
        return uri.Length == 0 ? null : Get("y:" + uri, () => Station.Picture(uri, "100x100"), done);
    }

    // готовая картинка или null; загрузится — done в потоке окна
    public static ImageSource Get(string key, Func<byte[]> load, Action<ImageSource> done)
    {
        lock (sync)
        {
            ImageSource img;
            if (ready.TryGetValue(key, out img)) return img;
            if (none.Contains(key)) return null;
            List<Action<ImageSource>> list;
            if (!waiting.TryGetValue(key, out list))
            {
                list = new List<Action<ImageSource>>();
                waiting[key] = list;
                loaders[key] = load;
            }
            list.Add(done);
            stack.Remove(key);
            stack.Add(key);
            /* быстро пролистали — давнее уже не на экране, его не грузим */
            while (stack.Count > 60)
            {
                string old = stack[0];
                stack.RemoveAt(0);
                waiting.Remove(old);
                loaders.Remove(old);
            }
            if (workers < 3) { workers++; Task.Run(new Action(Work)); }
        }
        return null;
    }

    static void Work()
    {
        while (true)
        {
            string key;
            Func<byte[]> load;
            lock (sync)
            {
                if (stack.Count == 0) { workers--; return; }
                key = stack[stack.Count - 1];
                stack.RemoveAt(stack.Count - 1);
                load = loaders[key];
            }
            ImageSource img = null;
            try { img = Decode(load(), 96); } catch { img = null; }
            List<Action<ImageSource>> calls;
            lock (sync)
            {
                if (img != null)
                {
                    ready[key] = img;
                    age.Enqueue(key);
                    while (age.Count > 500) ready.Remove(age.Dequeue());
                }
                else none.Add(key);
                if (waiting.TryGetValue(key, out calls)) waiting.Remove(key);
                loaders.Remove(key);
            }
            if (img == null || calls == null || Ui == null) continue;
            ImageSource got = img;
            Ui.BeginInvoke(new Action(() => { foreach (Action<ImageSource> a in calls) a(got); }));
        }
    }

    public static BitmapImage Decode(byte[] b, int width)
    {
        if (b == null) return null;
        BitmapImage img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.DecodePixelWidth = width;
        img.StreamSource = new MemoryStream(b);
        img.EndInit();
        img.Freeze();
        return img;
    }
}

sealed partial class PlayerWindow : Window
{
    // стекло, как у виджета: Windows размывает то, что под окном, поверх — затемнение и цвета обложки, панели — светлое стекло
    static readonly Color PanelColor = Color.FromRgb(0x12, 0x12, 0x12), Calm = Color.FromRgb(0x9A, 0xD8, 0xFF);
    static readonly Brush PanelBack = Ui.Brush(0x0E, 255, 255, 255),
        Ink = Ui.Brush(255, 0x12, 0x14, 0x1A), Line = Ui.Brush(0x1F, 255, 255, 255), CardBack = Ui.Brush(0x12, 255, 255, 255),
        MenuBack = Ui.Brush(0xF2, 0x1C, 0x1E, 0x25), TileBack = Ui.Brush(0x1F, 255, 255, 255), Outline = Ui.Brush(0x2E, 255, 255, 255);
    // цвет «включено» и того, что играет, — из обложки. Кисть каждый раз новая: WPF замораживает те, что попали в ресурсы
    static SolidColorBrush accentNow = Solid(Calm);
    static SolidColorBrush Gold { get { return accentNow; } }

    static SolidColorBrush Solid(Color c)
    {
        SolidColorBrush b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    void SetAccent(Color c)
    {
        if (accentNow.Color == c) return;
        accentNow = Solid(c);
        Resources["AccentBrush"] = accentNow;
    }
    const string QueueGlyph = "", FolderGlyph = "", ListGlyph = "", WaveGlyph = "", AddGlyph = "",
        UserGlyph = "", SearchGlyph = "", ShuffleGlyph = "", RepeatGlyph = "", RepeatOneGlyph = "",
        AgainGlyph = "", GearGlyph = "", CloseGlyph = "", PaneGlyph = "", LinkGlyph = "",
        CheckGlyph = "", ClockGlyph = "", DownloadGlyph = "", VideoGlyph = "";
    const double PaneWidth = 316, BarHeight = 104;
    public const string RunName = "ResonancePlayer";

    public Action CloseRequested;             // крестик: спрятать в трей или выйти — решает программа
    public Action CheckUpdates, Quit;

    // ---------- части окна ----------
    ColumnDefinition sideCol, paneGap, paneCol;
    readonly StackPanel side = new StackPanel();
    readonly StackPanel pageStack = new StackPanel();
    Border foot, pane, toast, headArt, topBack, nextCard;
    ListBox list;
    ScrollViewer page;
    PlainItem headItem, colsItem, emptyItem;
    Style plainStyle;
    StackPanel head, actions, empty;
    FrameworkElement topName;
    GradientStop headStop, paneStop;
    SolidColorBrush topTint;
    Rectangle headPicture, barPicture, npPicture, nextPicture;
    TextBlock kindText, heading, info, status, headGlyph, topTitle, toastText, toastGlyph;
    TextBox search;
    Grid searchBox, npArt;
    TextBlock barTitle, barArtist, tCur, tDur, sourceName;
    TextBlock npTitle, npArtist, whereName, whereNote, stationText, nextTitle, nextArtist;
    IconButton shuffle, prev, next, repeat, barLike, barDislike, paneButton, queueButton, sourceButton, volButton, npLike, npDislike, youtubeClipButton;
    RoundPlay play, topPlay, headPlayButton;
    SeekBar seek, loud;
    Image npGlow;
    DropShadowEffect headGlow, barGlow;   // свечение плиток и обложки, как у виджета
    WrapPanel npTools, stationTools;
    DispatcherTimer tick, toastHide;
    readonly Random random = new Random();

    // ---------- состояние ----------
    string view, lastView = "all";
    List<Song> songs = new List<Song>();
    List<SongRow> rows = new List<SongRow>();
    List<YmList> ym = new List<YmList>();
    readonly Dictionary<string, List<Song>> ymSongs = new Dictionary<string, List<Song>>();
    bool ymLoading, ymFailed, listLoading, listFailed, logged, instant, topShown;
    double topBackTarget = -1;
    int ticket;
    string barCover = "", headCover = "", footKey = "", stationKey = "", nextKey = "", activeSourceView = "";
    string stationSourceView = "", stationWaveId = "";
    Action headPlay;                          // большая кнопка «играть» в шапке раздела
    Popup menu;
    ContextMenu settingsMenu;
    bool transferringToStation;
    Func<Snapshot> snapper;
    Snapshot now = new Snapshot();            // что сейчас играет, где бы ни играло
    double volume = -1, muteFrom = 0.5;
    DateTime loudAt = DateTime.MinValue, volumeAt = DateTime.MinValue, rateAt = DateTime.MinValue, askedAt = DateTime.MinValue;
    string rateId = "", loginLink = "";
    bool rateLike, rateDislike, liked, disliked;
    Image loginQr;
    TextBlock loginState;
    static readonly Dictionary<string, BitmapImage> big = new Dictionary<string, BitmapImage>();
    static readonly Queue<string> bigAge = new Queue<string>();

    public PlayerWindow()
    {
        Library.Load();
        view = Library.Section;
        Sources.Choice = Library.Source;
        Thumbs.Ui = Dispatcher;
        snapper = Sources.Snap;
        Title = "Resonance Плеер";
        Frameless();
        Rect area = SystemParameters.WorkArea;
        MinWidth = 640; MinHeight = 520;
        Width = Math.Max(MinWidth, Math.Min(Library.Width, area.Width - 32));
        Height = Math.Max(MinHeight, Math.Min(Library.Height, area.Height - 32));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.Transparent;
        Foreground = Ui.White;
        FontFamily = Ui.Text;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        Resources.Add(typeof(ScrollBar), Xaml<Style>(ScrollStyle));
        Resources.Add(typeof(TextBox), Xaml<Style>(BoxStyle));
        Resources["AlbumCol"] = Star(0.75);
        Resources["AccentBrush"] = Gold;
        plainStyle = Xaml<Style>(PlainStyle);
        SourceInitialized += (s, e) =>
        {
            Chrome(this, 0);
            /* размытие делает Windows, как у виджета; нет его — плотный тёмный фон */
            if (!Frost(this)) tint.Fill = new LinearGradientBrush(Color.FromRgb(0x26, 0x29, 0x34), Color.FromRgb(0x15, 0x17, 0x1D), 90);
        };
        StateChanged += (s, e) => SyncYouTubeWindow();
        IsVisibleChanged += (s, e) => SyncYouTubeWindow();
        Closing += (s, e) => { e.Cancel = true; Remember(); if (CloseRequested != null) CloseRequested(); else Hide(); };
        SizeChanged += (s, e) =>
        {
            Fit(ActualWidth);
            if (WindowState == WindowState.Normal && IsLoaded) { Library.Width = ActualWidth; Library.Height = ActualHeight; }
        };

        Grid root = new Grid();
        rootGrid = root;
        /* под всем — цвета обложки, размытые до пятен; поверх — затемнение для читаемости, как у виджета */
        washLayer = new Grid { IsHitTestVisible = false, ClipToBounds = true };
        washA = WashImage();
        washB = WashImage();
        washLayer.Children.Add(washA);
        washLayer.Children.Add(washB);
        tint = new Rectangle { IsHitTestVisible = false, Fill = new LinearGradientBrush(Color.FromArgb(0x6E, 0x12, 0x14, 0x1A), Color.FromArgb(0xA8, 0x0C, 0x0E, 0x12), 35) };
        Grid.SetRowSpan(washLayer, 3);
        Grid.SetRowSpan(tint, 3);
        root.Children.Add(washLayer);
        root.Children.Add(tint);
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TopHeight) });
        root.RowDefinitions.Add(new RowDefinition { Height = Star(1) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(BarHeight) });
        root.Children.Add(TopRow());
        Grid body = new Grid { Margin = new Thickness(8, 0, 8, 0) };
        Grid.SetRow(body, 1);
        sideCol = new ColumnDefinition { Width = new GridLength(272) };
        paneGap = new ColumnDefinition { Width = new GridLength(8) };
        paneCol = new ColumnDefinition { Width = new GridLength(PaneWidth) };
        body.ColumnDefinitions.Add(sideCol);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        body.ColumnDefinitions.Add(paneGap);
        body.ColumnDefinitions.Add(paneCol);
        body.RowDefinitions.Add(new RowDefinition { Height = Star(1) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        UIElement sidebar = SidePanel();
        Grid.SetRowSpan(sidebar, 2);
        body.Children.Add(sidebar);
        UIElement middle = MainPanel();
        Grid.SetColumn(middle, 2);
        body.Children.Add(middle);
        pane = Pane();
        Grid.SetColumn(pane, 4);
        body.Children.Add(pane);
        UIElement dock = YouTubeDock();
        Grid.SetRow(dock, 1);
        Grid.SetColumn(dock, 2);
        Grid.SetColumnSpan(dock, 3);
        body.Children.Add(dock);
        root.Children.Add(body);
        UIElement bottom = Bar();
        Grid.SetRow(bottom, 2);
        root.Children.Add(bottom);
        UIElement toaster = Toaster();
        Grid.SetRow(toaster, 1);
        root.Children.Add(toaster);
        UIElement pairing = PairBox();   // код другого устройства — прямо в окне
        Grid.SetRow(pairing, 1);
        root.Children.Add(pairing);
        Content = root;
        ShowPane(Library.NowPane);
        PaneTab("track");
        ShowSleep();
        /* боковые кнопки мыши — назад и вперёд по разделам */
        PreviewMouseDown += (s, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1) { e.Handled = true; Travel(-1); }
            else if (e.ChangedButton == MouseButton.XButton2) { e.Handled = true; Travel(1); }
        };

        PreviewKeyDown += Keys;
        AllowDrop = true;
        DragOver += (s, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy
                : e.Data.GetDataPresent(DataFormats.UnicodeText) || e.Data.GetDataPresent(DataFormats.Text) ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (s, e) =>
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null) Dropped(files); else PlayFrom(DroppedText(e.Data));
        };

        Library.Changed += () => Dispatcher.BeginInvoke(new Action(OnLibrary));
        Engine.Changed += OnEngine;
        Engine.Problem += m => Toast(m, false);
        Downloads.Changed += () => Dispatcher.BeginInvoke(new Action(OnDownloads));
        Downloads.Finished += (ok, bad) => Toast(bad == 0 ? "Скачано: " + Count(ok) + " — играют и без сети" : "Скачано " + ok + ", не получилось " + bad + " — видимо, их Яндекс не отдаёт", bad == 0);
        tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        tick.Tick += (s, e) => { if (IsVisible) Refresh(); };
        tick.Start();
        toastHide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
        toastHide.Tick += (s, e) => { toastHide.Stop(); Ui.Fade(toast, 0, 300); };

        Engine.BlockTransition = () => SleepOn;
        Engine.UpdateOutputs();
        InitDevices();
        logged = Station.LoggedIn;
        Library.Scan();
        if (logged) LoadYmLists();
        Go(view);
        Refresh();
    }

    public void Open()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Refresh();
    }

    public void Remember() { Library.Save(); }

    public void Notify(string text, bool ok) { Toast(text, ok); }

    static GridLength Star(double k) { return new GridLength(k, GridUnitType.Star); }

    static T Xaml<T>(string text) { return (T)XamlReader.Parse(text.Replace("NS ", Ns + " ")); }

    static TextBlock Centered(TextBlock t)
    {
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Center;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    // заголовок окна в тон фону: тёмный на Windows 10 и 11, на Windows 11 — того же цвета, что окно
    static void Chrome(Window w, int caption)
    {
        IntPtr h = new WindowInteropHelper(w).Handle;
        int on = 1, text = 0xD8D8D8, edge = 0x3C3C3C;
        try
        {
            Glass.DwmSetWindowAttribute(h, 20, ref on, 4);
            Glass.DwmSetWindowAttribute(h, 35, ref caption, 4);
            Glass.DwmSetWindowAttribute(h, 36, ref text, 4);
            Glass.DwmSetWindowAttribute(h, 34, ref edge, 4);
            int round = 2;
            Glass.DwmSetWindowAttribute(h, 33, ref round, 4);
        }
        catch { }
    }

    // стеклянная панель: чуть светлее фона, скругление как у виджета и светлый край
    static Border Plate(UIElement child)
    {
        Border b = new Border { Background = PanelBack, BorderBrush = Edge(), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20), Child = child };
        b.SizeChanged += (s, e) => b.Clip = new RectangleGeometry(new Rect(0, 0, b.ActualWidth, b.ActualHeight), 20, 20);
        return b;
    }

    // край стекла: сверху слева светлее, как блик
    static Brush Edge()
    {
        LinearGradientBrush g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x3A, 255, 255, 255), 0));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x12, 255, 255, 255), 0.5));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x1E, 255, 255, 255), 1));
        return g;
    }

    // ---------- цвета обложки под стеклом ----------
    Grid washLayer;
    Image washA, washB;
    Rectangle tint;
    bool washFront;
    const double WashOpacity = 0.5;

    static Image WashImage()
    {
        /* картинка уже размыта и маленькая — растягивать её дёшево, окно меняет размер без рывков */
        Image i = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
        RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.Linear);
        return i;
    }

    // обложка, размытая до цветных пятен один раз: маленькая картинка вместо размытия всего окна на каждом кадре
    static BitmapSource Soft(BitmapSource src)
    {
        if (src == null) return null;
        const int W = 192, H = 120, Pad = 40;
        Image pic = new Image { Source = src, Stretch = Stretch.UniformToFill, Width = W + Pad * 2, Height = H + Pad * 2, Margin = new Thickness(-Pad), Effect = new BlurEffect { Radius = 16, KernelType = KernelType.Gaussian } };
        Grid g = new Grid { Width = W, Height = H, ClipToBounds = true };
        g.Children.Add(pic);
        g.Measure(new Size(W, H));
        g.Arrange(new Rect(0, 0, W, H));
        RenderTargetBitmap rt = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rt.Render(g);
        rt.Freeze();
        return rt;
    }

    // новая обложка проявляется поверх старой
    void Wash(BitmapSource img)
    {
        Image next = washFront ? washA : washB, old = washFront ? washB : washA;
        washFront = !washFront;
        washLayer.Children.Remove(next);
        washLayer.Children.Add(next);
        next.Source = Soft(img);
        Ui.Show(next, 0);
        if (instant) { Ui.Show(next, img != null ? WashOpacity : 0); Ui.Show(old, 0); return; }
        Ui.Fade(next, img != null ? WashOpacity : 0, 900);
        Ui.Fade(old, 0, 900);
    }

    // узкое окно: левая колонка уже
    bool narrowBar, microBar;

    /* окно уже — освобождаем место для списка, плавно: панель «Сейчас играет» складывается (её можно открыть кнопкой),
       ещё уже — слева остаются одни значки, а внизу — только главные кнопки */
    bool rail, paneFits = true, paneForced, tinyBar;
    ColumnDefinition[] barCols;
    const double RailWidth = 80;

    void Fit(double width)
    {
        int ms = IsLoaded && !instant ? 260 : 0;
        bool thin = width < 900;
        if (thin != rail) { rail = thin; footKey = ""; BuildSide(); ShowFoot(Station.Snap()); }
        Smooth.Column(sideCol, thin ? RailWidth : width < 1240 ? 236 : 272, ms);
        bool fits = width >= 1180;
        if (fits != paneFits) { paneFits = fits; paneForced = false; ApplyPane(ms); }
        searchBox.Width = width < 760 ? 220 : width < 1120 ? 300 : 440;
        narrowBar = width < 1180;
        tinyBar = width < 820;
        loud.Width = tinyBar ? 64 : narrowBar ? 84 : 104;
        /* узко: середина — сколько нужно кнопкам и полосе, остальное — названию трека */
        bool micro = width < 740;   // совсем узко: без «вперемешку», повтора и ползунка громкости
        microBar = micro;
        loud.Visibility = micro ? Visibility.Collapsed : Visibility.Visible;
        PaintModes();
        barCols[1].Width = micro ? new GridLength(190) : tinyBar ? new GridLength(250) : Star(1.3);
        barCols[2].Width = tinyBar ? GridLength.Auto : Star(1);
        Visibility extra = tinyBar ? Visibility.Collapsed : Visibility.Visible;
        lyricsButton.Visibility = sleepButton.Visibility = sourceButton.Visibility = extra;
        barDislike.Visibility = tinyBar ? Visibility.Collapsed : barDislike.Visibility;
    }

    // ---------- слева: библиотека ----------
    UIElement SidePanel()
    {
        Grid g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = Star(1) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ScrollViewer sv = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Padding = new Thickness(8, 12, 8, 8) };
        Soften(sv, sv);
        Grid.SetRow(sv, 1);
        g.Children.Add(sv);
        foot = new Border { Margin = new Thickness(8, 6, 8, 8), CornerRadius = new CornerRadius(14), Background = CardBack, Padding = new Thickness(10, 9, 6, 9) };
        Grid.SetRow(foot, 2);
        g.Children.Add(foot);
        return Plate(g);
    }

    void BuildSide()
    {
        side.Children.Clear();
        Section("Моя музыка", null);
        LibRow("all", Tile(Ui.Note, Color.FromRgb(0x45, 0x6C, 0xD8), Color.FromRgb(0x1F, 0x2E, 0x6B), null), "Все треки",
            Library.Scanning && Library.Songs.Count == 0 ? "Читаю музыку…" : Count(Library.Songs.Count));
        int queued = ToDevice ? peerQueueSongs.Count : Engine.Future().Count + (Engine.Current != null ? 1 : 0);
        LibRow("queue", Tile(QueueGlyph, Color.FromRgb(0x2F, 0x9E, 0x83), Color.FromRgb(0x14, 0x45, 0x3A), null), "Очередь", queued > 0 ? Count(queued) : "Пока пусто");
        LibRow("folders", Tile(FolderGlyph, Color.FromRgb(0xC8, 0x8E, 0x2A), Color.FromRgb(0x5A, 0x3B, 0x10), null), "Папки с музыкой",
            Plural(Library.Folders.Count, "папка", "папки", "папок"));
        int saved = Downloads.Songs().Count;
        if (saved > 0 || Library.YmHere) LibRow("saved", Tile(DownloadGlyph, Color.FromRgb(0x1F, 0xA3, 0xC4), Color.FromRgb(0x0B, 0x3D, 0x4E), null), "Скачанное", saved > 0 ? Count(saved) + " · без сети" : "Пока пусто");

        Section("Сервисы", null);
        LibRow("ytm", Tile(Ui.Play, YouTubeRed, YouTubeDark, null), YouTubeMusic.Name, "Песни и плейлисты");

        Section("Плейлисты", () => NewList(null));
        foreach (LocalList l in Library.Lists)
            LibRow("pl:" + l.Name, Tile(ListGlyph, Color.FromRgb(0x8E, 0x5B, 0xD6), Color.FromRgb(0x3A, 0x22, 0x63), null), l.Name, Count(l.Files.Count));
        if (Library.Lists.Count == 0) Hint("Свои плейлисты — кнопка «+» или правый клик по треку");

        Section("Яндекс Музыка", null);
        if (Station.LoggedIn)
        {
            LibRow("ym:wave", Tile(WaveGlyph, Color.FromRgb(0xF2, 0xB1, 0x2C), Color.FromRgb(0x8A, 0x4A, 0x08), null), "Моя волна", "Поток под ваш вкус");
            List<Song> mine;
            LibRow("ym:3", Tile(Ui.HeartFill, Color.FromRgb(0xE5, 0x4B, 0x6A), Color.FromRgb(0x6E, 0x16, 0x2C), null), "Мне нравится",
                ymSongs.TryGetValue("3", out mine) ? Count(mine.Count) : "");
            foreach (YmList l in ym)
                LibRow("ym:" + l.Kind, Tile(ListGlyph, Color.FromRgb(0xB8, 0x8A, 0x1E), Color.FromRgb(0x45, 0x30, 0x0A), l.Cover), l.Title, Count(l.Count));
            if (ymLoading) Hint("Загружаю плейлисты…");
            if (ymFailed) Act(AgainGlyph, "Загрузить ещё раз", LoadYmLists);
        }
        else LibRow("login", Tile(UserGlyph, Color.FromRgb(0xF2, 0xB1, 0x2C), Color.FromRgb(0x8A, 0x4A, 0x08), null), "Войти в Яндекс", "Плейлисты, лайки и Станция");
    }

    void Section(string text, Action add)
    {
        if (rail) { if (side.Children.Count > 0) side.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(14, 10, 14, 10) }); return; }
        Grid g = new Grid { Margin = new Thickness(10, side.Children.Count == 0 ? 4 : 20, 2, 6) };
        TextBlock t = Ui.Label(text, 13.5, Ui.White, FontWeights.Bold, Ui.Text);
        t.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(t);
        if (add != null)
        {
            IconButton plus = new IconButton(AddGlyph, 28, 12, false);
            plus.HorizontalAlignment = HorizontalAlignment.Right;
            plus.GlyphBrush = Ui.Dim;
            Ui.Tip(plus, "Новый плейлист");
            plus.Click += add;
            g.Children.Add(plus);
        }
        side.Children.Add(g);
    }

    void Hint(string text)
    {
        if (rail) return;
        TextBlock t = Ui.Label(text, 12, Ui.Faint, FontWeights.Normal, Ui.Text);
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(10, 2, 10, 8);
        side.Children.Add(t);
    }

    void Act(string glyph, string text, Action act)
    {
        if (rail) return;
        StackPanel p = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock icon = Ui.Label(glyph, 13, Ui.Dim, FontWeights.Normal, Ui.Icons);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 1, 10, 0);
        p.Children.Add(icon);
        p.Children.Add(Ui.Label(text, 13, Ui.Dim, FontWeights.Normal, Ui.Text));
        Border b = new Border { Child = p, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        b.MouseLeftButtonUp += (s, e) => act();
        side.Children.Add(b);
    }

    // строка библиотеки: квадратик, название и что внутри
    void LibRow(string key, FrameworkElement tile, string title, string sub)
    {
        bool chosen = key == view;
        Grid g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0) };
        words.Children.Add(Ui.Label(title, 14, Ui.White, chosen ? FontWeights.SemiBold : FontWeights.Normal, Ui.Text));
        TextBlock s = Ui.Label(sub, 12, Ui.Faint, FontWeights.Normal, Ui.Text);
        s.Margin = new Thickness(0, 2, 0, 0);
        words.Children.Add(s);
        Grid.SetColumn(words, 1);
        g.Children.Add(tile);
        g.Children.Add(words);
        SolidColorBrush bg = Ui.Brush((byte)(chosen ? 0x1F : 0), 255, 255, 255);
        Border b = new Border { Child = g, CornerRadius = new CornerRadius(14), Padding = new Thickness(8, 7, 8, 7), Background = bg, Cursor = Cursors.Hand };
        if (rail)
        {
            /* узкое окно: только квадратик, название — подсказкой */
            words.Visibility = Visibility.Collapsed;
            b.Padding = new Thickness(4, 4, 4, 4);
            b.HorizontalAlignment = HorizontalAlignment.Center;
            b.ToolTip = title;
        }
        b.MouseEnter += (x, e) => { if (!chosen) Ui.Tint(bg, Color.FromArgb(0x14, 255, 255, 255), 100); };
        b.MouseLeave += (x, e) => { if (!chosen) Ui.Tint(bg, Color.FromArgb(0, 255, 255, 255), 150); };
        b.MouseLeftButtonUp += (x, e) => Go(key);
        side.Children.Add(b);
    }

    // квадратик раздела: цвет и значок, у плейлиста Яндекса — его обложка
    FrameworkElement Tile(string glyph, Color from, Color to, string cover)
    {
        Grid g = new Grid { Width = 46, Height = 46 };
        g.Children.Add(new Border { CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(from) });
        g.Children.Add(Centered(Ui.Label(glyph, 17, Ui.White, FontWeights.Normal, Ui.Icons)));
        if (!string.IsNullOrEmpty(cover))
        {
            Rectangle pic = new Rectangle { RadiusX = 12, RadiusY = 12 };
            g.Children.Add(pic);
            string uri = cover;
            ImageSource got = Thumbs.Get("y:" + uri, () => Station.Picture(uri, "100x100"), img => pic.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill });
            if (got != null) pic.Fill = new ImageBrush(got) { Stretch = Stretch.UniformToFill };
        }
        return g;
    }

    // внизу левой колонки: аккаунт Яндекса, Станция и настройки
    void ShowFoot(Snapshot st)
    {
        bool signed = Station.LoggedIn;
        string login = signed ? Station.Login : "";
        string line = !signed ? "Плейлисты, лайки и Станция"
            : st.Phase == "connected" ? Speaker(st.Name) + " на связи"
            : st.Phase == "connecting" ? "Подключаюсь к Станции…" : st.Note.Length > 0 ? "Станции в сети нет" : "Ищу Станцию в сети…";
        string key = signed + "|" + login + "|" + line + "|" + rail;
        if (key == footKey) return;
        footKey = key;
        Grid g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Border avatar = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17), VerticalAlignment = VerticalAlignment.Center,
            Background = Ui.Brush(0x2A, 255, 255, 255)   // плоское стекло, как всё остальное
        };
        avatar.Child = signed && login.Length > 0 ? Centered(Ui.Label(login.Substring(0, 1).ToUpperInvariant(), 15, Ui.White, FontWeights.Bold, Ui.Text))
            : Centered(Ui.Label(UserGlyph, 14, Ui.White, FontWeights.Normal, Ui.Icons));
        StackPanel t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0), Background = Brushes.Transparent };
        t.Children.Add(Ui.Label(signed ? (login.Length > 0 ? login : "Яндекс ID") : "Войти в Яндекс", 13.5, Ui.White, FontWeights.SemiBold, Ui.Text));
        TextBlock sub = Ui.Label(line, 12, Ui.Faint, FontWeights.Normal, Ui.Text);
        sub.Margin = new Thickness(0, 1, 0, 0);
        t.Children.Add(sub);
        Grid.SetColumn(t, 1);
        IconButton gear = new IconButton(GearGlyph, 34, 15, false);
        gear.GlyphBrush = Ui.Dim;
        Ui.Tip(gear, "Настройки");
        gear.Click += () => ShowSettings(gear);
        Grid.SetColumn(gear, 2);
        g.Children.Add(avatar);
        g.Children.Add(t);
        g.Children.Add(gear);
        if (!signed)
        {
            t.Cursor = avatar.Cursor = Cursors.Hand;
            t.MouseLeftButtonUp += (s, e) => Go("login");
            avatar.MouseLeftButtonUp += (s, e) => Go("login");
        }
        if (rail)
        {
            /* узко: только шестерёнка */
            avatar.Visibility = t.Visibility = Visibility.Collapsed;
            gear.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(gear, 0);
            Grid.SetColumnSpan(gear, 3);
        }
        foot.Padding = rail ? new Thickness(2, 6, 2, 6) : new Thickness(10, 9, 6, 9);
        foot.Child = g;
    }

    // ---------- середина ----------
    UIElement MainPanel()
    {
        Grid main = new Grid();
        list = new ListBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Margin = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, FocusVisualStyle = null
        };
        list.ItemTemplate = Xaml<DataTemplate>(RowTemplate);
        list.ItemContainerStyle = Xaml<Style>(ItemStyle);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Hidden);   // без полосы — листается колесом и клавишами
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        list.MouseDoubleClick += (s, e) => { SongRow r = RowAt(e.OriginalSource); if (r != null && e.ChangedButton == MouseButton.Left) PlayRow(r); };
        list.KeyDown += (s, e) => { SongRow r = list.SelectedItem as SongRow; if (e.Key == Key.Enter && r != null) { e.Handled = true; PlayRow(r); } };
        list.PreviewMouseRightButtonUp += (s, e) => { SongRow r = RowAt(e.OriginalSource); if (r == null) return; e.Handled = true; list.SelectedItem = r; RowMenu(r); };
        list.PreviewMouseLeftButtonDown += (s, e) =>
        {
            /* «играть» вместо номера строки под мышью */
            if (!Tagged(e.OriginalSource, "play")) return;
            SongRow r = RowAt(e.OriginalSource);
            if (r == null) return;
            e.Handled = true;
            list.SelectedItem = r;
            if (r.Current) PlayPause(); else PlayRow(r);
        };
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => { if (list.Visibility == Visibility.Visible) OnScroll(e.VerticalOffset); }));
        Soften(list, null);
        Smooth.Scroll(list, () => Inner<ScrollViewer>(list));
        main.Children.Add(list);

        page = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false, Visibility = Visibility.Collapsed, Content = pageStack };
        Soften(page, page);
        Smooth.Scroll(page, () => page);
        page.ScrollChanged += (s, e) => { if (page.Visibility == Visibility.Visible) OnScroll(e.VerticalOffset); };
        page.LayoutUpdated += (s, e) => LoadYouTubeCovers();
        main.Children.Add(page);

        BuildHead();
        headItem = Plain(null);
        colsItem = Plain(Columns());
        empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(40, 36, 40, 40) };
        emptyItem = Plain(empty);
        main.Children.Add(TopBar());
        Border plate = Plate(main);
        plate.SizeChanged += (s, e) => { mainWidth = e.NewSize.Width; Squeeze(); };
        return plate;
    }

    /* прокручиваемое мягко тает у края, за которым ещё что-то есть, — вместо резкой линии обреза.
       viewer — его прокрутка; null — найти внутри (у списка) */
    static void Soften(FrameworkElement area, ScrollViewer viewer)
    {
        const double Fade = 28;
        LinearGradientBrush mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        GradientStop top0 = new GradientStop(Colors.Black, 0), top1 = new GradientStop(Colors.Black, 0), low1 = new GradientStop(Colors.Black, 1), low0 = new GradientStop(Colors.Black, 1);
        mask.GradientStops.Add(top0); mask.GradientStops.Add(top1); mask.GradientStops.Add(low1); mask.GradientStops.Add(low0);
        area.OpacityMask = mask;
        Action paint = () =>
        {
            ScrollViewer v = viewer ?? Inner<ScrollViewer>(area);
            double h = area.ActualHeight;
            if (v == null || h <= Fade * 2) return;
            double k = Fade / h;
            bool up = v.VerticalOffset > 1, down = v.VerticalOffset < v.ScrollableHeight - 1;
            top0.Color = up ? Colors.Transparent : Colors.Black;
            top1.Offset = k;
            low1.Offset = 1 - k;
            low0.Color = down ? Colors.Transparent : Colors.Black;
        };
        area.SizeChanged += (s, e) => paint();
        area.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => paint()));
    }

    PlainItem Plain(object content) { return new PlainItem { Content = content, Style = plainStyle }; }

    // ширина строки крупным шрифтом заголовка
    double TextWidth(string text, double size)
    {
        if (text.Length == 0) return 0;
        FormattedText f = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Ui.Display, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), size, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return f.WidthIncludingTrailingWhitespace;
    }

    double mainWidth = 700;

    // узкая середина: без столбца «Альбом», поиск и обложка меньше, длинное название — мельче и в две строки
    void Squeeze()
    {
        double w = mainWidth;
        Resources["AlbumCol"] = w < 600 ? new GridLength(0) : Star(0.75);
        double tile = w < 620 ? 136 : 188;
        headArt.Width = headArt.Height = tile;
        headGlyph.FontSize = tile * 0.35;
        string title = heading.Text;
        double size = title.Length <= 14 ? 52 : title.Length <= 22 ? 42 : title.Length <= 32 ? 34 : 28;
        double room = Math.Max(150, w - (headArt.Visibility == Visibility.Visible ? tile + 24 : 0) - 24 * 2 - 16);
        /* самое длинное слово должно влезть в строку, всё название — в две */
        string longest = "";
        foreach (string word in title.Split(' ')) if (word.Length > longest.Length) longest = word;
        double one = TextWidth(longest, size);
        if (one > room) size *= room / one;
        double all = TextWidth(title, size);
        if (all > room * 1.9) size *= room * 1.9 / all;
        else if (all > room && all * 0.72 <= room) size *= room / all;   // короткое название — чуть мельче, но в одну строку
        heading.FontSize = Math.Max(22, Math.Floor(size));
        heading.MaxHeight = heading.FontSize * 2.9;   // две строки: межстрочный у этого шрифта — около 1,33 кегля
    }

    // шапка раздела: большая обложка, название и кнопки; уезжает вверх вместе со списком
    void BuildHead()
    {
        headStop = new GradientStop(Color.FromRgb(0x2A, 0x43, 0x86), 0);
        LinearGradientBrush band = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        band.GradientStops.Add(headStop);
        band.GradientStops.Add(new GradientStop(Color.FromArgb(0, PanelColor.R, PanelColor.G, PanelColor.B), 1));
        head = new StackPanel { Background = band };
        Grid top = new Grid { Margin = new Thickness(24, 60, 24, 0) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        headArt = new Border { Width = 188, Height = 188, CornerRadius = new CornerRadius(18), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 24, 0) };
        headGlow = new DropShadowEffect { BlurRadius = 70, ShadowDepth = 0, Opacity = 0.8, Color = Calm };
        headArt.Effect = headGlow;
        Grid inside = new Grid();
        headGlyph = Centered(Ui.Label(Ui.Note, 66, Ui.White, FontWeights.Normal, Ui.Icons));
        headPicture = new Rectangle { RadiusX = 18, RadiusY = 18 };
        inside.Children.Add(headGlyph);
        inside.Children.Add(headPicture);
        headArt.Child = inside;
        top.Children.Add(headArt);
        StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        kindText = Ui.Label("", 13, Ui.White, FontWeights.SemiBold, Ui.Text);
        heading = Ui.Label("", 52, Ui.White, FontWeights.Bold, Ui.Display);
        heading.Margin = new Thickness(0, 2, 0, 10);
        heading.TextWrapping = TextWrapping.Wrap;
        info = Ui.Label("", 13.5, Ui.Dim, FontWeights.Normal, Ui.Text);
        words.Children.Add(kindText);
        words.Children.Add(heading);
        words.Children.Add(info);
        Grid.SetColumn(words, 1);
        top.Children.Add(words);
        head.Children.Add(top);
        actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 26, 24, 22), MinHeight = 56 };
        head.Children.Add(actions);
    }

    // верхняя полоса: поиск, а когда шапка уехала — название раздела и «играть» на её цвете
    UIElement TopBar()
    {
        Grid bar = new Grid { Height = 58, VerticalAlignment = VerticalAlignment.Top };
        topTint = new SolidColorBrush(Color.FromRgb(0x1D, 0x2F, 0x5E));
        topBack = new Border { Background = topTint, Opacity = 0, CornerRadius = new CornerRadius(20, 20, 0, 0), IsHitTestVisible = false, Margin = new Thickness(0, 0, 0, -26) };
        // снизу полоса не обрывается линией, а растворяется
        LinearGradientBrush soft = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        soft.GradientStops.Add(new GradientStop(Colors.Black, 0));
        soft.GradientStops.Add(new GradientStop(Colors.Black, 0.55));
        soft.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, 0, 0, 0), 0.78));
        soft.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        topBack.OpacityMask = soft;
        bar.Children.Add(topBack);
        Grid row = new Grid { Margin = new Thickness(20, 0, 16, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        StackPanel name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        topPlay = new RoundPlay(40, Brushes.White, Ink);
        topPlay.Click += () => { if (headPlay != null) headPlay(); };
        topTitle = Ui.Label("", 20, Ui.White, FontWeights.Bold, Ui.Display);
        topTitle.VerticalAlignment = VerticalAlignment.Center;
        topTitle.Margin = new Thickness(12, 0, 0, 2);
        topTitle.MaxWidth = 340;
        name.Children.Add(topPlay);
        name.Children.Add(topTitle);
        topName = name;
        row.Children.Add(name);
        status = Ui.Label("", 12, Ui.Faint, FontWeights.Normal, Ui.Text);
        status.VerticalAlignment = VerticalAlignment.Center;
        status.HorizontalAlignment = HorizontalAlignment.Right;
        status.Margin = new Thickness(16, 0, 16, 0);
        Grid.SetColumn(status, 1);
        row.Children.Add(status);
        bar.Children.Add(row);
        return bar;
    }

    void OnScroll(double offset)
    {
        /* полоса проступает, только когда шапка почти уехала (кнопка «играть» уходит под неё),
           и не прыгает за колесом мыши, а плавно догоняет нужную прозрачность */
        double back = Math.Round(Math.Max(0, Math.Min(1, (offset - 150) / 110)), 2);
        if (back != topBackTarget)
        {
            topBackTarget = back;
            if (instant) { topBack.BeginAnimation(UIElement.OpacityProperty, null); topBack.Opacity = back; }
            else topBack.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(back, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        bool show = offset > 230 && headPlay != null;
        if (show == topShown) return;
        topShown = show;
        topName.IsHitTestVisible = show;
        if (show) topName.Visibility = Visibility.Visible;
        TranslateTransform slide = topName.RenderTransform as TranslateTransform;
        if (slide == null) topName.RenderTransform = slide = new TranslateTransform();
        if (instant)
        {
            topName.BeginAnimation(UIElement.OpacityProperty, null);
            topName.Opacity = show ? 1 : 0;
            if (!show) topName.Visibility = Visibility.Collapsed;
            return;
        }
        // название с кнопкой мягко выезжают сверху и так же уходят
        IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(show ? -10 : 0, show ? 0 : -6, TimeSpan.FromMilliseconds(show ? 320 : 200)) { EasingFunction = ease });
        DoubleAnimation fade = new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 300 : 180)) { EasingFunction = ease };
        if (!show) fade.Completed += (s, e) => { if (!topShown) topName.Visibility = Visibility.Collapsed; };
        topName.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    void ScrollTop()
    {
        ScrollViewer v = Inner<ScrollViewer>(list);
        if (v != null) v.ScrollToTop();
        page.ScrollToTop();
        OnScroll(0);
    }

    Grid Columns()
    {
        Grid g = new Grid { Margin = new Thickness(24, 0, 24, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1.3) });
        ColumnDefinition album = new ColumnDefinition();
        album.SetResourceReference(ColumnDefinition.WidthProperty, "AlbumCol");
        g.ColumnDefinitions.Add(album);
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        string[] names = { "#", "Название", "Альбом" };
        for (int i = 0; i < names.Length; i++)
        {
            TextBlock t = Ui.Label(names[i], 13, Ui.Faint, FontWeights.Normal, Ui.Text);
            t.Margin = new Thickness(0, 0, i == 0 ? 10 : 0, 9);
            if (i == 0) t.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        TextBlock clock = Ui.Label(ClockGlyph, 13, Ui.Faint, FontWeights.Normal, Ui.Icons);
        clock.HorizontalAlignment = HorizontalAlignment.Right;
        clock.Margin = new Thickness(0, 1, 8, 9);
        Grid.SetColumn(clock, 3);
        g.Children.Add(clock);
        Border rule = new Border { Height = 1, Background = Line, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-12, 0, -12, 0) };
        Grid.SetColumnSpan(rule, 4);
        g.Children.Add(rule);
        return g;
    }

    // ---------- справа: что играет сейчас ----------
    Border Pane()
    {
        Grid g = new Grid();
        paneStop = new GradientStop(Color.FromRgb(0x2E, 0x2E, 0x36), 0);
        LinearGradientBrush band = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        band.GradientStops.Add(paneStop);
        band.GradientStops.Add(new GradientStop(Color.FromArgb(0, PanelColor.R, PanelColor.G, PanelColor.B), 1));
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = Star(1) });
        Border bandBox = new Border { Height = 560, VerticalAlignment = VerticalAlignment.Top, Background = band, IsHitTestVisible = false };
        Grid.SetRowSpan(bandBox, 2);
        g.Children.Add(bandBox);
        StackPanel p = new StackPanel { Margin = new Thickness(16, 4, 16, 18) };

        Grid top = new Grid { Margin = new Thickness(14, 12, 10, 6) };
        StackPanel tabs = new StackPanel { Orientation = Orientation.Horizontal };
        tabTrack = TabChip("Сейчас играет", () => PaneTab("track"));
        tabLyrics = TabChip("Текст", () => PaneTab("lyrics"));
        tabs.Children.Add(tabTrack);
        tabs.Children.Add(tabLyrics);
        IconButton close = new IconButton(CloseGlyph, 30, 11, false);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.GlyphBrush = Ui.Dim;
        Ui.Tip(close, "Скрыть панель");
        close.Click += () => ShowPane(false);
        top.Children.Add(tabs);
        top.Children.Add(close);
        g.Children.Add(top);

        npArt = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        npGlow = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, IsHitTestVisible = false, Margin = new Thickness(18, 34, 18, 4), Effect = new BlurEffect { Radius = 60 } };
        Border plate = new Border
        {
            CornerRadius = new CornerRadius(18),
            Background = Ui.Brush(0x1A, 255, 255, 255),
            Child = Centered(Ui.Label(Ui.Note, 64, Ui.Faint, FontWeights.Normal, Ui.Icons))
        };
        npPicture = new Rectangle { RadiusX = 18, RadiusY = 18 };
        npArt.Children.Add(npGlow);
        npArt.Children.Add(plate);
        npArt.Children.Add(npPicture);
        npArt.SizeChanged += (s, e) => { if (double.IsNaN(npArt.Height) || Math.Abs(npArt.Height - e.NewSize.Width) > 0.5) npArt.Height = e.NewSize.Width; };
        p.Children.Add(npArt);

        Grid line = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        StackPanel names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        npTitle = Ui.Label("", 22, Ui.White, FontWeights.Bold, Ui.Display);
        npTitle.TextWrapping = TextWrapping.Wrap;
        npTitle.MaxHeight = 62;
        npArtist = Ui.Label("", 14, Ui.Dim, FontWeights.Normal, Ui.Text);
        npArtist.Margin = new Thickness(0, 3, 0, 0);
        names.Children.Add(npTitle);
        names.Children.Add(npArtist);
        line.Children.Add(names);
        npDislike = new IconButton(Ui.Dislike, 38, 16, false);
        npLike = new IconButton(Ui.Heart, 38, 17, false);
        Ui.Tip(npDislike, "Не нравится — сразу следующий трек");
        Ui.Tip(npLike, "Мне нравится");
        npDislike.Click += () => Rate(false);
        npLike.Click += () => Rate(true);
        npDislike.VerticalAlignment = npLike.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(npDislike, 1);
        Grid.SetColumn(npLike, 2);
        line.Children.Add(npDislike);
        line.Children.Add(npLike);
        p.Children.Add(line);

        npTools = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        Border shareButton = null;
        shareButton = Pill("Поделиться", Ui.Share, false, () => ShareMenu(shareButton));
        npTools.Children.Add(Small(shareButton));
        npTools.Children.Add(Small(Pill("Открыть в Яндекс Музыке", Ui.Open, false, OpenTrack)));
        p.Children.Add(npTools);

        // где играет: источник и его смена
        Grid where = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        where.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        where.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        where.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Border disc = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = Ui.Brush(0x24, 255, 255, 255) };
        disc.Child = Centered(Ui.Label(Ui.Speaker, 16, Ui.White, FontWeights.Normal, Ui.Icons));
        StackPanel wt = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        whereName = Ui.Label("", 14, Ui.White, FontWeights.SemiBold, Ui.Text);
        whereNote = Ui.Label("", 12, Ui.Dim, FontWeights.Normal, Ui.Text);
        whereNote.Margin = new Thickness(0, 2, 0, 0);
        wt.Children.Add(whereName);
        wt.Children.Add(whereNote);
        Grid.SetColumn(wt, 1);
        TextBlock more = Ui.Label("›", 20, Ui.Faint, FontWeights.Normal, Ui.Text);
        more.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(more, 2);
        where.Children.Add(disc);
        where.Children.Add(wt);
        where.Children.Add(more);
        StackPanel wc = new StackPanel();
        wc.Children.Add(CardTitle("Где играет"));
        wc.Children.Add(where);
        Border whereCard = Card(wc);
        whereCard.Cursor = Cursors.Hand;
        Ui.Tip(whereCard, "Выбрать, что показывать и чем управлять");
        whereCard.MouseLeftButtonUp += (s, e) => ShowMenu(SourcePage(), whereCard, PlacementMode.Bottom);
        p.Children.Add(whereCard);

        // Яндекс Станция: состояние и быстрые кнопки
        StackPanel sc = new StackPanel();
        sc.Children.Add(CardTitle("Яндекс Станция"));
        stationText = Ui.Label("", 13, Ui.Dim, FontWeights.Normal, Ui.Text);
        stationText.TextWrapping = TextWrapping.Wrap;
        stationText.Margin = new Thickness(0, 6, 0, 0);
        sc.Children.Add(stationText);
        stationTools = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        sc.Children.Add(stationTools);
        p.Children.Add(Card(sc));

        // что заиграет следующим
        StackPanel nc = new StackPanel();
        Grid nh = new Grid();
        nh.Children.Add(CardTitle("Далее в очереди"));
        TextBlock all = Ui.Label("Открыть очередь", 12.5, Ui.Dim, FontWeights.SemiBold, Ui.Text);
        all.HorizontalAlignment = HorizontalAlignment.Right;
        all.VerticalAlignment = VerticalAlignment.Center;
        nh.Children.Add(all);
        nc.Children.Add(nh);
        Grid nr = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        nr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nr.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        Grid pic = new Grid { Width = 48, Height = 48 };
        pic.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = TileBack });
        pic.Children.Add(Centered(Ui.Label(Ui.Note, 16, Ui.Faint, FontWeights.Normal, Ui.Icons)));
        nextPicture = new Rectangle { RadiusX = 10, RadiusY = 10 };
        pic.Children.Add(nextPicture);
        nr.Children.Add(pic);
        StackPanel nt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        nextTitle = Ui.Label("", 14, Ui.White, FontWeights.SemiBold, Ui.Text);
        nextArtist = Ui.Label("", 12.5, Ui.Dim, FontWeights.Normal, Ui.Text);
        nextArtist.Margin = new Thickness(0, 2, 0, 0);
        nt.Children.Add(nextTitle);
        nt.Children.Add(nextArtist);
        Grid.SetColumn(nt, 1);
        nr.Children.Add(nt);
        nc.Children.Add(nr);
        nextCard = Card(nc);
        nextCard.Cursor = Cursors.Hand;
        nextCard.Visibility = Visibility.Collapsed;
        nextCard.MouseLeftButtonUp += (s, e) => Go("queue");
        p.Children.Add(nextCard);

        trackScroll = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false };
        Soften(trackScroll, trackScroll);
        Grid.SetRow(trackScroll, 1);
        g.Children.Add(trackScroll);
        UIElement words = LyricsView();
        Grid.SetRow(words, 1);
        g.Children.Add(words);
        return Plate(g);
    }

    static Border Card(UIElement child)
    {
        SolidColorBrush bg = Ui.Brush(0x14, 255, 255, 255);
        Border b = new Border { Background = bg, BorderBrush = Ui.Brush(0x14, 255, 255, 255), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 12, 14, 14), Margin = new Thickness(0, 14, 0, 0), Child = child };
        b.MouseEnter += (s, e) => { if (b.Cursor == Cursors.Hand) Ui.Tint(bg, Color.FromArgb(0x1F, 255, 255, 255), 100); };
        b.MouseLeave += (s, e) => Ui.Tint(bg, Color.FromArgb(0x14, 255, 255, 255), 150);
        return b;
    }

    static TextBlock CardTitle(string text) { return Ui.Label(text, 14.5, Ui.White, FontWeights.Bold, Ui.Text); }

    static Border Small(Border pill)
    {
        pill.Margin = new Thickness(0, 0, 8, 8);
        pill.Padding = new Thickness(13, 6, 14, 7);
        return pill;
    }

    bool PaneShown { get { return paneFits ? Library.NowPane : paneForced; } }

    // показать или спрятать «Сейчас играет»; в узком окне — только пока окно узкое, настройку не трогаем
    void ShowPane(bool on)
    {
        if (!paneFits) paneForced = on;
        else
        {
            bool changed = on != Library.NowPane;
            Library.NowPane = on;
            if (changed && IsLoaded) Library.Save();
        }
        ApplyPane(IsLoaded && !instant ? 260 : 0);
    }

    void ApplyPane(int ms)
    {
        bool on = PaneShown;
        if (paneButton != null) paneButton.GlyphBrush = on ? Gold : Ui.Dim;
        Smooth.Column(paneGap, on ? 8 : 0, ms);
        Smooth.Column(paneCol, on ? PaneWidth : 0, ms);
        /* панель проступает, пока раздвигается место; уходя — гаснет и потом убирается совсем */
        if (on)
        {
            pane.Visibility = Visibility.Visible;
            if (ms > 0) pane.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(ms)));
            else { pane.BeginAnimation(UIElement.OpacityProperty, null); pane.Opacity = 1; }
            if (IsLoaded) Refresh();
        }
        else if (ms > 0)
        {
            DoubleAnimation fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(ms * 0.7));
            fade.Completed += (s, e) => { if (!PaneShown) pane.Visibility = Visibility.Collapsed; };
            pane.BeginAnimation(UIElement.OpacityProperty, fade);
        }
        else { pane.BeginAnimation(UIElement.OpacityProperty, null); pane.Opacity = 0; pane.Visibility = Visibility.Collapsed; }
    }

    // ---------- низ: что играет и управление ----------
    UIElement Bar()
    {
        Grid bar = new Grid { Margin = new Thickness(12, 0, 16, 0), Background = Brushes.Transparent };
        barCols = new[] { new ColumnDefinition { Width = Star(1) }, new ColumnDefinition { Width = Star(1.3) }, new ColumnDefinition { Width = Star(1) } };
        foreach (ColumnDefinition c in barCols) bar.ColumnDefinitions.Add(c);

        Grid left = new Grid { VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        Grid cover = new Grid { Width = 58, Height = 58, Cursor = Cursors.Hand };
        barGlow = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 0, Opacity = 0, Color = Calm };
        cover.Effect = barGlow;
        cover.Children.Add(new Border { CornerRadius = new CornerRadius(12), Background = TileBack });
        cover.Children.Add(Centered(Ui.Label(Ui.Note, 22, Ui.Faint, FontWeights.Normal, Ui.Icons)));
        barPicture = new Rectangle { RadiusX = 12, RadiusY = 12 };
        cover.Children.Add(barPicture);
        Ui.Tip(cover, "Панель «Сейчас играет»");
        cover.MouseLeftButtonUp += (s, e) => ShowPane(!PaneShown);
        left.Children.Add(cover);
        StackPanel names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) };
        barTitle = Ui.Label("", 14, Ui.White, FontWeights.SemiBold, Ui.Text);
        barArtist = Ui.Label("", 12.5, Ui.Dim, FontWeights.Normal, Ui.Text);
        barArtist.Margin = new Thickness(0, 3, 0, 0);
        names.Children.Add(barTitle);
        names.Children.Add(barArtist);
        Grid.SetColumn(names, 1);
        left.Children.Add(names);
        left.MouseRightButtonUp += (s, e) => { e.Handled = true; TrackMenu(left); };
        bar.Children.Add(left);

        StackPanel center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 16, 0), MaxWidth = 720 };
        StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        shuffle = new IconButton(ShuffleGlyph, 34, 14, false);
        barDislike = new IconButton(Ui.Dislike, 34, 14, false);
        prev = new IconButton(Ui.Prev, 36, 15, false);
        play = new RoundPlay(38, Brushes.White, Ink);
        next = new IconButton(Ui.Next, 36, 15, false);
        barLike = new IconButton(Ui.Heart, 34, 15, false);
        repeat = new IconButton(RepeatGlyph, 34, 14, false);
        barDislike.Margin = new Thickness(0, 0, 6, 0);
        shuffle.Margin = new Thickness(0, 0, 4, 0);
        prev.Margin = new Thickness(4, 0, 0, 0);
        play.Margin = new Thickness(12, 0, 12, 0);
        next.Margin = new Thickness(0, 0, 4, 0);
        repeat.Margin = new Thickness(4, 0, 0, 0);
        barLike.Margin = new Thickness(6, 0, 0, 0);
        Ui.Tip(shuffle, "Вперемешку");
        Ui.Tip(barDislike, "Не нравится — сразу следующий трек");
        Ui.Tip(barLike, "Мне нравится");
        Ui.Tip(repeat, "Повтор: нет, всё по кругу, один трек");
        Ui.Tip(prev, "Предыдущий (Ctrl + ←)");
        Ui.Tip(next, "Следующий (Ctrl + →)");
        barDislike.Click += () => Rate(false);
        barLike.Click += () => Rate(true);
        buttons.Children.Add(barDislike);
        buttons.Children.Add(shuffle);
        buttons.Children.Add(prev);
        buttons.Children.Add(play);
        buttons.Children.Add(next);
        buttons.Children.Add(repeat);
        buttons.Children.Add(barLike);
        center.Children.Add(buttons);
        Grid row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        tCur = Ui.Label("0:00", 11.5, Ui.Faint, FontWeights.Normal, Ui.Text);
        tDur = Ui.Label("0:00", 11.5, Ui.Faint, FontWeights.Normal, Ui.Text);
        System.Windows.Documents.Typography.SetNumeralAlignment(tCur, FontNumeralAlignment.Tabular);
        System.Windows.Documents.Typography.SetNumeralAlignment(tDur, FontNumeralAlignment.Tabular);
        tCur.HorizontalAlignment = HorizontalAlignment.Right;
        tCur.VerticalAlignment = tDur.VerticalAlignment = VerticalAlignment.Center;
        tCur.Margin = new Thickness(0, 0, 10, 0);
        tDur.Margin = new Thickness(10, 0, 0, 0);
        seek = new SeekBar();
        seek.Nudge = (f, step) => now.Duration > 0 ? f + step * 5.0 / now.Duration : f;
        Grid.SetColumn(seek, 1);
        Grid.SetColumn(tDur, 2);
        row.Children.Add(tCur);
        row.Children.Add(seek);
        row.Children.Add(tDur);
        center.Children.Add(row);
        Grid.SetColumn(center, 1);
        bar.Children.Add(center);

        StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        youtubeClipButton = new IconButton(VideoGlyph, 34, 15, false) { Visibility = Visibility.Collapsed };
        Ui.Tip(youtubeClipButton, "Развернуть или свернуть клип");
        youtubeClipButton.Click += () => SetYouTubeClipExpanded(!youtubeClipExpanded);
        lyricsButton = new IconButton("", 34, 15, false);
        lyricsButton.SetVector("M 3,1 L 12,1 A 2,2 0 0 1 14,3 L 14,12 A 2,2 0 0 1 12,14 L 3,14 A 2,2 0 0 1 1,12 L 1,3 A 2,2 0 0 1 3,1 Z M 4.5,4.8 L 10.5,4.8 M 7.5,4.8 L 7.5,10.6", 15, 1.2);
        paneButton = new IconButton(PaneGlyph, 34, 15, false);
        queueButton = new IconButton(QueueGlyph, 34, 15, false);
        sleepButton = new IconButton(MoonGlyph, 34, 14, false);
        sleepLeft = Ui.Label("", 11.5, Gold, FontWeights.SemiBold, Ui.Text);
        sleepLeft.VerticalAlignment = VerticalAlignment.Center;
        sleepLeft.Margin = new Thickness(0, 0, 6, 1);
        sourceButton = new IconButton(Ui.Speaker, 34, 15, false);
        sourceName = Ui.Label("", 12, Gold, FontWeights.SemiBold, Ui.Text);
        sourceName.VerticalAlignment = VerticalAlignment.Center;
        sourceName.MaxWidth = 130;
        sourceName.Margin = new Thickness(0, 0, 8, 1);
        volButton = new IconButton(Ui.Volume, 34, 15, false);
        loud = new SeekBar { Width = 104, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        Ui.Tip(lyricsButton, "Текст песни");
        Ui.Tip(sleepButton, "Таймер сна");
        lyricsButton.Click += ToggleLyrics;
        sleepButton.Click += () => ShowMenu(SleepPage(), sleepButton, PlacementMode.Top);
        Ui.Tip(paneButton, "Сейчас играет");
        Ui.Tip(queueButton, "Очередь");
        Ui.Tip(sourceButton, "Где играет: что показывать и чем управлять");
        Ui.Tip(volButton, "Без звука");
        paneButton.Click += () => ShowPane(!PaneShown);
        queueButton.Click += () => Go(view == "queue" ? lastView : "queue");
        sourceButton.Click += () => ShowMenu(SourcePage(), sourceButton, PlacementMode.Top);
        volButton.Click += Mute;
        right.Children.Add(youtubeClipButton);
        right.Children.Add(lyricsButton);
        right.Children.Add(paneButton);
        right.Children.Add(queueButton);
        right.Children.Add(sleepButton);
        right.Children.Add(sleepLeft);
        right.Children.Add(sourceButton);
        right.Children.Add(sourceName);
        right.Children.Add(volButton);
        right.Children.Add(loud);
        Grid.SetColumn(right, 2);
        bar.Children.Add(right);

        shuffle.Click += () => { Engine.SetShuffle(!Library.Shuffle); PaintModes(); };
        repeat.Click += () => { Engine.CycleRepeat(); PaintModes(); };
        prev.Click += () => { if (now.HasTrack) Send("prev", 0); };
        next.Click += () => { if (now.HasTrack) Send("next", 0); };
        play.Click += PlayPause;
        seek.Moved += () => tCur.Text = Clock(seek.Frac * now.Duration);
        seek.Seek += f => { if (now.HasTrack && now.Duration > 0) Send("seek", f * now.Duration); };
        loud.Nudge = (f, step) => VolumeScale.Nudge(f, step, now.Source.Length == 0);
        loud.Moved += () => { if ((DateTime.UtcNow - loudAt).TotalMilliseconds < 80) return; loudAt = DateTime.UtcNow; Loudness(VolumeScale.Volume(loud.Frac, now.Source.Length == 0)); };
        loud.Seek += f => Loudness(VolumeScale.Volume(f, now.Source.Length == 0));
        bar.MouseWheel += (s, e) => { e.Handled = true; Wheel(e.Delta); };
        return new Border { Background = PanelBack, BorderBrush = Edge(), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20), Margin = new Thickness(8, 8, 8, 8), Child = bar };
    }

    UIElement Toaster()
    {
        toastGlyph = Ui.Label(Ui.Check, 14, Gold, FontWeights.Normal, Ui.Icons);
        toastGlyph.VerticalAlignment = VerticalAlignment.Center;
        toastGlyph.Margin = new Thickness(0, 1, 10, 0);
        toastGlyph.TextTrimming = TextTrimming.None;
        toastText = Ui.Label("", 13.5, Ui.White, FontWeights.SemiBold, Ui.Text);
        StackPanel p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(toastGlyph);
        p.Children.Add(toastText);
        toast = new Border
        {
            Child = p, Background = Ui.Brush(0xEB, 0x12, 0x14, 0x19), BorderBrush = Ui.Brush(0x2E, 255, 255, 255), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 10, 20, 11),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 22),
            Opacity = 0, IsHitTestVisible = false, Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.5 }
        };
        return toast;
    }

    void Toast(string text, bool ok)
    {
        toastText.Text = text;
        toastGlyph.Text = ok ? Ui.Check : Ui.Warning;
        toastGlyph.Foreground = ok ? Ui.White : Ui.Love;
        Ui.Fade(toast, 1, 140);
        toastHide.Stop();
        toastHide.Start();
    }

    // ---------- разделы ----------
    void Go(string key)
    {
        CloseSettings();
        if (view == "login" && key != "login" && !Station.LoggedIn) Station.CancelLogin();
        if (view != "queue" && view != "login" && view != "search" && view != key) lastView = view;
        view = key;
        ticket++;
        if (key != "login" && key != "search") Library.Section = key;
        listLoading = listFailed = false;
        searchHint.Text = key == "ytm" ? "Найти в YouTube Music" : "Что хотите послушать?";
        if (key == "ytm") SyncYouTubeSearchText();
        else if (key != "search" && search.Text.Length > 0) { searchWait.Stop(); quietSearch = true; search.Text = ""; quietSearch = false; }
        LoadView();
        BuildSide();
        ScrollTop();
        PaintModes();
        Trail(key);
        if (!instant) Smooth.Arrive(list.Visibility == Visibility.Visible ? (UIElement)list : page);
    }

    LocalList FindList(string name)
    {
        foreach (LocalList l in Library.Lists) if (l.Name == name) return l;
        return null;
    }

    YmList FindYm(string kind)
    {
        foreach (YmList l in ym) if (l.Kind == kind) return l;
        return null;
    }

    void LoadView()
    {
        ListMode();
        songs = new List<Song>();
        if (view == "all")
        {
            Head("Библиотека", "Все треки", Ui.Note, Color.FromRgb(0x45, 0x6C, 0xD8), Color.FromRgb(0x1F, 0x2E, 0x6B));
            songs = Library.Songs;
        }
        else if (view == "saved")
        {
            Head("Библиотека", "Скачанное", DownloadGlyph, Color.FromRgb(0x1F, 0xA3, 0xC4), Color.FromRgb(0x0B, 0x3D, 0x4E));
            songs = Downloads.Songs();
        }
        else if (view == "queue")
        {
            Head("Сейчас играет", "Очередь", QueueGlyph, Color.FromRgb(0x2F, 0x9E, 0x83), Color.FromRgb(0x14, 0x45, 0x3A));
            songs = QueueSongs();
        }
        else if (view == "folders")
        {
            Head("Библиотека", "Папки с музыкой", FolderGlyph, Color.FromRgb(0xC8, 0x8E, 0x2A), Color.FromRgb(0x5A, 0x3B, 0x10));
            info.Text = "mp3, flac, m4a, wav, wma; ogg и opus — если Windows умеет их играть";
            Custom(FolderPage());
        }
        else if (view.StartsWith("pl:"))
        {
            LocalList l = FindList(view.Substring(3));
            if (l == null) { view = "all"; LoadView(); return; }
            Head("", l.Name, ListGlyph, Color.FromRgb(0x8E, 0x5B, 0xD6), Color.FromRgb(0x3A, 0x22, 0x63));
            songs = Library.SongsOf(l);
        }
        else if (view == "ym:wave")
        {
            Head("Яндекс Музыка", "Моя волна", WaveGlyph, Color.FromRgb(0xF2, 0xB1, 0x2C), Color.FromRgb(0x8A, 0x4A, 0x08));
            info.Text = "Бесконечный поток музыки под ваш вкус";
            Custom(WavePage());
        }
        else if (view == "ytm")
        {
            Custom(YouTubePage());
        }
        else if (view == "login" && !Station.LoggedIn)
        {
            Head("Яндекс Музыка", "Вход в Яндекс", UserGlyph, Color.FromRgb(0xF2, 0xB1, 0x2C), Color.FromRgb(0x8A, 0x4A, 0x08));
            info.Text = "Один вход на плеер и виджет";
            Custom(LoginPage());
            AskLogin();
        }
        else if (view == "search") SearchView();
        else if (view.StartsWith("ym:") && Station.LoggedIn) LoadYm(view.Substring(3));
        else { view = "all"; LoadView(); return; }
        FillActions();
        Rows();
    }

    void Head(string kind, string title, string glyph, Color from, Color to)
    {
        kindText.Text = kind;
        kindText.Visibility = string.IsNullOrEmpty(kind) ? Visibility.Collapsed : Visibility.Visible;
        heading.Text = title;
        topTitle.Text = title;
        bool compact = view == "search" || (view == "ytm" && youtubeCatalog != null);
        headArt.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Squeeze();
        info.Text = "";
        info.Visibility = view == "ytm" ? Visibility.Collapsed : Visibility.Visible;
        headGlyph.Text = glyph;
        headArt.Background = new SolidColorBrush(from);
        headGlow.Color = from;
        HeadTint(Ui.Deep(from, 0.62));
        HeadCover("");
    }

    void HeadCover(string uri)
    {
        headCover = uri;
        headPicture.Fill = null;
        if (uri.Length == 0) return;
        LoadPicture(uri, img =>
        {
            if (headCover != uri || img == null) return;
            headPicture.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            Color a = Ui.AccentOf(img);
            headGlow.Color = a;
            HeadTint(Ui.Deep(a, 0.5));
        });
    }

    // цвет шапки и верхней полосы — из раздела или из обложки плейлиста
    void HeadTint(Color c)
    {
        Color bar = Ui.Deep(c, 0.72);
        /* на стекле цвет шапки полупрозрачный; верхняя полоса, когда шапка уехала, — почти плотная */
        c = Color.FromArgb(0x96, c.R, c.G, c.B);
        bar = Color.FromArgb(0xF2, bar.R, bar.G, bar.B);
        if (instant)
        {
            headStop.BeginAnimation(GradientStop.ColorProperty, null);
            topTint.BeginAnimation(SolidColorBrush.ColorProperty, null);
            headStop.Color = c;
            topTint.Color = bar;
            return;
        }
        headStop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(c, TimeSpan.FromMilliseconds(450)));
        topTint.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(bar, TimeSpan.FromMilliseconds(450)));
    }

    void ListMode()
    {
        page.Visibility = Visibility.Collapsed;
        pageStack.Children.Clear();
        if (headItem.Content != head) headItem.Content = head;
        list.Visibility = Visibility.Visible;
    }

    // раздел без списка треков: папки, «Моя волна», вход
    void Custom(UIElement content)
    {
        list.Visibility = Visibility.Collapsed;
        headItem.Content = null;
        pageStack.Children.Clear();
        pageStack.Children.Add(head);
        pageStack.Children.Add(new Border { Child = content, Margin = new Thickness(24, 0, 24, 28) });
        page.Visibility = Visibility.Visible;
    }

    // кнопки шапки — у каждого раздела свои
    void FillActions()
    {
        actions.Children.Clear();
        headPlay = null;
        headPlayButton = null;
        if (view == "all" || view == "saved" || view.StartsWith("pl:"))
        {
            headPlay = () => { if (!ToDevice && activeSourceView == view && Engine.Current != null) Engine.Toggle(); else PlayAll(false); };
            headPlayButton = BigPlay(headPlay);
            actions.Children.Add(headPlayButton);
            IconButton mix = new IconButton(ShuffleGlyph, 46, 20, false);
            mix.GlyphBrush = Ui.Dim;
            Ui.Tip(mix, "Слушать вперемешку");
            mix.Click += () => PlayAll(true);
            actions.Children.Add(mix);
            if (view == "all" || view == "saved")
            {
                Border add = view == "all" ? Pill("Добавить папку", FolderGlyph, false, AddFolder) : Pill("Открыть папку", FolderGlyph, false, OpenSaved);
                add.Margin = new Thickness(14, 0, 0, 0);
                actions.Children.Add(add);
            }
            else
            {
                IconButton more = new IconButton(Ui.More, 46, 20, false);
                more.GlyphBrush = Ui.Dim;
                Ui.Tip(more, "Переименовать или удалить");
                LocalList l = FindList(view.Substring(3));
                more.Click += () => ListMenu(l, more);
                actions.Children.Add(more);
            }
        }
        else if (view == "queue")
        {
            if (ToDevice)
            {
                headPlay = PlayPause;
                headPlayButton = BigPlay(headPlay);
                actions.Children.Add(headPlayButton);
                actions.Children.Add(Note("Дальше на " + SourceLabel()));
            }
            else if (Engine.Current != null)
            {
                headPlay = () => Engine.Toggle();
                headPlayButton = BigPlay(headPlay);
                headPlayButton.Playing = Engine.Playing;
                actions.Children.Add(headPlayButton);
            }
        }
        else if (view == "folders")
        {
            actions.Children.Add(Pill("Добавить папку", AddGlyph, true, AddFolder));
            actions.Children.Add(Pill("Перечитать", AgainGlyph, false, Library.Scan));
        }
        else if (view == "search")
        {
            string q = query;
            actions.Children.Add(Pill("Искать в YouTube Music", SearchGlyph, false, () => SearchYouTube(q)));
            if ((youtubeLibrary ?? (youtubeLibrary = YouTubeLibrary.Load())).Tracks.Count > 0)
                actions.Children.Add(Pill("Поиск по импорту YouTube", SearchGlyph, false, () => SelectYouTube(false, null, q)));
            if (Station.LoggedIn && waveGroups != null)
            {
                string fq = Fold(q);
                int added = 0;
                foreach (WaveGroup g in waveGroups)
                {
                    foreach (WaveItem w in g.Items)
                    {
                        if (!Fold(w.Title).Contains(fq)) continue;
                        WaveItem item = w;
                        actions.Children.Add(Pill("Волна: " + item.Title, WaveGlyph, false, () => PlayWaveTile(item)));
                        if (++added >= 3) break;
                    }
                    if (added >= 3) break;
                }
            }
        }
        else if (view.StartsWith("ym:"))
        {
            string kind = view.Substring(3);
            headPlay = () =>
            {
                if (ToDevice) OnTarget(kind);
                else if (ToSpeaker)
                {
                    if (IsStationSection(view, Station.Snap())) ToggleStation();
                    else OnTarget(kind);
                }
                else if (kind == "wave" && Engine.Wave.Length > 0 && Engine.Current != null) Engine.Toggle();
                else if (kind != "wave" && activeSourceView == view && Engine.Current != null) Engine.Toggle();
                else OnTarget(kind);
            };
            headPlayButton = BigPlay(headPlay);
            actions.Children.Add(headPlayButton);
            /* играет сам плеер; с подключённой колонкой можно выбрать её */
            if (stationConnected)
            {
                actions.Children.Add(Chip("В плеере", !ToSpeaker, () => Choose(Sources.Own)));
                actions.Children.Add(Chip("На Станции", ToSpeaker, () => Choose(Sources.StationOnly)));
            }
            if (kind != "wave") actions.Children.Add(Pill("Скачать все", DownloadGlyph, false, () => { List<Song> all = new List<Song>(); foreach (SongRow r in rows) all.Add(r.Song); Download(all); }));
        }
        topPlay.Visibility = headPlay != null ? Visibility.Visible : Visibility.Collapsed;
        bool headOn = IsViewPlaying();
        if (headPlayButton != null) headPlayButton.Playing = headOn;
        if (topPlay != null) topPlay.Playing = headOn;
        /* кнопок нет (поиск) — ряд не занимает места, остаётся только отступ до списка */
        bool none = actions.Children.Count == 0;
        actions.MinHeight = none ? 0 : 56;
        actions.Margin = none ? new Thickness(24, 0, 24, view == "ytm" ? 14 : 26) : new Thickness(24, 26, 24, 22);
    }

    RoundPlay BigPlay(Action act)
    {
        RoundPlay b = new RoundPlay(56, Brushes.White, Ink) { Margin = new Thickness(0, 0, 20, 0), VerticalAlignment = VerticalAlignment.Center };
        b.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = 0.4 };
        b.Click += act;
        return b;
    }

    static Border Chip(string text, bool on, Action act)
    {
        TextBlock t = Ui.Label(text, 13, on ? Ink : Ui.White, FontWeights.SemiBold, Ui.Text);
        Border b = new Border
        {
            Child = t, CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 7, 14, 8), Margin = new Thickness(0, 0, 8, 0),
            Background = on ? Brushes.White : Ui.Brush(0x24, 255, 255, 255), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center
        };
        b.MouseLeftButtonUp += (s, e) => { e.Handled = true; if (!on) act(); };
        return b;
    }

    void ListMenu(LocalList l, UIElement anchor)
    {
        if (l == null) return;
        StackPanel items = new StackPanel { MinWidth = 220 };
        items.Children.Add(Item("Переименовать…", () => Rename(l), true));
        items.Children.Add(Item("Удалить плейлист", () => Delete(l), true));
        ShowMenu(items, anchor, PlacementMode.Bottom);
    }

    List<Song> QueueSongs()
    {
        if (ToDevice) return new List<Song>(peerQueueSongs);
        List<Song> q = Engine.Future();
        if (Engine.Current != null) q.Insert(0, Engine.Current);
        return q;
    }

    UIElement FolderPage()
    {
        StackPanel p = new StackPanel();
        if (Library.Folders.Count == 0) p.Children.Add(Paragraph("Папок пока нет. Добавьте ту, где лежит ваша музыка, — вложенные папки тоже прочитаются."));
        foreach (string f in Library.Folders)
        {
            string folder = f;
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock icon = Ui.Label(FolderGlyph, 17, Ui.White, FontWeights.Normal, Ui.Icons);
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(14, 0, 0, 0);
            TextBlock t = Ui.Label(folder + (Directory.Exists(folder) ? "" : "  — не найдена"), 14, Ui.White, FontWeights.Normal, Ui.Text);
            t.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(t, 1);
            Border remove = Pill("Убрать", "", false, () => { Library.RemoveFolder(folder); LoadView(); BuildSide(); });
            remove.Margin = new Thickness(10, 10, 10, 10);
            Grid.SetColumn(remove, 2);
            g.Children.Add(icon);
            g.Children.Add(t);
            g.Children.Add(remove);
            p.Children.Add(new Border { Child = g, Background = CardBack, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 0, 8) });
        }
        p.Children.Add(Paragraph("Файлы и папки можно просто перетащить в это окно."));
        return p;
    }

    // ---------- волны из приложения Яндекса: плитки по подборкам ----------
    List<WaveGroup> waveGroups;
    DateTime wavesAt = DateTime.MinValue;
    bool wavesLoading;
    string waveFilter = "";
    static readonly Dictionary<string, BitmapImage> waveArt = new Dictionary<string, BitmapImage>();

    void LoadWaves()
    {
        if (wavesLoading || !Station.LoggedIn) return;
        wavesLoading = true;
        Task.Run(() =>
        {
            List<WaveGroup> got = null;
            try { got = Station.WaveGroups(); } catch (Exception e) { Station.Log("плеер: волны — " + e.Message); }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                wavesLoading = false;
                if (got != null && got.Count > 0) { waveGroups = got; wavesAt = DateTime.UtcNow; }
                if (view == "ym:wave") LoadView();
            }));
        });
    }

    UIElement WavePage()
    {
        StackPanel page = new StackPanel();
        page.Children.Add(WaveNote());
        if (!Station.LoggedIn) return page;
        /* список ведёт Яндекс: открыли раздел — и, если он старше получаса, берём свежий */
        if (waveGroups == null || (DateTime.UtcNow - wavesAt).TotalMinutes > 30) LoadWaves();
        if (waveGroups == null) { page.Children.Add(Paragraph(wavesLoading ? "Загружаю волны…" : "Волны не загрузились — откройте раздел ещё раз.")); return page; }

        StackPanel host = new StackPanel();
        Grid filterRow = new Grid { Width = 360, Height = 38, Margin = new Thickness(0, 4, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
        TextBox input = new TextBox { Text = waveFilter, Padding = new Thickness(40, 0, 36, 1) };
        TextBlock glass = Ui.Label(SearchGlyph, 14, Ui.Dim, FontWeights.Normal, Ui.Icons);
        glass.Margin = new Thickness(15, 0, 0, 0);
        glass.VerticalAlignment = VerticalAlignment.Center;
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.IsHitTestVisible = false;
        TextBlock hint = Ui.Label("Найти волну: грустное, рок, бег…", 13.5, Ui.Faint, FontWeights.Normal, Ui.Text);
        hint.Margin = new Thickness(42, 0, 36, 1);
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsHitTestVisible = false;
        hint.Visibility = waveFilter.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Border clear = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 6, 0),
            Visibility = waveFilter.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
            Child = Centered(Ui.Label(CloseGlyph, 10, Ui.Dim, FontWeights.Normal, Ui.Icons))
        };
        clear.MouseLeftButtonUp += (s, e) => { e.Handled = true; input.Text = ""; input.Focus(); };
        filterRow.Children.Add(input);
        filterRow.Children.Add(glass);
        filterRow.Children.Add(hint);
        filterRow.Children.Add(clear);
        page.Children.Add(filterRow);
        page.Children.Add(host);

        Action fill = () =>
        {
            host.Children.Clear();
            string q = Fold(waveFilter.Trim());
            int shown = 0;
            foreach (WaveGroup g in waveGroups)
            {
                bool groupMatch = q.Length > 0 && Fold(g.Title).Contains(q);
                var items = new List<WaveItem>();
                foreach (WaveItem w in g.Items)
                    if (q.Length == 0 || groupMatch || Fold(w.Title).Contains(q)) items.Add(w);
                if (items.Count == 0) continue;
                TextBlock head = Ui.Label(char.ToUpper(g.Title[0]) + g.Title.Substring(1), 18, Ui.White, FontWeights.Bold, Ui.Display);
                head.Margin = new Thickness(0, 14, 0, 12);
                host.Children.Add(head);
                WrapPanel tiles = new WrapPanel();
                foreach (WaveItem w in items) { tiles.Children.Add(WaveTile(w)); shown++; }
                host.Children.Add(tiles);
            }
            if (shown == 0) host.Children.Add(Paragraph("Подходящих волн не нашлось. Попробуйте другое слово."));
        };
        input.TextChanged += (s, e) =>
        {
            waveFilter = input.Text;
            hint.Visibility = waveFilter.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            clear.Visibility = waveFilter.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            fill();
        };
        fill();
        return page;
    }

    UIElement WaveTile(WaveItem w)
    {
        Color c = Color.FromRgb(0x3A, 0x3D, 0x4A);
        try { c = (Color)ColorConverter.ConvertFromString(w.Color); } catch { }
        bool on = ToSpeaker ? (stationWaveId == w.Id && now.HasTrack && now.Source.Length == 0) : Engine.Wave == w.Id;
        StackPanel p = new StackPanel { Width = 128, Margin = new Thickness(0, 0, 14, 16), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        Grid art = new Grid { Width = 128, Height = 128 };
        art.Children.Add(new Border { CornerRadius = new CornerRadius(20), Background = new SolidColorBrush(c) });
        Rectangle pic = new Rectangle { RadiusX = 20, RadiusY = 20 };
        art.Children.Add(pic);
        if (on) art.Children.Add(new Border { CornerRadius = new CornerRadius(20), BorderBrush = Brushes.White, BorderThickness = new Thickness(2.5) });
        art.Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 0, Opacity = on ? 0.9 : 0.45, Color = c };
        p.Children.Add(art);
        TextBlock t = Ui.Label(w.Title, 13.5, Ui.White, on ? FontWeights.Bold : FontWeights.SemiBold, Ui.Text);
        t.TextWrapping = TextWrapping.Wrap;
        t.MaxHeight = 40;
        t.Margin = new Thickness(2, 8, 2, 0);
        p.Children.Add(t);
        if (w.Image.Length > 0)
        {
            BitmapImage known;
            lock (waveArt) waveArt.TryGetValue(w.Image, out known);
            if (known != null) pic.Fill = new ImageBrush(known) { Stretch = Stretch.UniformToFill };
            else
            {
                string uri = w.Image;
                Task.Run(() =>
                {
                    BitmapImage img = null;
                    try { img = Thumbs.Decode(Station.Picture(uri, "200x200"), 256); } catch { }
                    if (img == null) return;
                    lock (waveArt) waveArt[uri] = img;
                    Dispatcher.BeginInvoke(new Action(() => pic.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill }));
                });
            }
        }
        p.MouseEnter += (s, e) => p.Opacity = 0.85;
        p.MouseLeave += (s, e) => p.Opacity = 1;
        p.MouseLeftButtonUp += (s, e) => PlayWaveTile(w);
        return p;
    }

    void PlayWaveTile(WaveItem w)
    {
        if (ToSpeaker && stationWaveId == w.Id && Station.Snap().HasTrack) { ToggleStation(); return; }
        if (!ToSpeaker && !ToDevice && Engine.Wave == w.Id && Engine.Current != null) { Engine.Toggle(); return; }
        PlayWave(w.Id, w.Title, null, ToSpeaker);
    }

    // перестроили страницу — остаёмся на том же месте прокрутки
    void KeepPage(Action change)
    {
        double at = page.VerticalOffset;
        change();
        page.UpdateLayout();
        page.ScrollToVerticalOffset(at);
    }

    UIElement WaveNote()
    {
        if (!Station.LoggedIn) return Paragraph("Войдите в Яндекс, чтобы открыть подборки волн.");
        return Paragraph("Выберите волну ниже. Волну по треку можно запустить из его меню.");
    }

    static TextBlock Paragraph(string text)
    {
        TextBlock t = Ui.Label(text, 13.5, Ui.Dim, FontWeights.Normal, Ui.Text);
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, 2, 20, 14);
        t.MaxWidth = 640;
        t.HorizontalAlignment = HorizontalAlignment.Left;
        return t;
    }

    // ---------- Яндекс Музыка ----------
    void LoadYmLists()
    {
        if (!Station.LoggedIn || ymLoading) return;
        if (waveGroups == null) LoadWaves();
        ymLoading = true;
        ymFailed = false;
        Task.Run(() =>
        {
            List<YmList> got = null;
            try { got = Station.YmLists(); }
            catch (Exception e) { Station.Log("плеер: плейлисты — " + e.Message); }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ymLoading = false;
                if (got != null) ym = got; else ymFailed = true;
                BuildSide();
                if (view.StartsWith("ym:") && view != "ym:wave")
                {
                    YmList l = FindYm(view.Substring(3));
                    if (l != null) { heading.Text = topTitle.Text = l.Title; Squeeze(); if (headCover != l.Cover) HeadCover(l.Cover); }
                }
            }));
        });
    }

    void LoadYm(string kind)
    {
        YmList l = FindYm(kind);
        bool likes = kind == "3";
        Head("Яндекс Музыка", likes ? "Мне нравится" : l != null ? l.Title : "Яндекс Музыка", likes ? Ui.HeartFill : ListGlyph,
            likes ? Color.FromRgb(0xE5, 0x4B, 0x6A) : Color.FromRgb(0xB8, 0x8A, 0x1E), likes ? Color.FromRgb(0x6E, 0x16, 0x2C) : Color.FromRgb(0x45, 0x30, 0x0A));
        if (l != null) HeadCover(l.Cover);
        List<Song> cached;
        if (ymSongs.TryGetValue(kind, out cached)) songs = cached;
        listLoading = true;
        listFailed = false;
        int mine = ticket;
        Task.Run(() =>
        {
            List<Song> got = null;
            try { got = Station.YmSongs(kind); }
            catch (Exception e) { Station.Log("плеер: треки плейлиста — " + e.Message); }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (got != null) ymSongs[kind] = got;
                if (mine != ticket) return;
                listLoading = false;
                if (got != null) songs = got; else listFailed = true;
                KeepPlace(Rows);
                if (kind == "3") BuildSide();
            }));
        });
    }

    // где играть Яндекс Музыку: here — сам плеер (неофициально), station — колонка, если выбрана и подключена
    bool stationConnected;
    bool ToSpeaker { get { return Library.Target == "station" && stationConnected; } }

    // Яндекс Музыка в плеере включена — или включаем сейчас, после предупреждения
    bool EnsureYmHere()
    {
        if (!Library.YmHere) ToggleYmHere();
        return Library.YmHere;
    }

    void OnTarget(string kind)
    {
        if (YandexOnDevice(kind)) return;
        if (kind == "wave") PlayWave(Quick.PersonalWave, null, null, ToSpeaker);
        else if (ToSpeaker) OnSpeaker(kind);
        else if (EnsureYmHere()) PlayAll(false);
    }

    void OnSpeaker(string kind)
    {
        if (kind == "wave") { PlayWave(Quick.PersonalWave, null, null, true); return; }
        RunOnStation(() => Station.YmPlay("playlist", kind), "Включаю на Станции", "ym:" + kind);
    }

    void PlayWave(string id, string title, string artist, bool speaker)
    {
        if (ToDevice) { SendYandex("wave", id); return; }
        string name = id == Quick.PersonalWave ? "«Мою волну»" :
            (id.StartsWith("track:", StringComparison.Ordinal) ? "волну по треку «" : "волну «") + title + "»";
        if (speaker)
        {
            RunOnStation(() => Station.PlayWave(id, title, artist), "Включаю " + name + " на Станции", "ym:wave", id);
            return;
        }
        if (!EnsureYmHere()) return;
        activeSourceView = "ym:wave";
        Engine.PlayWave(id);
        Toast("Включаю " + name, true);
        if (view == "ym:wave")
            Dispatcher.BeginInvoke(new Action(() => { if (view == "ym:wave") KeepPage(LoadView); }), DispatcherPriority.Background);
    }

    void PlayYm(Song s)
    {
        if (!s.Available) { Toast("Этот трек в Яндекс Музыке сейчас недоступен", false); return; }
        if (PlayOnDevice(s)) return;
        if (ToSpeaker) { PlayOnStation(s); return; }
        if (!EnsureYmHere()) return;
        activeSourceView = view;
        List<Song> here = Playable();
        Engine.Context = "";
        Engine.Play(here, Math.Max(0, here.IndexOf(s)));
    }

    void PauseOwn() { if (Engine.Playing) Engine.Toggle(); }

    void ToggleStation() { Task.Run(() => Station.Command("playpause", 0)); }

    void PlayOnStation(Song s)
    {
        RunOnStation(() => Station.YmPlay("track", s.Id), "Включаю на Станции: " + s.Title);
    }

    bool AddTransferToStation(StackPanel items, Snapshot station)
    {
        Song song = Engine.Current;
        if (station.Phase != "connected" || song == null || !now.HasTrack || !now.Playing || now.Source != Engine.Id) return false;
        string id = song.Local ? Downloads.YandexId(song.Location) : song.Id;
        if (id.Length == 0) return false;
        items.Children.Add(Item("Перенести на Станцию", () => TransferToStation(song, id), true));
        return true;
    }

    async void TransferToStation(Song song, string id)
    {
        if (transferringToStation) return;
        Snapshot own = Engine.Snap();
        if (own == null || !own.Playing || !ReferenceEquals(Engine.Current, song))
        {
            Toast("Текущий трек изменился", false);
            return;
        }

        double position = Math.Max(0, own.Progress);
        if (own.Duration > 0) position = Math.Min(position, Math.Max(0, own.Duration - 1));
        transferringToStation = true;
        Toast("Переношу трек на Станцию…", true);
        try
        {
            string message = await Task.Run(() => Station.TransferTrack(id, position, () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(Engine.Current, song)) return;
                PauseOwn();
                stationSourceView = "";
                stationWaveId = "";
                Sources.FollowStation();
                if (Sources.Choice == Sources.Own) Choose(Sources.Auto);
                else Refresh();
            }))));
            Toast(message ?? "Трек играет на Станции", message == null);
        }
        catch (Exception e)
        {
            Station.Log("Станция: перенос трека — " + e.GetType().Name);
            Toast("Не удалось перенести трек на Станцию", false);
        }
        finally { transferringToStation = false; }
    }

    // Команда Станции в фоне; null — команда отправлена.
    void RunOnStation(Func<string> act, string done, string section = "", string wave = "")
    {
        Task.Run(() =>
        {
            string error;
            try { error = act(); }
            catch (Exception e) { Station.Log("плеер: " + e.Message); error = "Не получилось — попробуйте ещё раз"; }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (error == null)
                {
                    stationSourceView = section;
                    stationWaveId = wave;
                    PauseOwn();
                    PauseYouTube();
                    Sources.FollowStation();
                    if (view == "ym:wave") KeepPage(LoadView);
                }
                Toast(error ?? done, error == null);
            }));
        });
    }

    // ---------- список ----------
    void Rows()
    {
        if (list.Visibility != Visibility.Visible) return;
        rows = new List<SongRow>();
        double total = 0;
        for (int i = 0; i < songs.Count; i++)
        {
            Song s = songs[i];
            total += s.Duration;
            rows.Add(new SongRow
            {
                Number = (i + 1).ToString(), Title = s.Title, Artist = s.Artist.Length > 0 ? s.Artist : "Неизвестный исполнитель", Album = s.Album,
                Time = s.Duration > 0 ? Clock(s.Duration) : "", Shade = s.Available ? 1 : 0.4, Song = s
            });
        }
        List<object> items = new List<object>();
        items.Add(headItem);
        if (rows.Count > 0) { items.Add(colsItem); foreach (SongRow r in rows) items.Add(r); }
        else items.Add(emptyItem);
        list.ItemsSource = items;
        info.Text = rows.Count > 0 ? Count(rows.Count) + (total >= 60 ? ", " + Long(total) : "") : "";
        Mark();
        Empty(rows.Count > 0 ? null : view == "search" ? (listLoading ? "Ищу в Яндекс Музыке…" : "Ничего не нашлось по «" + query + "»")
            : view == "all" ? (Library.Scanning ? "Читаю вашу музыку…" : "Здесь пока пусто. Добавьте папку с музыкой или перетащите её в это окно.")
            : view == "saved" ? "Скачанных треков пока нет. В плейлисте Яндекс Музыки нажмите «Скачать все» или правой кнопкой по треку → «Скачать — играть без сети»."
            : view == "queue" ? "Очередь пуста. Нажмите на трек правой кнопкой → «Добавить в очередь»."
            : view.StartsWith("pl:") ? "В плейлисте пока нет треков. Нажмите на трек правой кнопкой → «Добавить в плейлист»."
            : listLoading ? "Загружаю…" : listFailed ? "Не загрузилось. Проверьте интернет и откройте раздел ещё раз." : "Здесь пусто.");
    }

    void Empty(string text)
    {
        empty.Children.Clear();
        if (text == null) return;
        TextBlock t = Ui.Label(text, 14, Ui.Dim, FontWeights.Normal, Ui.Text);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextAlignment = TextAlignment.Center;
        t.MaxWidth = 440;
        empty.Children.Add(t);
        if (view == "all" && search.Text.Length == 0 && !Library.Scanning)
        {
            Border b = Pill("Добавить папку", AddGlyph, true, AddFolder);
            b.HorizontalAlignment = HorizontalAlignment.Center;
            b.Margin = new Thickness(0, 18, 0, 0);
            empty.Children.Add(b);
        }
    }

    static bool Has(string text, string q) { return text.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0; }

    // перечитали список — остаёмся на том же месте прокрутки
    void KeepPlace(Action change)
    {
        ScrollViewer v = Inner<ScrollViewer>(list);
        double at = v != null ? v.VerticalOffset : 0;
        change();
        if (v == null || at <= 0) return;
        list.UpdateLayout();
        v = Inner<ScrollViewer>(list);
        if (v != null) v.ScrollToVerticalOffset(at);
    }

    static T Inner<T>(DependencyObject o) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            DependencyObject c = VisualTreeHelper.GetChild(o, i);
            T found = c as T ?? Inner<T>(c);
            if (found != null) return found;
        }
        return null;
    }

    static SongRow RowAt(object source)
    {
        DependencyObject d = source as DependencyObject;
        while (d != null && !(d is ListBoxItem)) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        ListBoxItem item = d as ListBoxItem;
        return item != null ? item.DataContext as SongRow : null;
    }

    // нажали на элемент с меткой tag (или внутри него) в пределах строки
    static bool Tagged(object source, string tag)
    {
        DependencyObject d = source as DependencyObject;
        while (d != null && !(d is ListBoxItem))
        {
            FrameworkElement f = d as FrameworkElement;
            if (f != null && tag.Equals(f.Tag)) return true;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    // ---------- воспроизведение ----------
    // всё, что сейчас в списке
    void PlayAll(bool mixed)
    {
        List<Song> playable = Playable();
        if (playable.Count == 0)
        {
            List<Song> library = Library.Songs;
            if (view.StartsWith("ym:") || library.Count == 0) { Toast("Здесь нечего проиграть", false); return; }
            playable = library;
        }
        if (ToDevice) { PlayListOnDevice(playable, mixed ? random.Next(playable.Count) : 0); return; }
        if (Library.Shuffle != mixed) Engine.SetShuffle(mixed);
        activeSourceView = view;
        Engine.Context = view == "all" || view == "saved" || view.StartsWith("pl:") ? view : "";
        Engine.Play(playable, mixed ? random.Next(playable.Count) : 0);
    }

    List<Song> Playable()
    {
        List<Song> res = new List<Song>();
        bool here = !ToSpeaker;
        foreach (SongRow r in rows) if ((r.Song.Local || here) && r.Song.Available) res.Add(r.Song);
        return res;
    }

    void PlayRow(SongRow r)
    {
        Song s = r.Song;
        if (s.QueueToken.Length > 0) { SendPeer("queuePlay", s.QueueToken); return; }
        if (view == "queue")
        {
            int i = int.Parse(r.Number) - 1, queued = Engine.Current != null ? i - 1 : i;
            if (queued < 0) Engine.Seek(0); else Engine.ChangeFuture(queued, true);
            return;
        }
        if (ToDevice) { List<Song> list = Playable(); PlayListOnDevice(list, Math.Max(0, list.IndexOf(s)), s); return; }
        if (!s.Local) { PlayYm(s); return; }
        if (!s.Available) { Toast("Файл не найден: " + System.IO.Path.GetFileName(s.Location), false); return; }
        List<Song> playable = Playable();
        activeSourceView = view;
        Engine.Context = view == "all" || view == "saved" || view.StartsWith("pl:") ? view : "";
        Engine.Play(playable, Math.Max(0, playable.IndexOf(s)));
    }

    public void Dropped(string[] paths)
    {
        if (paths == null) return;
        List<string> files = new List<string>();
        int folders = 0;
        foreach (string p in paths)
        {
            if (Directory.Exists(p)) { Library.AddFolder(p); folders++; }
            else if (Array.IndexOf(Library.Extensions, System.IO.Path.GetExtension(p).ToLowerInvariant()) >= 0) files.Add(p);
        }
        if (folders > 0) { Go("all"); Toast(folders == 1 ? "Папка добавлена" : "Папки добавлены", true); }
        if (files.Count == 0) { if (folders == 0) Toast("Это не музыка", false); return; }
        Task.Run(() =>
        {
            List<Song> dropped = new List<Song>();
            foreach (string f in files) dropped.Add(Library.FromFile(f));
            Dispatcher.BeginInvoke(new Action(() => { Engine.Context = ""; Engine.Play(dropped, 0); }));
        });
    }

    // ---------- включить по ссылке: на Станции, а без неё — открыть в Яндекс Музыке ----------
    static string DroppedText(IDataObject data)
    {
        try { return data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string ?? ""; }
        catch { return ""; }
    }

    void PlayClipboard()
    {
        string text;
        try { text = Clipboard.GetText(); }
        catch { Toast("Буфер обмена занят — попробуйте ещё раз", false); return; }
        PlayFrom(text);
    }

    void PlayFrom(string text)
    {
        Uri youtube = YouTubeMusic.Link(text);
        if (youtube != null) { OpenYouTubeLink(youtube); return; }
        MusicLink link = MusicLink.Parse(text);
        if (link == null) { Toast("Нужна ссылка на Яндекс Музыку или YouTube Music", false); return; }
        if (ToDevice && ChosenPeer() != null)
        {
            Peer p = ChosenPeer();
            string code = Devices.Code(p.Id) ?? "";
            Toast("Включаю " + link.What + " на " + p.Title + "…", true);
            RunOnDevice(p, code, LanClient.Command("link", 0, link.Path), "На " + p.Title + " не вошли в Яндекс", null);
            return;
        }
        if (Station.Snap().Phase == "connected")
        {
            RunOnStation(() => Station.PlayLink(link), "Включаю " + link.What + " на Станции");
            return;
        }
        RemotePlay("link", link.Path, link);   // в самом плеере
    }

    // ---------- меню ----------
    void ShowMenu(StackPanel items, UIElement anchor, PlacementMode where)
    {
        CloseSettings();
        if (menu != null) menu.IsOpen = false;
        menu = new Popup
        {
            Child = MenuBox(items), AllowsTransparency = true, StaysOpen = false, PopupAnimation = PopupAnimation.Fade,
            Placement = anchor != null ? where : PlacementMode.MousePoint, PlacementTarget = anchor
        };
        Popup opened = menu;
        opened.Opened += (x, e) =>
        {
            /* без этого меню из трея не закроется щелчком мимо него */
            HwndSource source = PresentationSource.FromVisual(opened.Child) as HwndSource;
            if (source != null) SetForegroundWindow(source.Handle);
        };
        menu.IsOpen = true;
    }

    void ShowSettings(UIElement anchor)
    {
        CloseSettings();
        if (menu != null) menu.IsOpen = false;
        settingsMenu = CascadeMenu.Create(SettingsPage(), anchor, PlacementMode.Top);
        settingsMenu.IsOpen = true;
    }

    void CloseSettings()
    {
        if (settingsMenu != null) settingsMenu.IsOpen = false;
        settingsMenu = null;
    }

    static Border MenuBox(UIElement items)
    {
        return new Border
        {
            Child = items, Background = MenuBack, CornerRadius = new CornerRadius(12), Padding = new Thickness(4), Margin = new Thickness(12),
            BorderBrush = Ui.Brush(0x26, 255, 255, 255), BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Opacity = 0.55 }
        };
    }

    UIElement Item(string text, Action act, bool closes) { return MenuRow("", text, "", act, closes); }
    UIElement Check(string text, bool on, Action act) { return MenuRow(on ? CheckGlyph : "", text, "", act, true); }

    UIElement MenuRow(string glyph, string text, string value, Action act, bool closes, FrameworkElement picture = null, Action<TextBlock> bindIcon = null)
    {
        Grid g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = picture == null ? new GridLength(30) : GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(1) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock icon = Ui.Label(glyph, 12, Ui.White, FontWeights.Normal, Ui.Icons);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(11, 1, 0, 0);
        TextBlock t = Ui.Label(text, 13.5, Ui.White, FontWeights.Normal, Ui.Text);
        t.Margin = new Thickness(0, 9, 16, 10);
        if (picture != null) t.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(t, 1);
        TextBlock v = Ui.Label(value, 12.5, Ui.Faint, FontWeights.Normal, Ui.Text);
        v.VerticalAlignment = VerticalAlignment.Center;
        v.Margin = new Thickness(0, 0, 12, 0);
        v.MaxWidth = 160;
        Grid.SetColumn(v, 2);
        if (bindIcon != null) bindIcon(icon);
        g.Children.Add(picture ?? icon);
        g.Children.Add(t);
        g.Children.Add(v);
        SolidColorBrush bg = Ui.Brush(0, 255, 255, 255);
        Border b = new Border { Child = g, CornerRadius = new CornerRadius(8), Background = bg, Cursor = Cursors.Hand };
        b.MouseEnter += (x, e) => Ui.Tint(bg, Color.FromArgb(0x1A, 255, 255, 255), 80);
        b.MouseLeave += (x, e) => Ui.Tint(bg, Color.FromArgb(0, 255, 255, 255), 120);
        Action invoke = () =>
        {
            if (closes)
            {
                if (menu != null) menu.IsOpen = false;
                CloseSettings();
            }
            act();
        };
        b.Tag = invoke;
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        b.MouseLeftButtonUp += (x, e) => { e.Handled = true; invoke(); };
        return b;
    }

    static TextBlock Note(string text)
    {
        TextBlock t = Ui.Label(text, 11.5, Ui.Faint, FontWeights.Normal, Ui.Text);
        t.TextWrapping = TextWrapping.Wrap;
        t.MaxWidth = 270;
        t.Margin = new Thickness(12, 6, 12, 6);
        return t;
    }

    static TextBlock Caption(string text)
    {
        TextBlock t = Ui.Label(text, 11.5, Ui.Faint, FontWeights.SemiBold, Ui.Text);
        t.Margin = new Thickness(12, 8, 12, 4);
        return t;
    }

    static UIElement Rule() { return new Border { Height = 1, Background = Ui.Brush(0x1F, 255, 255, 255), Margin = new Thickness(8, 4, 8, 4) }; }

    // «Где играет»: само выбирает то, что играет, или всегда одно и то же — как в виджете
    StackPanel SourcePage()
    {
        StackPanel items = new StackPanel { MinWidth = 290 };
        items.Children.Add(Caption("Что показывать и чем управлять"));
        Snapshot st = Station.Snap();
        bool moved = AddTransferToStation(items, st);
        moved |= AddTransferToDevices(items);
        if (moved) items.Children.Add(Rule());
        bool linked = Sources.Linked(st);
        string choice = Sources.Choice;
        if (!linked && choice == Sources.StationOnly) choice = Sources.Auto;
        items.Children.Add(Check("Авто — что включили последним", choice == Sources.Auto, () => Choose(Sources.Auto)));
        items.Children.Add(Check("Этот плеер — своя музыка", choice == Sources.Own, () => Choose(Sources.Own)));
        items.Children.Add(linked ? Check(Speaker(st.Name), choice == Sources.StationOnly, () => Choose(Sources.StationOnly))
            : Item("Яндекс Станция — войти…", () => { Choose(Sources.StationOnly); Go("login"); }, true));
        if (YouTubeSnapshot() != null || choice == YouTubeMusic.Source)
            items.Children.Add(Check(YouTubeMusic.Name, choice == YouTubeMusic.Source, () => Choose(YouTubeMusic.Source)));
        AddDevices(items, choice);
        List<string> apps = Players.Apps();
        foreach (string app in apps)
        {
            string a = app;
            items.Children.Add(Check(Players.Title(a), choice == a, () => Choose(a)));
        }
        /* выбранный плеер сейчас закрыт — оставляем его в списке, чтобы выбор было видно */
        if (choice.Length > 0 && choice != Sources.StationOnly && choice != Sources.Own && choice != YouTubeMusic.Source && !ToDevice && !apps.Contains(choice))
        {
            string c = choice;
            items.Children.Add(Check(Players.Title(c) + " — не запущен", true, () => Choose(c)));
        }
        /* что «Авто» не подхватывает — например, браузер, где смотрят ролики */
        List<string> skip = new List<string>();
        if (YouTubeSnapshot() != null) skip.Add(YouTubeMusic.Source);
        foreach (string app in apps) if (Sources.CanIgnore(app) && !skip.Contains(app)) skip.Add(app);
        foreach (string app in Sources.IgnoredApps()) if (!skip.Contains(app)) skip.Add(app);
        if (skip.Count > 0)
        {
            items.Children.Add(Rule());
            items.Children.Add(Caption("Не подхватывать в «Авто»"));
            foreach (string app in skip)
            {
                string a = app;
                bool off = Sources.Ignored(a);
                items.Children.Add(Check(Players.Title(a), off, () => { Sources.SetIgnored(a, !off); Refresh(); }));
            }
        }
        return items;
    }

    /* источник и место, где играют плейлисты Яндекса, связаны: выбрали «этот плеер» — плейлисты играют в плеере,
       Станцию — на Станции; и наоборот, «В плеере» / «На Станции» у плейлиста меняют источник */
    void Choose(string value)
    {
        Sources.Choice = value;
        Library.Source = value;
        if (value == Sources.Own) Library.Target = "here";
        else if (value == Sources.StationOnly) { Library.Target = "station"; Station.Nudge(); }
        Library.Save();
        if (value.StartsWith(Devices.Prefix, StringComparison.Ordinal)) WatchDevice(value.Substring(Devices.Prefix.Length));
        else Devices.Drop();
        Refresh();
        if (view.StartsWith("ym:")) FillActions();
    }

    static string SourceLabel()
    {
        string c = Sources.Choice;
        return c == Sources.Auto ? "авто" : c == Sources.StationOnly ? "Станция" : c == Sources.Own ? "этот плеер" : c.StartsWith(Devices.Prefix, StringComparison.Ordinal) ? DeviceLabel(c) : Players.Title(c);
    }

    static string DeviceLabel(string c)
    {
        Peer p = Devices.Find(c.Substring(Devices.Prefix.Length));
        return p != null ? p.Title : "устройство";
    }

    StackPanel SettingsPage()
    {
        StackPanel items = new StackPanel();
        items.Children.Add(CascadeMenu.Branch("Где играет", SourceLabel(), SourcePage, inset: 30));
        items.Children.Add(CascadeMenu.Branch("Звук", Library.Crossfade > 0 ? "Crossfade " + Library.Crossfade + " с" : "", SoundSettings, inset: 30));
        items.Children.Add(CascadeMenu.Branch("Общие настройки", "", GeneralSettings, inset: 30));
        items.Children.Add(CascadeMenu.Branch("Управление по сети", Library.Net ? "вкл" : "выкл", NetworkSettings, inset: 30));
        items.Children.Add(CascadeMenu.Branch("Горячие клавиши", "", HotkeySettings, inset: 30));
        items.Children.Add(CascadeMenu.Branch("Шаг громкости", VolumeScale.Percent + "%", VolumeStepSettings, inset: 30));
        items.Children.Add(CascadeMenu.Branch("Аккаунт Яндекса", "", AccountSettings, inset: 30));
        items.Children.Add(CascadeMenu.Branch("Обновления", Updater.Current.ToString(), UpdateSettings, inset: 30));
        items.Children.Add(Rule());
        items.Children.Add(Item("Выйти из плеера", () => { if (Quit != null) Quit(); }, true));
        return items;
    }

    StackPanel GeneralSettings()
    {
        var items = new StackPanel();
        bool auto = Autostart.Get(RunName);
        items.Children.Add(Check("Запускать вместе с Windows (в трее)", auto, () => Autostart.Set(RunName, System.Reflection.Assembly.GetExecutingAssembly().Location, "--tray", !auto)));
        if (Station.LoggedIn) items.Children.Add(Check("Играть Яндекс Музыку в плеере (неофициально)", Library.YmHere, ToggleYmHere));
        return items;
    }

    StackPanel VolumeStepSettings()
    {
        var items = new StackPanel();
        foreach (int step in VolumeScale.Steps)
        {
            int v = step;
            items.Children.Add(Check(v + "%", VolumeScale.Percent == v, () => VolumeScale.Percent = v));
        }
        items.Children.Add(Note("Для колеса мыши, стрелок и горячих клавиш. На тихой громкости, до 5%, шаг в 10 раз мельче (кроме Станции)."));
        return items;
    }

    StackPanel HotkeySettings()
    {
        var items = new StackPanel { MinWidth = 320 };
        foreach (string action in Hotkeys.Actions)
        {
            string a = action;
            Combo c = Hotkeys.Get(a);
            string value = c.Empty ? "не задано" : Hotkeys.Text(c) + (Hotkeys.Broken(a) ? " — занято" : "");
            items.Children.Add(MenuRow("", Hotkeys.Name(a), value, () => Hotkeys.Capture(this, a), true));
        }
        items.Children.Add(Note("Работают везде, даже когда плеер свёрнут в трей. Нажмите на действие, чтобы задать сочетание."));
        return items;
    }

    StackPanel UpdateSettings()
    {
        var items = new StackPanel();
        items.Children.Add(Check("Обновлять автоматически", Library.AutoUpdate, () => { Library.AutoUpdate = !Library.AutoUpdate; Library.Save(); }));
        items.Children.Add(Item("Проверить обновления", () => { if (CheckUpdates != null) CheckUpdates(); }, true));
        items.Children.Add(Item("Что нового в версиях", () => Updater.ShowChanges(null), true));
        return items;
    }

    StackPanel AccountSettings()
    {
        var items = new StackPanel();
        if (Station.LoggedIn)
        {
            string login = Station.Login;
            if (login.Length > 0) items.Children.Add(Note("Аккаунт Яндекса: " + login));
            items.Children.Add(Item("Выйти из аккаунта Яндекса", SignOut, true));
        }
        else items.Children.Add(Item("Войти в Яндекс…", () => Go("login"), true));
        return items;
    }

    // включить — только после предупреждения: это неофициально
    void ToggleYmHere()
    {
        if (Library.YmHere)
        {
            Library.YmHere = false;
        }
        else
        {
            if (!Ask("Плеер будет брать треки Яндекс Музыки напрямую — теми же запросами, что её приложение, с вашим входом. "
                + "Это неофициально и нарушает правила Яндекс Музыки: аккаунт теоретически могут ограничить, а Яндекс может в любой момент это сломать. "
                + "Нужна подписка Плюс. Так же работают волны и скачивание треков. Зашифрованные треки плеер пропустит (на Станции они играют).", "Включить")) return;
            Library.YmHere = true;
            Library.Target = "here";
        }
        Library.Save();
        LoadView();
        Toast(Library.YmHere ? "Яндекс Музыка играет в плеере" : "Яндекс Музыка в плеере выключена — включится снова, когда нажмёте «играть»", true);
    }

    // правый клик по треку внизу окна: оценить, поделиться, открыть
    StackPanel TrackItems()
    {
        StackPanel items = new StackPanel { MinWidth = 250 };
        bool transfer = AddTransferToStation(items, Station.Snap());
        if (!now.HasTrack || !now.CanRate)
        {
            if (!transfer) items.Children.Add(Note("Этот трек не из Яндекс Музыки — оценить и поделиться не получится"));
            return items;
        }
        if (transfer) items.Children.Add(Rule());
        items.Children.Add(Item(liked ? "Убрать из «Мне нравится»" : "Добавить в «Мне нравится»", () => Rate(true), true));
        items.Children.Add(Item(disliked ? "Снять дизлайк" : "Не нравится", () => Rate(false), true));
        AddTrackWave(items, now.Id, now.Title, now.Artist, Library.YmHere);
        items.Children.Add(Rule());
        AddShare(items);
        items.Children.Add(Item("Открыть в Яндекс Музыке", OpenTrack, true));
        return items;
    }

    void TrackMenu(UIElement anchor) { if (now.HasTrack) ShowMenu(TrackItems(), anchor, PlacementMode.Top); }

    void AddTrackWave(StackPanel items, string id, string title, string artist, bool playHere)
    {
        string wave = "track:" + id;
        if (!Station.IsWave(wave)) return;
        if (playHere)
            items.Children.Add(Item("Волна по треку", () => PlayWave(wave, title, artist, false), true));
        if (stationConnected)
            items.Children.Add(Item("Волна по треку на Станции", () => PlayWave(wave, title, artist, true), true));
    }

    void RowMenu(SongRow r)
    {
        Song s = r.Song;
        StackPanel items = new StackPanel { MinWidth = 240 };
        if (ToDevice)
        {
            items.Children.Add(Item("Включить на " + SourceLabel(), () => PlayRow(r), true));
            if (s.QueueToken.Length > 0)
                items.Children.Add(Item("Убрать из очереди", () => SendPeer("queueRemove", s.QueueToken), true));
            else if (s.Available)
            {
                items.Children.Add(Item("Играть следующим", () => SendPeer("queue", value: 1, song: s), true));
                items.Children.Add(Item("Добавить в очередь", () => SendPeer("queue", song: s), true));
            }
            if (s.QueueToken.Length > 0) { ShowMenu(items, null, PlacementMode.MousePoint); return; }
            items.Children.Add(Rule());
        }
        if (view == "queue")
        {
            int queued = int.Parse(r.Number) - (Engine.Current != null ? 2 : 1);
            if (queued >= 0) items.Children.Add(Item("Убрать из очереди", () =>
            {
                var future = Engine.Future();
                if (queued < future.Count && future[queued] == s) Engine.ChangeFuture(queued, false);
            }, true));
        }
        if (s.Remote)
        {
            items.Children.Add(Item("Слушать", () => PlayRow(r), true));
            ShowMenu(items, null, PlacementMode.MousePoint);
            return;
        }
        if (s.Local)
        {
            if (!ToDevice) items.Children.Add(Item("Слушать", () => PlayRow(r), true));
            if (s.Available && !ToDevice)
            {
                items.Children.Add(Item("Играть следующим", () => { Engine.PlayNext(s); Toast("Заиграет следующим", true); }, true));
                items.Children.Add(Item("Добавить в очередь", () => { Engine.Enqueue(s); Toast("Добавлено в очередь", true); }, true));
            }
            items.Children.Add(Item("Добавить в плейлист  ›", () => ListsPage(items, s), false));
            if (view.StartsWith("pl:")) items.Children.Add(Item("Убрать из плейлиста", () =>
            {
                LocalList l = FindList(view.Substring(3));
                if (l == null) return;
                l.Files.RemoveAll(f => string.Equals(f, s.Location, StringComparison.OrdinalIgnoreCase));
                Library.Save();
                LoadView();
                BuildSide();
            }, true));

            items.Children.Add(Rule());
            items.Children.Add(Item("Показать в папке", () => { try { Process.Start("explorer.exe", "/select,\"" + s.Location + "\""); } catch { } }, true));
        }
        else
        {
            if (s.Available)
            {
                items.Children.Add(Item("Слушать в плеере", () => { if (!EnsureYmHere()) return; List<Song> here = new List<Song>(); foreach (SongRow x in rows) if (x.Song.Available) here.Add(x.Song); Engine.Context = ""; Engine.Play(here, Math.Max(0, here.IndexOf(s))); }, true));
                AddTrackWave(items, s.Id, s.Title, s.Artist, true);
                if (!ToDevice) items.Children.Add(Item("Играть следующим", () => { if (!EnsureYmHere()) return; Engine.PlayNext(s); Toast("Заиграет следующим", true); }, true));
                if (!ToDevice) items.Children.Add(Item("Добавить в очередь", () => { if (!EnsureYmHere()) return; Engine.Enqueue(s); Toast("Добавлено в очередь", true); }, true));
                if (Downloads.Has(s.Id)) items.Children.Add(Item("Показать файл в папке", () => ShowFile(Downloads.Find(s.Id)), true));
                if (Downloads.Has(s.Id)) items.Children.Add(Item("Удалить скачанный файл", () => { Downloads.Remove(s.Id); Toast("Файл удалён — трек снова играет из сети", true); }, true));
                else items.Children.Add(Item("Скачать — играть без сети", () => Download(new[] { s }), true));
                items.Children.Add(Rule());
            }
            if (Station.Snap().Phase == "connected") items.Children.Add(Item("Включить на Станции", () => PlayOnStation(s), true));
            items.Children.Add(Item("Скопировать ссылку", () => Copy(Ym.Url(Ym.TrackPath(s))), true));
        }
        ShowMenu(items, null, PlacementMode.MousePoint);
    }

    void ListsPage(StackPanel items, Song s)
    {
        items.Children.Clear();
        foreach (LocalList l in Library.Lists)
        {
            LocalList target = l;
            items.Children.Add(Item(l.Name, () => AddTo(target, s), true));
        }
        items.Children.Add(Item("Новый плейлист…", () => NewList(s), true));
    }

    // ---------- лайк, дизлайк, «поделиться» — как в виджете ----------
    void ShowRate(Snapshot s)
    {
        bool can = s.HasTrack && s.CanRate;
        liked = s.Liked;
        disliked = s.Disliked;
        if (s.Id == rateId && (DateTime.UtcNow - rateAt).TotalSeconds < 5) { liked = rateLike; disliked = rateDislike; }
        Visibility v = can ? Visibility.Visible : Visibility.Collapsed;
        barLike.Visibility = barDislike.Visibility = npLike.Visibility = npDislike.Visibility = v;
        barLike.Glyph = npLike.Glyph = liked ? Ui.HeartFill : Ui.Heart;
        barLike.GlyphBrush = npLike.GlyphBrush = liked ? Ui.Love : Ui.Dim;
        barDislike.GlyphBrush = npDislike.GlyphBrush = disliked ? Ui.Love : Ui.Dim;
    }

    void Rate(bool isLike)
    {
        if (!now.HasTrack || !now.CanRate) return;
        string id = now.Id, source = now.Source;
        /* лайк снимает дизлайк и наоборот — как в самой Музыке */
        bool nl = isLike ? !liked : !disliked ? false : liked;
        bool nd = isLike ? (!liked ? false : disliked) : !disliked;
        bool on = isLike ? nl : nd;
        rateId = id; rateLike = nl; rateDislike = nd; rateAt = DateTime.UtcNow;
        ShowRate(now);
        if (on) { if (isLike) { barLike.Pulse(); npLike.Pulse(); } else { barDislike.Pulse(); npDislike.Pulse(); } }
        Task.Run(() =>
        {
            bool ok = Station.Rate(id, isLike ? "likes" : "dislikes", on);
            if (ok && on && !isLike) Sources.Command(source, "next", 0);   // дизлайк — сразу следующий трек
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ok)
                {
                    Toast(isLike ? (on ? "Добавлено в «Мне нравится»" : "Убрано из «Мне нравится»") : (on ? "Не нравится — включаю следующий" : "Дизлайк снят"), true);
                    return;
                }
                rateAt = DateTime.MinValue;
                ShowRate(now);
                Toast("Яндекс Музыка не ответила — попробуйте ещё раз", false);
            }));
        });
    }

    void AddShare(StackPanel items)
    {
        string id = now.Id, q = now.Artist + " " + now.Title;
        string text = now.Artist.Length > 0 ? now.Artist + " — " + now.Title : now.Title;
        items.Children.Add(Item("Скопировать ссылку", () => WithLink(id, q, Copy), true));
        items.Children.Add(Item("Отправить в Telegram", () => WithLink(id, q, link =>
            Station.Open("https://t.me/share/url?url=" + Uri.EscapeDataString(link) + "&text=" + Uri.EscapeDataString(text))), true));
        items.Children.Add(Item("Отправить во ВКонтакте", () => WithLink(id, q, link =>
            Station.Open("https://vk.com/share.php?url=" + Uri.EscapeDataString(link))), true));
        items.Children.Add(Item("Отправить в WhatsApp", () => WithLink(id, q, link =>
            Station.Open("https://wa.me/?text=" + Uri.EscapeDataString(text + " " + link))), true));
    }

    void ShareMenu(UIElement anchor)
    {
        if (!now.HasTrack || !now.CanRate) return;
        StackPanel items = new StackPanel { MinWidth = 240 };
        AddShare(items);
        ShowMenu(items, anchor, PlacementMode.Bottom);
    }

    void WithLink(string id, string q, Action<string> act)
    {
        Task.Run(() =>
        {
            string link = Station.Link(id, q);
            Dispatcher.BeginInvoke(new Action(() => act(link)));
        });
    }

    // буфер обмена бывает занят другой программой — WPF сам повторяет попытки около секунды
    void Copy(string link)
    {
        try { Clipboard.SetDataObject(link, true); Toast("Ссылка скопирована", true); }
        catch { Toast("Буфер обмена занят — попробуйте ещё раз", false); }
    }

    void OpenTrack()
    {
        if (!now.HasTrack || !now.CanRate) return;
        string id = now.Id, q = now.Artist + " " + now.Title;
        Task.Run(() => Station.Open(Station.Link(id, q)));
    }

    // ---------- плейлисты и папки ----------
    void NewList(Song first)
    {
        int n = Library.Lists.Count + 1;
        string name = Prompt("Название плейлиста", "Плейлист " + n);
        if (string.IsNullOrEmpty(name)) return;
        if (FindList(name) != null) { Toast("Такой плейлист уже есть", false); return; }
        LocalList l = new LocalList { Name = name };
        if (first != null) l.Files.Add(first.Location);
        Library.Lists.Add(l);
        Library.Save();
        if (first == null) Go("pl:" + name);
        else { BuildSide(); Toast("Добавлено в «" + name + "»", true); }
    }

    void AddTo(LocalList l, Song s)
    {
        if (l.Files.Exists(f => string.Equals(f, s.Location, StringComparison.OrdinalIgnoreCase))) { Toast("Уже есть в «" + l.Name + "»", false); return; }
        l.Files.Add(s.Location);
        Library.Save();
        BuildSide();
        if (view == "pl:" + l.Name) LoadView();
        Toast("Добавлено в «" + l.Name + "»", true);
    }

    void Rename(LocalList l)
    {
        string name = Prompt("Новое название плейлиста", l.Name);
        if (string.IsNullOrEmpty(name) || name == l.Name) return;
        if (FindList(name) != null) { Toast("Такой плейлист уже есть", false); return; }
        l.Name = name;
        Library.Save();
        Go("pl:" + name);
    }

    void Delete(LocalList l)
    {
        if (!Ask("Удалить плейлист «" + l.Name + "»? Сами файлы останутся на месте.", "Удалить")) return;
        Library.Lists.Remove(l);
        Library.Save();
        Go("all");
    }

    sealed class Owner32 : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle { get; set; }
    }

    void AddFolder()
    {
        using (System.Windows.Forms.FolderBrowserDialog d = new System.Windows.Forms.FolderBrowserDialog())
        {
            d.Description = "Выберите папку с музыкой";
            d.ShowNewFolderButton = false;
            if (d.ShowDialog(new Owner32 { Handle = new WindowInteropHelper(this).Handle }) != System.Windows.Forms.DialogResult.OK) return;
            Library.AddFolder(d.SelectedPath);
        }
        if (view == "folders") { LoadView(); BuildSide(); } else Go("all");
        Toast("Папка добавлена", true);
    }

    // ---------- окошки в тон плееру ----------
    Window Dialog()
    {
        Window d = new Window
        {
            Title = "Resonance", Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Background = Brushes.Transparent, Foreground = Ui.White, FontFamily = Ui.Text,
            WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
        };
        if (IsVisible) d.Owner = this;
        System.Windows.Shell.WindowChrome.SetWindowChrome(d, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(-1), UseAeroCaptionButtons = false
        });
        d.MouseLeftButtonDown += (s, e) => { if (e.Handled || e.OriginalSource is TextBox) return; try { d.DragMove(); } catch { } };
        d.Resources.Add(typeof(TextBox), Xaml<Style>(BoxStyle));
        d.SourceInitialized += (s, e) =>
        {
            Chrome(d, 0x1F1F1F);
            if (!Frost(d)) d.Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1E, 0x25));
        };
        return d;
    }

    // содержимое окошка на затемнённом стекле
    static UIElement Frosted(UIElement content)
    {
        Grid g = new Grid();
        g.Children.Add(new Rectangle { Fill = new LinearGradientBrush(Color.FromArgb(0xB4, 0x16, 0x18, 0x1F), Color.FromArgb(0xD8, 0x0E, 0x10, 0x15), 35) });
        g.Children.Add(content);
        return g;
    }

    static StackPanel Buttons(Window d, string yes, Action accept)
    {
        StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        row.Children.Add(Pill("Отмена", "", false, () => d.Close()));
        Border b = Pill(yes, "", true, accept);
        b.Margin = new Thickness(0);
        row.Children.Add(b);
        return row;
    }

    // «введите название»; null — передумали
    string Prompt(string caption, string value)
    {
        Window d = Dialog();
        StackPanel p = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };
        p.Children.Add(Ui.Label(caption, 15, Ui.White, FontWeights.Bold, Ui.Text));
        TextBox box = new TextBox { Text = value, Margin = new Thickness(0, 14, 0, 18), Height = 38, Padding = new Thickness(14, 0, 14, 1), MaxLength = 80 };
        p.Children.Add(box);
        bool ok = false;
        Action accept = () => { ok = true; d.Close(); };
        p.Children.Add(Buttons(d, "Готово", accept));
        d.Content = Frosted(p);
        d.PreviewKeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; accept(); } else if (e.Key == Key.Escape) d.Close(); };
        d.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
        d.ShowDialog();
        return ok ? box.Text.Trim() : null;
    }

    bool Ask(string text, string yes)
    {
        Window d = Dialog();
        StackPanel p = new StackPanel { Margin = new Thickness(22, 20, 22, 20) };
        TextBlock t = Ui.Label(text, 14, Ui.White, FontWeights.Normal, Ui.Text);
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, 0, 0, 22);
        p.Children.Add(t);
        bool ok = false;
        Action accept = () => { ok = true; d.Close(); };
        p.Children.Add(Buttons(d, yes, accept));
        d.Content = Frosted(p);
        d.PreviewKeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; accept(); } else if (e.Key == Key.Escape) d.Close(); };
        d.ShowDialog();
        return ok;
    }

    static Border Pill(string text, string glyph, bool primary, Action act)
    {
        Brush fg = primary ? Ink : Ui.White;
        StackPanel p = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph.Length > 0)
        {
            TextBlock icon = Ui.Label(glyph, 13, fg, FontWeights.Normal, Ui.Icons);
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(0, 1, 8, 0);
            icon.TextTrimming = TextTrimming.None;
            p.Children.Add(icon);
        }
        p.Children.Add(Ui.Label(text, 13, fg, FontWeights.SemiBold, Ui.Text));
        Border b = new Border
        {
            Child = p, CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 8, 17, 9), Margin = new Thickness(0, 0, 10, 0),
            Background = primary ? Brushes.White : Ui.Brush(0x16, 255, 255, 255), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center
        };
        if (!primary) { b.BorderBrush = Outline; b.BorderThickness = new Thickness(1); }
        b.MouseEnter += (s, e) => { if (primary) b.Opacity = 0.88; else b.BorderBrush = Ui.Brush(0x80, 255, 255, 255); };
        b.MouseLeave += (s, e) => { b.Opacity = 1; if (!primary) b.BorderBrush = Outline; };
        /* нажатие «съедаем»: иначе окошко, которое можно таскать мышью, начнёт перетаскиваться и кнопка не сработает */
        b.MouseLeftButtonDown += (s, e) => e.Handled = true;
        b.MouseLeftButtonUp += (s, e) => { e.Handled = true; act(); };
        return b;
    }

    // ---------- вход в Яндекс ----------
    UIElement LoginPage()
    {
        StackPanel p = new StackPanel { Orientation = Orientation.Horizontal };
        Border box = new Border { Width = 200, Height = 200, Background = Brushes.White, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top };
        loginQr = new Image { Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        box.Child = loginQr;
        StackPanel t = new StackPanel { Margin = new Thickness(24, 2, 0, 0), Width = 380 };
        t.Children.Add(Paragraph("Наведите камеру телефона на код и подтвердите вход в Яндекс ID. Вход общий у плеера и виджета."));
        Border open = Pill("Войти в браузере", Ui.Open, false, () => Task.Run(() => Station.OpenLogin()));
        open.HorizontalAlignment = HorizontalAlignment.Left;
        t.Children.Add(open);
        loginState = Paragraph("Готовлю код для входа…");
        loginState.Margin = new Thickness(0, 16, 0, 0);
        t.Children.Add(loginState);
        p.Children.Add(box);
        p.Children.Add(t);
        loginLink = "";
        return p;
    }

    void AskLogin()
    {
        askedAt = DateTime.UtcNow;
        Task.Run(() => { try { Station.StartLogin(); } catch (Exception e) { Station.Log("плеер: вход — " + e.Message); } });
    }

    void ShowLogin(Snapshot st)
    {
        if (loginQr == null) return;
        if (st.Link.Length > 0)
        {
            if (st.Link != loginLink) { loginLink = st.Link; loginQr.Source = Ui.QrImage(st.Link, 188, VisualTreeHelper.GetDpi(this).PixelsPerDip); }
            loginState.Text = "Ждём подтверждения…";
            return;
        }
        loginState.Text = st.Note == "expired" ? "Код устарел — готовлю новый…" : st.Note.Length > 0 && st.Note != "relogin" ? "Не получается: " + st.Note : "Готовлю код для входа…";
        if ((DateTime.UtcNow - askedAt).TotalSeconds > 15) AskLogin();
    }

    void SignOut()
    {
        if (!Ask("Выйти из аккаунта Яндекса? Выход будет и в виджете.", "Выйти")) return;
        Task.Run(() => Station.Logout());
    }

    // ---------- что играет и управление этим ----------
    void Send(string c, double v)
    {
        string source = now.Source;
        if (source == Engine.Id) Engine.Command(c, v);
        else if ((c == "next" || c == "prev") && StepOnDevice(c == "next" ? 1 : -1)) return;   // список отсюда — переключаем сами
        else Task.Run(() => Sources.Command(source, c, v));
    }

    // сочетание клавиш нажали где угодно в Windows
    public void Hotkey(string action)
    {
        if (action == "playpause") PlayPause();
        else if (action == "next") { if (now.HasTrack) Send("next", 0); }
        else if (action == "prev") { if (now.HasTrack) Send("prev", 0); }
        else if (action == "volup") WheelAnywhere(120);
        else if (action == "voldown") WheelAnywhere(-120);
        else if (action == "like") Rate(true);
    }

    void PlayPause()
    {
        if (!now.HasTrack && ToDevice) { SendPeer("play"); return; }
        if (!now.HasTrack) { PlayAll(Library.Shuffle); return; }
        now.Playing = !now.Playing;   // значок меняем сразу
        play.Playing = now.Playing;
        Send("playpause", 0);
    }

    void Loudness(double v)
    {
        if (!now.HasTrack || volume < 0) return;
        volume = Math.Max(0, Math.Min(1, Math.Round(v, now.Source.Length == 0 ? 2 : 3)));
        volumeAt = DateTime.UtcNow;
        loud.Set(VolumeScale.Position(volume));
        volButton.Glyph = volume == 0 ? Ui.Mute : Ui.Volume;
        Send("volume", volume);
    }

    // колесо над нижней полосой — громкость того, что играет
    void Wheel(int delta)
    {
        if (!now.HasTrack || volume < 0) return;
        Loudness(VolumeScale.Step(volume, delta, now.Source.Length == 0));
    }

    // горячая клавиша: работают в другом окне — громкость видна внизу экрана
    void WheelAnywhere(int delta)
    {
        if (!now.HasTrack || volume < 0) return;
        double from = volume;
        Wheel(delta);
        if (!IsActive) VolumeOsd.Show(from, volume, Gold.Color);
    }

    void Mute()
    {
        if (!now.HasTrack || volume < 0) return;
        if (volume > 0) { muteFrom = volume; Loudness(0); }
        else Loudness(muteFrom > 0 ? muteFrom : 0.5);
    }

    public void Refresh()
    {
        Snapshot s = snapper();
        Snapshot st = Station.Snap();
        ShowYouTubeDock();
        bool connected = st.Phase == "connected";
        if (stationConnected != connected)
        {
            stationConnected = connected;
            if (view.StartsWith("ym:")) FillActions();
        }
        bool signed = Station.LoggedIn;
        if (signed != logged)
        {
            logged = signed;
            ym = new List<YmList>();
            ymSongs.Clear();
            ymFailed = false;
            if (signed) LoadYmLists();
            if (signed && view == "login") Go("ym:3");
            else { LoadView(); BuildSide(); }
        }
        if (view == "login" && !signed) ShowLogin(st);
        status.Text = Busy();
        if (s.Source != now.Source) volumeAt = DateTime.MinValue;   // у нового источника своя громкость
        now = s;
        if ((DateTime.UtcNow - volumeAt).TotalSeconds > 1.5) volume = s.Volume;
        ShowRate(s);
        ShowBar(s);
        if (pane.Visibility == Visibility.Visible) ShowPaneState(s, st);
        if (LyricsOn) ShowLyrics(s);
        CheckSleep(s);
        RefreshSharedQueue();
        FollowDeviceQueue(s);
        ShowFoot(st);
        PaintModes();
        Mark();
    }

    bool IsStationSection(string section, Snapshot station)
    {
        return station.HasTrack && station.Source.Length == 0 && stationSourceView == section &&
            (section != "ym:wave" || stationWaveId == Quick.PersonalWave);
    }

    bool IsViewPlaying()
    {
        if (!now.HasTrack || !now.Playing) return false;
        if (ToSpeaker && view.StartsWith("ym:")) return IsStationSection(view, now);
        if (view == "queue" && ToDevice) return true;
        if (now.Source != Engine.Id) return false;
        if (view == "queue") return true;
        if (view == "ym:wave") return Engine.Wave.Length > 0 && Engine.Playing;
        return activeSourceView == view;
    }

    void ShowBar(Snapshot s)
    {
        bool track = s.HasTrack;
        barTitle.Text = track ? s.Title : "Ничего не играет";
        barArtist.Text = track ? s.Artist : Idle(s);
        play.Playing = track && s.Playing;
        bool headOn = track && s.Playing && IsViewPlaying();
        if (headPlayButton != null) headPlayButton.Playing = headOn;
        if (topPlay != null) topPlay.Playing = headOn;
        double d = track ? s.Duration : 0, p = track ? Math.Max(0, d > 0 ? Math.Min(s.Progress, d) : s.Progress) : 0;
        if (!seek.Dragging) { seek.Set(d > 0 ? p / d : 0); tCur.Text = Clock(p); }
        tDur.Text = Clock(d);
        seek.Opacity = track && d > 0 ? 1 : 0.4;
        prev.Opacity = next.Opacity = track ? 1 : 0.4;
        if (!loud.Dragging) loud.Set(VolumeScale.Position(volume));
        loud.ToolTip = track && volume >= 0 ? "Громкость · " + VolumeScale.Text(volume) : null;
        loud.Opacity = track && volume >= 0 ? 1 : 0.35;
        volButton.Glyph = track && volume == 0 ? Ui.Mute : Ui.Volume;
        bool own = !track || s.Source == Engine.Id;
        sourceName.Text = own ? "" : s.Source.Length == 0 ? "Станция" : s.Source.StartsWith(Devices.Prefix, StringComparison.Ordinal) ? s.Name : Players.Title(s.Source);
        sourceName.Visibility = own || narrowBar ? Visibility.Collapsed : Visibility.Visible;
        sourceName.Foreground = Gold;
        sourceButton.GlyphBrush = own ? Ui.Dim : Gold;
        string cover = track ? s.Cover : "";
        if (cover == barCover) return;
        barCover = cover;
        if (cover.Length == 0) SetCover(null);
        else LoadPicture(cover, img => { if (barCover == cover) SetCover(img); });
    }

    // обложка того, что играет: внизу, справа большая со свечением, её цвет — полосе позиции и фону панели
    void SetCover(BitmapImage img)
    {
        ImageBrush brush = img != null ? new ImageBrush(img) { Stretch = Stretch.UniformToFill } : null;
        barPicture.Fill = brush;
        npPicture.Fill = brush;
        npGlow.Source = img;
        npGlow.Opacity = img != null ? 0.75 : 0;
        Color accent = img != null ? Ui.AccentOf(img) : Colors.White;
        seek.Accent = accent;
        SetAccent(img != null ? accent : Calm);
        barGlow.Color = accent;
        barGlow.Opacity = img != null ? 0.75 : 0;
        Wash(img);
        PaneTint(img != null ? Ui.Deep(accent, 0.45) : Color.FromRgb(0x2E, 0x2E, 0x36));
        Color deep = Ui.Deep(accent, 0.45);
        lyricsTint.Color = img != null ? Color.FromArgb(0x66, deep.R, deep.G, deep.B) : Color.FromArgb(0x14, 255, 255, 255);
    }

    void PaneTint(Color c)
    {
        c = Color.FromArgb(0x7A, c.R, c.G, c.B);   // на стекле — полупрозрачно
        if (instant) { paneStop.BeginAnimation(GradientStop.ColorProperty, null); paneStop.Color = c; return; }
        paneStop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(c, TimeSpan.FromMilliseconds(600)));
    }

    static string Idle(Snapshot s)
    {
        if (s.Phase == "connected") return (s.Name.Length > 0 ? s.Name : "Станция") + " ждёт: «Алиса, включи музыку»";
        if (s.Phase == "search" || s.Phase == "connecting") return "Ищу Станцию в сети…";
        return "Двойной щелчок по треку — и он заиграет";
    }

    static string Where(Snapshot s)
    {
        if (!s.HasTrack && s.Phase == "idle") return "Пока нигде";
        if (s.Source == Engine.Id) return "Этот плеер";
        if (s.Source.StartsWith(Devices.Prefix, StringComparison.Ordinal)) return s.Name;
        if (s.Source.Length > 0) return Players.Title(s.Source);
        return Speaker(s.Name);
    }

    static string Speaker(string name)
    {
        if (name.Length == 0) return "Яндекс Станция";
        return name.IndexOf("станци", StringComparison.CurrentCultureIgnoreCase) >= 0 ? name : "Станция «" + name + "»";
    }

    void ShowPaneState(Snapshot s, Snapshot st)
    {
        bool track = s.HasTrack;
        npTitle.Text = track ? s.Title : "Ничего не играет";
        npArtist.Text = track ? s.Artist : Idle(s);
        npTools.Visibility = track && s.CanRate ? Visibility.Visible : Visibility.Collapsed;
        whereName.Text = Where(s);
        whereNote.Text = Sources.Choice == Sources.Auto ? "Источник: авто" : "Источник выбран вами";
        ShowStation(st);
        ShowNext();
    }

    void ShowStation(Snapshot st)
    {
        bool signed = Station.LoggedIn;
        string key = (signed ? st.Phase : "out") + "|" + st.Name + "|" + st.Note;
        if (key == stationKey) return;
        stationKey = key;
        stationTools.Children.Clear();
        if (!signed)
        {
            stationText.Text = "Войдите в Яндекс — появятся «Мне нравится», ваши плейлисты, лайки и управление колонкой.";
            stationTools.Children.Add(Small(Pill("Войти", UserGlyph, true, () => Go("login"))));
        }
        else if (st.Phase == "connected")
        {
            stationText.Text = Speaker(st.Name) + " на связи. Включить на ней:";
            stationTools.Children.Add(Small(Pill("Мою волну", WaveGlyph, false, () => OnSpeaker("wave"))));
            stationTools.Children.Add(Small(Pill("Мне нравится", Ui.HeartFill, false, () => OnSpeaker("3"))));
            stationTools.Children.Add(Small(Pill("Ссылку из буфера", LinkGlyph, false, PlayClipboard)));
        }
        else if (st.Phase == "connecting") stationText.Text = "Подключаюсь к колонке…";
        else stationText.Text = st.Note.Length > 0 ? "Колонка не найдена. Компьютер и Станция должны быть в одной сети." : "Ищу Станцию в домашней сети…";
        stationTools.Visibility = stationTools.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowNext()
    {
        Song up = !ToDevice ? Engine.Upcoming : peerQueueSongs.Count == 0 ? null : peerQueueSongs[0];
        string key = up == null ? "" : up.Key;
        if (key == nextKey) return;
        nextKey = key;
        nextCard.Visibility = up == null ? Visibility.Collapsed : Visibility.Visible;
        if (up == null) return;
        nextTitle.Text = up.Title;
        nextArtist.Text = up.Artist.Length > 0 ? up.Artist : "Неизвестный исполнитель";
        nextPicture.Fill = null;
        ImageSource got = Thumbs.Get(up, img => { if (nextKey == key) nextPicture.Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill }; });
        if (got != null) nextPicture.Fill = new ImageBrush(got) { Stretch = Stretch.UniformToFill };
    }

    void PaintModes()
    {
        shuffle.GlyphBrush = Library.Shuffle ? Gold : Ui.Dim;
        repeat.Glyph = Library.Repeat == 2 ? RepeatOneGlyph : RepeatGlyph;
        repeat.GlyphBrush = Library.Repeat > 0 ? Gold : Ui.Dim;
        /* перемешивание и повтор — свои у этого плеера; когда играет другое, они его не касаются */
        shuffle.Opacity = repeat.Opacity = !now.HasTrack || now.Source == Engine.Id ? 1 : 0.35;
        /* у другого устройства свои перемешивание и повтор — отсюда ими не управляем */
        bool device = now.Source.StartsWith(Devices.Prefix, StringComparison.Ordinal);
        shuffle.Visibility = repeat.Visibility = microBar || device ? Visibility.Collapsed : Visibility.Visible;
        queueButton.GlyphBrush = view == "queue" ? Gold : Ui.Dim;
    }

    // подсветить в списке то, что играет
    void Mark()
    {
        Snapshot s = now;
        Song own = Engine.Current;
        bool ownPlaying = Engine.Playing;
        foreach (SongRow r in rows)
        {
            Song x = r.Song;
            bool mine = own != null && x.Key == own.Key;
            bool other = !x.Local && !mine && s.HasTrack && s.Source != Engine.Id
                && (s.Source.Length == 0 ? s.Id == x.Id : s.Title == x.Title && Has(s.Artist, x.Artist.Split(',')[0]));
            r.Current = mine || other;
            r.Live = mine ? ownPlaying : other && s.Playing;
        }
    }

    string Busy() { string p = Library.Progress; return p.Length > 0 ? p : Downloads.Progress; }

    // папка скачанного в Проводнике
    void OpenSaved()
    {
        try { System.IO.Directory.CreateDirectory(Downloads.Folder); Process.Start("explorer.exe", "\"" + Downloads.Folder + "\""); }
        catch (Exception e) { Station.Log("плеер: папка не открылась — " + e.Message); }
    }

    // файл в Проводнике, выделенным
    void ShowFile(string file)
    {
        if (file == null) { Toast("Файла уже нет — скачайте трек ещё раз", false); return; }
        try { Process.Start("explorer.exe", "/select,\"" + file + "\""); } catch { }
    }

    void OnDownloads()
    {
        status.Text = Busy();
        foreach (SongRow r in rows) r.Recheck();
    }

    // скачать треки Яндекса — сперва включив «Играть Яндекс Музыку в плеере», через тот же запрос
    void Download(IEnumerable<Song> list)
    {
        if (!Library.YmHere) { ToggleYmHere(); if (!Library.YmHere) return; }
        int n = Downloads.Add(list);
        Toast(n == 0 ? "Уже скачано" : "Скачиваю: " + Count(n), true);
    }

    void OnLibrary()
    {
        status.Text = Busy();
        if (view == "all" || view == "saved" || view.StartsWith("pl:"))
        {
            LocalList l = view.StartsWith("pl:") ? FindList(view.Substring(3)) : null;
            songs = l != null ? Library.SongsOf(l) : view == "saved" ? Downloads.Songs() : Library.Songs;
            KeepPlace(Rows);
        }
        BuildSide();
    }

    void OnEngine()
    {
        if (Engine.Playing) PauseYouTube();
        if (view == "queue") { songs = QueueSongs(); KeepPlace(Rows); FillActions(); }
        BuildSide();
        Mark();
    }

    // правый клик по значку в трее
    public void TrayMenu(Action quit)
    {
        StackPanel items = new StackPanel { MinWidth = 230 };
        items.Children.Add(Item("Открыть плеер", Open, true));
        Snapshot s = snapper();
        if (s.HasTrack)
        {
            items.Children.Add(Item(s.Playing ? "Пауза" : "Играть", () => { now = snapper(); PlayPause(); }, true));
            items.Children.Add(Item("Следующий трек", () => { now = snapper(); Send("next", 0); }, true));
            if (s.CanRate) items.Children.Add(Item(s.Liked ? "Убрать из «Мне нравится»" : "Мне нравится", () => { now = snapper(); ShowRate(now); Rate(true); }, true));
        }
        items.Children.Add(Rule());
        items.Children.Add(Item("Выйти из плеера", quit, true));
        ShowMenu(items, null, PlacementMode.MousePoint);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

    void Keys(object sender, KeyEventArgs e)
    {
        if (peerPrompt != null && e.Key == Key.Escape) { HidePeerPanel(); e.Handled = true; return; }
        if (PairingHasFocus) return;   // вводят код устройства
        bool typing = Keyboard.FocusedElement is TextBox, ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (ctrl && e.Key == Key.F) { search.Focus(); search.SelectAll(); }
        else if (e.Key == Key.Escape && typing) { ClearSearch(); list.Focus(); }
        else if (e.Key == Key.System && e.SystemKey == Key.F4) Close();
        else if (e.Key == Key.System && e.SystemKey == Key.Left) Travel(-1);
        else if (e.Key == Key.System && e.SystemKey == Key.Right) Travel(1);
        else if (!typing && e.Key == Key.Space) PlayPause();
        else if (ctrl && !typing && e.Key == Key.Right) { if (now.HasTrack) Send("next", 0); }
        else if (ctrl && !typing && e.Key == Key.Left) { if (now.HasTrack) Send("prev", 0); }
        else if (ctrl && e.Key == Key.Up) Wheel(120);
        else if (ctrl && e.Key == Key.Down) Wheel(-120);
        else if (ctrl && !typing && e.Key == Key.V) PlayClipboard();
        else return;
        e.Handled = true;
    }

    static byte[] CoverBytes(string uri)
    {
        if (uri.StartsWith("player:")) return Engine.Art(uri);
        if (uri.StartsWith("local:")) return Players.Cover(uri);
        if (uri.StartsWith(Devices.Prefix)) return Devices.Picture(uri);
        if (YouTubeMusic.CoverUrl(uri)) return Station.YouTubeCover(uri);
        return Station.Picture(uri, "400x400");
    }

    // большие обложки; последние несколько помним, чтобы не качать снова
    void LoadPicture(string uri, Action<BitmapImage> done)
    {
        BitmapImage known;
        lock (big) if (big.TryGetValue(uri, out known)) { done(known); return; }
        Task.Run(() =>
        {
            BitmapImage img = null;
            try { img = Thumbs.Decode(CoverBytes(uri), 480); } catch { img = null; }
            if (img != null)
                lock (big)
                    if (!big.ContainsKey(uri))
                    {
                        big[uri] = img;
                        bigAge.Enqueue(uri);
                        while (bigAge.Count > 16) big.Remove(bigAge.Dequeue());
                    }
            Dispatcher.BeginInvoke(new Action(() => done(img)));
        });
    }

    static string Clock(double s)
    {
        if (!(s > 0)) s = 0;
        int t = (int)s;
        return t >= 3600 ? t / 3600 + ":" + (t / 60 % 60).ToString("00") + ":" + (t % 60).ToString("00") : t / 60 + ":" + (t % 60).ToString("00");
    }

    static string Long(double s)
    {
        int m = (int)(s / 60);
        return m >= 60 ? m / 60 + " ч " + m % 60 + " мин" : m + " мин";
    }

    static string Plural(int n, string one, string few, string many)
    {
        int a = n % 10, b = n % 100;
        return n + " " + (a == 1 && b != 11 ? one : a >= 2 && a <= 4 && (b < 12 || b > 14) ? few : many);
    }

    static string Count(int n) { return Plural(n, "трек", "трека", "треков"); }

    // ---------- проверка вида: раздел в картинку, не показывая окно на экране ----------
    static void Wait(int ms)
    {
        DispatcherFrame frame = new DispatcherFrame();
        DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (s, e) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    // раздел или search:запрос [+playing|+station][+nopane][+lyrics][+menu:source|settings|track|sleep][+w1280][+h800]
    public void Render(string spec, string file)
    {
        instant = true;
        string[] parts = spec.Split('+');
        int width = 1280, height = 800, n, scroll = 0;
        bool sample = false, speaker = false, words = false;
        string menuKind = null;
        for (int i = 1; i < parts.Length; i++)
        {
            string p = parts[i];
            if (p == "playing") sample = true;
            else if (p == "station") { sample = true; speaker = true; }
            else if (p == "nopane") ShowPane(false);
            else if (p == "lyrics") words = true;
            else if (p.StartsWith("menu:")) menuKind = p.Substring(5);
            else if (p.StartsWith("w") && int.TryParse(p.Substring(1), out n)) width = n;
            else if (p.StartsWith("h") && int.TryParse(p.Substring(1), out n)) height = n;
            else if (p.StartsWith("y") && int.TryParse(p.Substring(1), out n)) scroll = n;
        }
        if (sample) { Snapshot fake = Sample(speaker); snapper = () => fake; }
        if (parts[0].StartsWith("search:"))
        {
            query = parts[0].Substring(7);
            quietSearch = true;
            search.Text = query;
            quietSearch = false;
            parts[0] = "search";
        }
        Go(parts[0]);
        if (words) PaneTab("lyrics");
        for (int i = 0; i < 150 && (Library.Scanning || ymLoading || listLoading); i++) Wait(100);
        Refresh();
        if (menuKind != null)
        {
            StackPanel items = menuKind == "source" ? SourcePage() : menuKind == "track" ? TrackItems() : menuKind == "sleep" ? SleepPage() : SettingsPage();
            Border box = MenuBox(items);
            Border back = new Border { Background = PanelBack, Child = box };
            back.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            back.Arrange(new Rect(back.DesiredSize));
            back.UpdateLayout();
            Save(back, (int)Math.Ceiling(back.ActualWidth), (int)Math.Ceiling(back.ActualHeight), 1.5, file);
            return;
        }
        FrameworkElement root = (FrameworkElement)Content;
        Content = null;
        Fit(width);
        Grid stage = new Grid { Resources = Resources };
        stage.Children.Add(Desktop());
        stage.Children.Add(root);
        System.Windows.Documents.TextElement.SetForeground(stage, Ui.White);
        System.Windows.Documents.TextElement.SetFontFamily(stage, Ui.Text);
        stage.Measure(new Size(width, height));
        stage.Arrange(new Rect(0, 0, width, height));
        stage.UpdateLayout();
        for (int i = 0; i < (words ? 12 : 4); i++) { Wait(500); Refresh(); stage.UpdateLayout(); }
        if (scroll > 0)
        {
            ScrollViewer v = list.Visibility == Visibility.Visible ? Inner<ScrollViewer>(list) : page;
            if (v != null) { v.ScrollToVerticalOffset(scroll); stage.UpdateLayout(); Wait(300); OnScroll(scroll); stage.UpdateLayout(); }
        }
        Save(stage, width, height, 1, file);
    }

    // как будто под окном рабочий стол, размытый Windows
    static UIElement Desktop()
    {
        Grid d = new Grid { Background = new LinearGradientBrush(Color.FromRgb(0x1B, 0x2A, 0x5C), Color.FromRgb(0x3A, 0x1C, 0x4A), 30), ClipToBounds = true };
        d.Children.Add(new Ellipse { Width = 760, Height = 560, Fill = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0xD1)), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-160, -120, 0, 0) });
        d.Children.Add(new Ellipse { Width = 680, Height = 600, Fill = new SolidColorBrush(Color.FromRgb(0xC2, 0x4E, 0x8E)), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -140, -160) });
        d.Children.Add(new Ellipse { Width = 420, Height = 380, Fill = new SolidColorBrush(Color.FromRgb(0x1F, 0xA8, 0x8E)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(200, 0, 0, 120) });
        d.Effect = new BlurEffect { Radius = 140 };
        return d;
    }

    static void Save(FrameworkElement stage, int width, int height, double scale, string file)
    {
        RenderTargetBitmap picture = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(stage);
        PngBitmapEncoder png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(picture));
        using (FileStream f = File.Create(file)) png.Save(f);
    }

    // пример того, что играет: первый трек из «Мне нравится», будто его играет Spotify или Станция
    static Snapshot Sample(bool speaker)
    {
        Song s = null;
        try { if (Station.LoggedIn) foreach (Song x in Station.YmSongs("3")) if (x.CoverUri.Length > 0 && x.Available) { s = x; break; } }
        catch { s = null; }
        if (s == null) s = new Song { Title = "Are You With Me", Artist = "Lost Frequencies", Duration = 138 };
        double d = s.Duration > 0 ? s.Duration : 180;
        return new Snapshot
        {
            Phase = "connected", Source = speaker ? "" : "Spotify.exe", Name = speaker ? "Станция Мини" : "Spotify", HasTrack = true, Playing = true,
            Title = s.Title, Artist = s.Artist, Cover = s.CoverUri, Duration = d, Progress = d * 0.37, Volume = 0.62,
            Id = s.Id, CanRate = s.Id.Length > 0, Liked = true, HasNext = true, HasPrev = true
        };
    }

    // ---------- оформление списка и полей (разметка читается при запуске окна) ----------
    const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    const string ScrollStyle = @"<Style NS TargetType='ScrollBar'>
  <Setter Property='Width' Value='12'/><Setter Property='MinWidth' Value='12'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='ScrollBar'>
      <Grid Background='Transparent'>
        <Track x:Name='PART_Track' IsDirectionReversed='True'>
          <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'><Border x:Name='t' Margin='3,4' CornerRadius='3' Background='#2EFFFFFF'/>
            <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='t' Property='Background' Value='#70FFFFFF'/></Trigger></ControlTemplate.Triggers>
          </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
        </Track>
      </Grid>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>";

    const string BoxStyle = @"<Style NS TargetType='TextBox'>
  <Setter Property='Foreground' Value='White'/><Setter Property='CaretBrush' Value='White'/><Setter Property='FontSize' Value='13.5'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='TextBox'>
      <Border x:Name='box' CornerRadius='19' Background='#18FFFFFF' BorderBrush='#22FFFFFF' BorderThickness='1.5'>
        <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center' Focusable='False'/>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='box' Property='Background' Value='#22FFFFFF'/><Setter TargetName='box' Property='BorderBrush' Value='#36FFFFFF'/></Trigger>
        <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='box' Property='BorderBrush' Value='#D0FFFFFF'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>";

    const string PlainStyle = @"<Style NS TargetType='ListBoxItem'>
  <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='ListBoxItem'><ContentPresenter/></ControlTemplate>
  </Setter.Value></Setter>
</Style>";

    const string ItemStyle = @"<Style NS TargetType='ListBoxItem'>
  <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
  <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  <Setter Property='Margin' Value='12,0,12,0'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='ListBoxItem'>
      <Grid>
        <Border x:Name='hover' CornerRadius='12' Background='#14FFFFFF' Opacity='0'/>
        <Border x:Name='chosen' CornerRadius='12' Background='#2EFFFFFF' Opacity='0'/>
        <Border Background='Transparent' Padding='12,0,12,0'><ContentPresenter/></Border>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'>
          <Trigger.EnterActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName='hover' Storyboard.TargetProperty='Opacity' To='1' Duration='0:0:0.12'/></Storyboard></BeginStoryboard></Trigger.EnterActions>
          <Trigger.ExitActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName='hover' Storyboard.TargetProperty='Opacity' To='0' Duration='0:0:0.28'/></Storyboard></BeginStoryboard></Trigger.ExitActions>
        </Trigger>
        <Trigger Property='IsSelected' Value='True'>
          <Trigger.EnterActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName='chosen' Storyboard.TargetProperty='Opacity' To='1' Duration='0:0:0.14'/></Storyboard></BeginStoryboard></Trigger.EnterActions>
          <Trigger.ExitActions><BeginStoryboard><Storyboard><DoubleAnimation Storyboard.TargetName='chosen' Storyboard.TargetProperty='Opacity' To='0' Duration='0:0:0.22'/></Storyboard></BeginStoryboard></Trigger.ExitActions>
        </Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>";

    const string RowTemplate = @"<DataTemplate NS >
  <Grid Height='56' Opacity='{Binding Shade}' Background='Transparent'>
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width='40'/><ColumnDefinition Width='1.3*'/><ColumnDefinition Width='{DynamicResource AlbumCol}'/><ColumnDefinition Width='64'/>
    </Grid.ColumnDefinitions>
    <TextBlock x:Name='num' Text='{Binding Number}' Foreground='#99FFFFFF' FontSize='14' VerticalAlignment='Center' HorizontalAlignment='Center' Margin='0,0,10,0'/>
    <TextBlock x:Name='mark' Text='&#xE767;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' Foreground='{DynamicResource AccentBrush}' FontSize='13' VerticalAlignment='Center' HorizontalAlignment='Center' Margin='0,0,10,0' Visibility='Collapsed'/>
    <Grid x:Name='eq' Width='14' Height='13' VerticalAlignment='Center' HorizontalAlignment='Center' Margin='0,0,10,0' Visibility='Collapsed'>
      <Rectangle x:Name='e1' Width='3' Height='13' RadiusX='1' RadiusY='1' Fill='{DynamicResource AccentBrush}' HorizontalAlignment='Left' VerticalAlignment='Bottom' RenderTransformOrigin='0.5,1'><Rectangle.RenderTransform><ScaleTransform ScaleY='0.5'/></Rectangle.RenderTransform></Rectangle>
      <Rectangle x:Name='e2' Width='3' Height='13' RadiusX='1' RadiusY='1' Fill='{DynamicResource AccentBrush}' HorizontalAlignment='Center' VerticalAlignment='Bottom' RenderTransformOrigin='0.5,1'><Rectangle.RenderTransform><ScaleTransform ScaleY='0.9'/></Rectangle.RenderTransform></Rectangle>
      <Rectangle x:Name='e3' Width='3' Height='13' RadiusX='1' RadiusY='1' Fill='{DynamicResource AccentBrush}' HorizontalAlignment='Right' VerticalAlignment='Bottom' RenderTransformOrigin='0.5,1'><Rectangle.RenderTransform><ScaleTransform ScaleY='0.65'/></Rectangle.RenderTransform></Rectangle>
    </Grid>
    <Border x:Name='hover' Tag='play' Background='Transparent' Width='30' Height='30' VerticalAlignment='Center' HorizontalAlignment='Center' Margin='0,0,10,0' Visibility='Collapsed' Cursor='Hand'>
      <Path Data='M 0,0 L 0,12 L 10.4,6 Z' Fill='White' Stroke='White' StrokeThickness='1' StrokeLineJoin='Round' Stretch='Uniform' Width='11' Height='13' Margin='2,0,0,0'/>
    </Border>
    <Grid Grid.Column='1' Margin='0,0,16,0'>
      <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
      <Border Width='40' Height='40' CornerRadius='8' Background='#1FFFFFFF' VerticalAlignment='Center'>
        <Grid>
          <TextBlock Text='&#xE8D6;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='15' Foreground='#59FFFFFF' HorizontalAlignment='Center' VerticalAlignment='Center'/>
          <Rectangle RadiusX='8' RadiusY='8'><Rectangle.Fill><ImageBrush ImageSource='{Binding Art}' Stretch='UniformToFill'/></Rectangle.Fill></Rectangle>
        </Grid>
      </Border>
      <StackPanel Grid.Column='1' VerticalAlignment='Center' Margin='12,0,0,0'>
        <TextBlock x:Name='title' Text='{Binding Title}' Foreground='White' FontSize='14.5' TextTrimming='CharacterEllipsis'/>
        <DockPanel Margin='0,2,0,0'>
          <TextBlock x:Name='saved' DockPanel.Dock='Left' Text='&#xE896;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='11' Foreground='{DynamicResource AccentBrush}' VerticalAlignment='Center' Margin='0,1,6,0' Visibility='Collapsed' ToolTip='Скачан — играет без сети'/>
          <TextBlock Text='{Binding Artist}' Foreground='#A6FFFFFF' FontSize='13' TextTrimming='CharacterEllipsis'/>
        </DockPanel>
      </StackPanel>
    </Grid>
    <TextBlock Grid.Column='2' Text='{Binding Album}' Foreground='#A6FFFFFF' FontSize='13' TextTrimming='CharacterEllipsis' VerticalAlignment='Center' Margin='0,0,16,0'/>
    <TextBlock Grid.Column='3' Text='{Binding Time}' Foreground='#A6FFFFFF' FontSize='13' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,6,0'/>
  </Grid>
  <DataTemplate.Triggers>
    <DataTrigger Binding='{Binding Saved}' Value='True'><Setter TargetName='saved' Property='Visibility' Value='Visible'/></DataTrigger>
    <DataTrigger Binding='{Binding Current}' Value='True'>
      <Setter TargetName='title' Property='Foreground' Value='{DynamicResource AccentBrush}'/>
      <Setter TargetName='num' Property='Visibility' Value='Collapsed'/>
      <Setter TargetName='mark' Property='Visibility' Value='Visible'/>
    </DataTrigger>
    <DataTrigger Binding='{Binding Live}' Value='True'>
      <Setter TargetName='mark' Property='Visibility' Value='Collapsed'/>
      <Setter TargetName='eq' Property='Visibility' Value='Visible'/>
      <DataTrigger.EnterActions>
        <BeginStoryboard Name='bounce'>
          <Storyboard>
            <DoubleAnimation Storyboard.TargetName='e1' Storyboard.TargetProperty='(UIElement.RenderTransform).(ScaleTransform.ScaleY)' From='0.25' To='1' Duration='0:0:0.45' AutoReverse='True' RepeatBehavior='Forever'/>
            <DoubleAnimation Storyboard.TargetName='e2' Storyboard.TargetProperty='(UIElement.RenderTransform).(ScaleTransform.ScaleY)' From='1' To='0.3' Duration='0:0:0.38' AutoReverse='True' RepeatBehavior='Forever'/>
            <DoubleAnimation Storyboard.TargetName='e3' Storyboard.TargetProperty='(UIElement.RenderTransform).(ScaleTransform.ScaleY)' From='0.45' To='0.95' Duration='0:0:0.52' AutoReverse='True' RepeatBehavior='Forever'/>
          </Storyboard>
        </BeginStoryboard>
      </DataTrigger.EnterActions>
      <DataTrigger.ExitActions><StopStoryboard BeginStoryboardName='bounce'/></DataTrigger.ExitActions>
    </DataTrigger>
    <DataTrigger Binding='{Binding IsMouseOver, RelativeSource={RelativeSource AncestorType=ListBoxItem}}' Value='True'>
      <Setter TargetName='num' Property='Visibility' Value='Collapsed'/>
      <Setter TargetName='mark' Property='Visibility' Value='Collapsed'/>
      <Setter TargetName='eq' Property='Visibility' Value='Collapsed'/>
      <Setter TargetName='hover' Property='Visibility' Value='Visible'/>
    </DataTrigger>
  </DataTemplate.Triggers>
</DataTemplate>";
}
