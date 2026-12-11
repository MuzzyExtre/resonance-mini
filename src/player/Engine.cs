// Своё воспроизведение локальной музыки (проигрывателем Windows): очередь, перемешивание, повтор.
// Windows видит его в своей панели управления музыкой и отдаёт ему мультимедийные клавиши клавиатуры.
// Все вызовы — из потока окна
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

static partial class Engine
{
    public const string Id = Sources.Own;        // имя этого источника
    public const string Name = "Плеер Resonance";

    static MediaPlayer player;
    static Dispatcher ui = Dispatcher.CurrentDispatcher;
    static readonly List<Song> context = new List<Song>();   // откуда играем: список, с которого начали
    static readonly List<Song> upNext = new List<Song>();    // добавленное в очередь — играет первым
    static List<int> order = new List<int>();
    static int at = -1, failures;
    static Song current;
    static bool wants;                            // должно играть
    static byte[] art;
    static string artKey = "";
    static RandomAccessStreamReference artRef;
    static readonly Random random = new Random();

    public static string Context = "";       // откуда играем: раздел плеера ("all", "pl:…") — чтобы продолжить после перезапуска
    static double startAt;                    // открыть трек с этого места

    public static event Action Changed;
    public static event Action<string> Problem;

    public static void Init(Dispatcher d)
    {
        ui = d;
        Sources.OwnSnap = Snap;
        Sources.OwnCommand = Command;
        DispatcherTimer clock = new DispatcherTimer(DispatcherPriority.Background, d) { Interval = TimeSpan.FromSeconds(5) };
        clock.Tick += (s, e) => { if (Playing) Timeline(-1); };
        clock.Start();
    }

    public static Song Current { get { return current; } }
    public static bool Playing { get { return current != null && wants; } }
    public static List<Song> Queue { get { return new List<Song>(upNext); } }

    // что заиграет следующим: из очереди, иначе из списка; null — ничего
    public static Song Upcoming
    {
        get
        {
            if (current == null) return null;
            if (upNext.Count > 0) return upNext[0];
            if (order.Count == 0) return null;
            if (at + 1 < order.Count) return context[order[at + 1]];
            return Library.Repeat == 1 && !Library.Shuffle ? context[order[0]] : null;
        }
    }

    static MediaPlayer Player
    {
        get
        {
            if (player != null) return player;
            player = new MediaPlayer();
            player.CommandManager.IsEnabled = false;   // карточкой в Windows управляем сами
            player.Volume = Library.Volume;
            player.MediaOpened += (s, e) => ui.BeginInvoke(new Action(() => { failures = 0; Opened(); Timeline(-1); }));
            player.MediaEnded += (s, e) => ui.BeginInvoke(new Action(Ended));
            player.MediaFailed += (s, e) => { string why = e.Error + " " + e.ErrorMessage; ui.BeginInvoke(new Action(() => Failed(why))); };
            player.SystemMediaTransportControls.ButtonPressed += (s, e) =>
            {
                SystemMediaTransportControlsButton b = e.Button;
                ui.BeginInvoke(new Action(() =>
                {
                    if (b == SystemMediaTransportControlsButton.Play) { if (!wants) Toggle(); }
                    else if (b == SystemMediaTransportControlsButton.Pause) { if (wants) Toggle(); }
                    else if (b == SystemMediaTransportControlsButton.Next) Next(true);
                    else if (b == SystemMediaTransportControlsButton.Previous) Prev();
                }));
            };
            player.SystemMediaTransportControls.PlaybackPositionChangeRequested += (s, e) =>
            {
                TimeSpan to = e.RequestedPlaybackPosition;
                ui.BeginInvoke(new Action(() => Seek(to.TotalSeconds)));
            };
            return player;
        }
    }

    // ---------- волна (неофициально): бесконечный поток Яндекса, догружается сам ----------
    static string wave = "", waveBatch = "";
    static bool waveBusy;
    public static string Wave { get { return wave; } }   // "" — играет обычный список

    public static void PlayWave(string station)
    {
        if (!Station.IsWave(station)) return;
        int mine = ++waveTicket;
        Task.Run(() =>
        {
            string batch;
            List<Song> got = null;
            bool net = false;
            try { got = Station.WaveTracks(station, null, out batch); } catch (Exception e) { Station.Log("волна: " + e.Message); batch = ""; net = NoNetwork(e); }
            ui.BeginInvoke(new Action(() =>
            {
                if (mine != waveTicket) return;
                if (net) { GoOffline(); return; }
                if (got == null || got.Count == 0) { Action<string> p = Problem; if (p != null) p("Яндекс Музыка не дала волну — попробуйте ещё раз"); return; }
                context.Clear();
                context.AddRange(got);
                wave = station; waveBatch = batch;
                order = new List<int>();
                for (int i = 0; i < context.Count; i++) order.Add(i);
                at = 0; failures = 0;
                upNext.Clear();
                Context = "";
                string st = wave, bt = waveBatch;
                Task.Run(() => Station.WaveFeedback(st, bt, "radioStarted", null, 0));
                Start(context[0]);
            }));
        });
    }
    static int waveTicket;

    // следующая пачка волны; then — сразу включить следующий трек, когда придёт
    static void MoreWave(bool then)
    {
        if (waveBusy || wave.Length == 0) return;
        waveBusy = true;
        string station = wave, after = context.Count > 0 ? context[context.Count - 1].Id : "";
        Task.Run(() =>
        {
            string batch;
            List<Song> got = null;
            bool net = false;
            try { got = Station.WaveTracks(station, after, out batch); } catch (Exception e) { Station.Log("волна: " + e.Message); batch = ""; net = NoNetwork(e); }
            ui.BeginInvoke(new Action(() =>
            {
                waveBusy = false;
                if (station != wave) return;
                if (got == null) { if (then && net) GoOffline(); return; }   // волна кончилась, а сети нет
                HashSet<string> seen = new HashSet<string>();
                foreach (Song s in context) seen.Add(s.Key);
                foreach (Song s in got) if (seen.Add(s.Key)) { context.Add(s); order.Add(context.Count - 1); }
                if (batch.Length > 0) waveBatch = batch;
                if (then && at + 1 < order.Count) { at++; Start(context[order[at]]); }
            }));
        });
    }

    static void WaveSays(string type, Song s, double played)
    {
        if (wave.Length == 0 || s == null || s.Local) return;
        string st = wave, bt = waveBatch;
        Task.Run(() => Station.WaveFeedback(st, bt, type, s, played));
    }

    // начать с трека index списка songs
    public static void Play(IList<Song> songs, int index)
    {
        if (songs == null || index < 0 || index >= songs.Count) return;
        wave = ""; waveTicket++; OfflineNow = false;
        context.Clear();
        context.AddRange(songs);
        BuildOrder(index);
        failures = 0;
        Start(context[index]);
    }

    // список с выбранного трека и сразу с нужного места (ссылка с другого устройства)
    public static void PlayAt(IList<Song> songs, int index, double position)
    {
        Play(songs, index);
        startAt = Math.Max(0, position);
    }

    // трек, присланный с другого устройства, — с того места, где он там играл
    public static void PlayRemote(Song s, double position)
    {
        Context = "";
        Play(new Song[] { s }, 0);
        startAt = Math.Max(0, position);   // применится, когда файл откроется
    }

    static void BuildOrder(int first)
    {
        order = new List<int>();
        for (int i = 0; i < context.Count; i++) order.Add(i);
        if (!Library.Shuffle || wave.Length > 0) { at = first; return; }
        /* выбранный трек — первым, остальные вперемешку */
        order[0] = first; order[first] = 0;
        for (int i = order.Count - 1; i > 1; i--)
        {
            int j = 1 + random.Next(i);
            int t = order[i]; order[i] = order[j]; order[j] = t;
        }
        at = 0;
    }

    static void Start(Song s) { Start(s, true); }

    static int opening;   // какой трек открываем сейчас — ссылка на трек Яндекса приходит не сразу

    public static DateTime StartedAt;   // когда начался текущий трек — обновляться удобнее всего на стыке треков

    static void Start(Song s, bool play)
    {
        current = s; wants = play; art = null; artKey = ""; artRef = null;
        StartedAt = DateTime.UtcNow;
        if (play) startAt = 0;
        int mine = ++opening;
        if (s.Local)
        {
            try
            {
                Player.Source = MediaSource.CreateFromUri(new Uri(s.Location));
                if (play) Player.Play();
            }
            catch (Exception e) { Failed(e.Message); return; }
        }
        else if (Downloads.Find(s.Id) != null)
        {
            /* скачанный трек Яндекса — из файла, без сети. Лайки и волна по-прежнему знают его номер */
            try
            {
                Player.Source = MediaSource.CreateFromUri(new Uri(Downloads.Find(s.Id)));
                if (play) Player.Play();
            }
            catch (Exception e) { Failed(e.Message); return; }
        }
        else
        {
            /* трек Яндекс Музыки (неофициально): ссылку на файл узнаём в фоне */
            Player.Source = null;
            string id = s.Id;
            Task.Run(() =>
            {
                string url = null;
                bool net = false;
                try { url = Station.YmStream(id); } catch (Exception e) { Station.Log("плеер: трек Яндекса — " + e.Message); net = NoNetwork(e); }
                ui.BeginInvoke(new Action(() =>
                {
                    if (mine != opening || current != s) return;
                    /* сети нет: играло — переходим на скачанное; открыли плеер и трек ждёт на паузе — просто ждёт */
                    if (url == null && net) { if (wants) GoOffline(); return; }
                    if (url == null) { Failed("Яндекс Музыка не дала трек — нужна подписка Плюс, или он доступен только в её приложении"); return; }
                    try
                    {
                        Player.Source = MediaSource.CreateFromUri(new Uri(url));
                        if (wants) Player.Play();
                    }
                    catch (Exception e) { Failed(e.Message); }
                }));
            });
        }
        Publish();
        LoadArt(s);
        if (play) Sources.Follow(Id);
        if (wave.Length > 0)
        {
            if (play) WaveSays("trackStarted", s, 0);
            if (at >= order.Count - 2) MoreWave(false);   // заранее, чтобы следующий был под рукой
        }
        Raise();
    }

    static void Opened()
    {
        if (startAt <= 0 || player == null) return;
        try { player.PlaybackSession.Position = TimeSpan.FromSeconds(startAt); } catch { }
        startAt = 0;
        Timeline(-1);
    }

    // после перезапуска: тот же трек и то же место, на паузе — нажать «играть», и музыка продолжится
    public static void Restore(IList<Song> songs, int index, double position, string from)
    {
        if (songs == null || index < 0 || index >= songs.Count) return;
        context.Clear();
        context.AddRange(songs);
        BuildOrder(index);
        failures = 0;
        Context = from;
        startAt = Math.Max(0, position);
        Start(context[index], false);
    }

    // запомнить, где остановились: трек, место и раздел
    public static void Remember()
    {
        Library.ResumeFile = current != null && !current.Remote ? current.Location : "";   // ссылка на другое устройство после перезапуска не откроется
        Library.ResumeAt = current != null ? Math.Round(Position, 1) : 0;
        Library.ResumeContext = current != null ? Context : "";
    }

    // таймер сна: за четыре секунды тихо убавляем звук и ставим на паузу; громкость в настройках не меняется
    public static void FadeOut()
    {
        if (player == null || !Playing) return;
        DispatcherTimer t = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromMilliseconds(100) };
        int step = 0;
        t.Tick += (s, e) =>
        {
            step++;
            player.Volume = Library.Volume * Math.Max(0, 1 - step / 40.0);
            if (step < 40 && wants) return;
            t.Stop();
            if (wants) Toggle();
            player.Volume = Library.Volume;
        };
        t.Start();
    }

    public static void Toggle()
    {
        if (current == null) return;
        wants = !wants;
        /* трек Яндекса, которому при открытии плеера не досталось ссылки (не было сети), — открываем заново */
        if (wants && !current.Local && Downloads.Find(current.Id) == null && Player.Source == null)
        {
            double keep = startAt;
            Start(current, true);
            startAt = keep;
            return;
        }
        if (wants) { Player.Play(); Sources.Follow(Id); }
        else Player.Pause();
        Publish();
        Raise();
    }

    public static void Next(bool byHand)
    {
        if (current != null && player != null) WaveSays(byHand ? "skip" : "trackFinished", current, player.PlaybackSession.Position.TotalSeconds);
        if (upNext.Count > 0)
        {
            Song s = upNext[0];
            upNext.RemoveAt(0);
            Start(s);
            return;
        }
        if (order.Count == 0) return;
        if (wave.Length > 0 && at + 1 >= order.Count) { MoreWave(true); return; }   // волна не кончается
        if (at + 1 < order.Count) at++;
        else if (Library.Repeat == 1 || byHand) { if (Library.Shuffle) BuildOrder(random.Next(context.Count)); else at = 0; }
        else
        {
            wants = false;
            Player.Pause();
            Player.PlaybackSession.Position = TimeSpan.Zero;
            Publish(); Raise();
            return;
        }
        Start(context[order[at]]);
    }

    public static void Prev()
    {
        if (current == null) return;
        /* в начале трека — предыдущий, дальше — сначала этот, как в обычных плеерах; повтор всех — с первого на последний */
        if (order.Count == 0 || Player.PlaybackSession.Position.TotalSeconds > 3 || (at <= 0 && Library.Repeat != 1)) { Seek(0); return; }
        at = at > 0 ? at - 1 : order.Count - 1;
        Start(context[order[at]]);
    }

    public static void Seek(double seconds)
    {
        if (current == null || seconds < 0) return;
        Player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
        Timeline(seconds);
        Raise();
    }

    public static void SetVolume(double v)
    {
        Library.Volume = Math.Max(0, Math.Min(1, v));
        if (player != null) player.Volume = Library.Volume;
    }

    public static void SetShuffle(bool on)
    {
        Library.Shuffle = on;
        if (current != null && context.Count > 0) BuildOrder(Math.Max(0, context.IndexOf(current)));
        Library.Save();
        Raise();
    }

    public static void CycleRepeat()
    {
        Library.Repeat = (Library.Repeat + 1) % 3;
        Library.Save();
        Raise();
    }

    public static void PlayNext(Song s) { upNext.Insert(0, s); Raise(); }
    public static void Enqueue(Song s) { upNext.Add(s); Raise(); }
    public static void Dequeue(int i) { if (i >= 0 && i < upNext.Count) { upNext.RemoveAt(i); Raise(); } }

    // играть сейчас то, что стоит в очереди под номером i; всё, что было до него, убирается
    public static void PlayQueued(int i)
    {
        if (i < 0 || i >= upNext.Count) return;
        Song s = upNext[i];
        upNext.RemoveRange(0, i + 1);
        Start(s);
    }

    public static void Stop()
    {
        current = null; wants = false; upNext.Clear(); context.Clear(); order.Clear(); at = -1;
        if (player != null) { player.Source = null; Publish(); }
        Raise();
    }

    static void Ended()
    {
        if (Library.Repeat == 2 && current != null) { Player.PlaybackSession.Position = TimeSpan.Zero; Player.Play(); return; }
        Next(false);
    }

    static void Failed(string why)
    {
        if (current == null) return;
        Station.Log("плеер: не проиграть «" + current.Title + "» — " + why);
        Action<string> p = Problem;
        if (p != null) p("Не получилось проиграть «" + current.Title + "»");
        if (!wants) { Publish(); Raise(); return; }   // трек ждал на паузе — сам дальше не переключаемся
        /* битый файл пропускаем, но не бесконечно: вдруг пропала вся папка */
        if (++failures < 5) Next(false);
        else { wants = false; Publish(); Raise(); }
    }

    static void Raise() { Action c = Changed; if (c != null) c(); }

    // ---------- без сети — как в Яндекс Музыке: играет скачанное, а за ним своя музыка ----------
    static bool NoNetwork(Exception e)
    {
        /* сервер ответил (даже ошибкой) — сеть есть; не ответил вовсе — нет */
        for (Exception x = e; x != null; x = x.InnerException)
        {
            System.Net.WebException w = x as System.Net.WebException;
            if (w != null && w.Response == null) return true;
            if (x is System.Net.Sockets.SocketException || x is TimeoutException || x is System.IO.IOException) return true;
        }
        return false;
    }

    public static bool OfflineNow;   // играем скачанное, потому что пропала сеть

    static void GoOffline()
    {
        Action<string> p = Problem;
        List<Song> saved = new List<Song>(), own = new List<Song>();
        foreach (Song s in Library.Songs) (Downloads.Mine(s.Location) ? saved : own).Add(s);
        if (saved.Count + own.Count == 0)
        {
            wants = false; Publish(); Raise();
            if (p != null) p("Нет интернета, а скачанных и своих треков нет");
            return;
        }
        Mix(saved); Mix(own);
        saved.AddRange(own);
        Context = "";
        Play(saved, 0);
        OfflineNow = true;
        if (p != null) p("Нет интернета — играю скачанное" + (own.Count > 0 ? " и вашу музыку" : ""));
    }

    static void Mix(List<Song> l)
    {
        for (int i = l.Count - 1; i > 0; i--) { int j = random.Next(i + 1); Song t = l[i]; l[i] = l[j]; l[j] = t; }
    }

    static void LoadArt(Song s)
    {
        Task.Run(() =>
        {
            byte[] b = s.Local ? Library.Art(s.Location) : Station.Picture(s.CoverUri, "400x400");
            RandomAccessStreamReference r = null;
            if (b != null)
                try
                {
                    InMemoryRandomAccessStream m = new InMemoryRandomAccessStream();
                    using (DataWriter w = new DataWriter(m.GetOutputStreamAt(0))) { w.WriteBytes(b); WinRt.Wait<uint>(w.StoreAsync()); w.DetachStream(); }
                    r = RandomAccessStreamReference.CreateFromStream(m);
                }
                catch { }
            ui.BeginInvoke(new Action(() =>
            {
                if (current != s || b == null) return;
                art = b; artRef = r;
                artKey = "player:" + s.Key.ToLowerInvariant().GetHashCode().ToString("x8") + "-" + b.Length;
                Publish();
                Raise();
            }));
        });
    }

    public static byte[] Art(string key) { byte[] b = art; return key == artKey ? b : null; }

    // карточка в панели управления музыкой Windows
    static void Publish()
    {
        if (player == null) return;
        try
        {
            SystemMediaTransportControls c = player.SystemMediaTransportControls;
            if (current == null) { c.IsEnabled = false; return; }
            c.IsEnabled = c.IsPlayEnabled = c.IsPauseEnabled = c.IsNextEnabled = c.IsPreviousEnabled = true;
            c.PlaybackStatus = wants ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            SystemMediaTransportControlsDisplayUpdater u = c.DisplayUpdater;
            u.ClearAll();
            u.Type = MediaPlaybackType.Music;
            u.MusicProperties.Title = current.Title;
            u.MusicProperties.Artist = current.Artist;
            u.MusicProperties.AlbumTitle = current.Album;
            string ym = current.Local ? Downloads.YandexId(current.Location) : current.Id;
            if (Station.IsTrackId(ym)) u.MusicProperties.Genres.Add(Players.IdMark + ym);   // виджету: оценка без поиска
            if (artRef != null) u.Thumbnail = artRef;
            u.Update();
            Timeline(-1);
        }
        catch (Exception e) { Station.Log("плеер: карточка Windows — " + e.Message); }
    }

    // позиция в панели Windows: по ней виджет рисует полосу и перематывает. at < 0 — текущая
    static void Timeline(double at)
    {
        if (player == null || current == null) return;
        try
        {
            MediaPlaybackSession s = player.PlaybackSession;
            double dur = s.NaturalDuration.TotalSeconds > 0 ? s.NaturalDuration.TotalSeconds : current.Duration;
            double pos = at >= 0 ? at : s.Position.TotalSeconds;
            SystemMediaTransportControlsTimelineProperties t = new SystemMediaTransportControlsTimelineProperties();
            t.StartTime = t.MinSeekTime = TimeSpan.Zero;
            t.EndTime = t.MaxSeekTime = TimeSpan.FromSeconds(Math.Max(0, dur));
            t.Position = TimeSpan.FromSeconds(Math.Max(0, Math.Min(dur, pos)));
            player.SystemMediaTransportControls.UpdateTimelineProperties(t);
        }
        catch (Exception e) { Station.Log("плеер: позиция для Windows — " + e.Message); }
    }

    // что играет здесь; null — ничего не выбрано
    public static Snapshot Snap()
    {
        if (current == null || player == null) return null;
        MediaPlaybackSession s = player.PlaybackSession;
        double dur = s.NaturalDuration.TotalSeconds > 0 ? s.NaturalDuration.TotalSeconds : current.Duration;
        Snapshot snap = new Snapshot
        {
            Source = Id, Phase = "connected", Name = wave.Length > 0 ? "Волна" : Name, HasTrack = true, Playing = wants, Id = current.Local ? "player:" + current.Location : current.Id,
            Title = current.Title, Artist = current.Artist.Length > 0 ? current.Artist : "Неизвестный исполнитель", Cover = artKey,
            Duration = dur, Progress = s.Position.TotalSeconds, Volume = Library.Volume, HasNext = true, HasPrev = true
        };
        if (!current.Local) Station.Mark(snap, current.Id);   // трек Яндекса: лайк, дизлайк, «поделиться»
        return snap;
    }

    // команды виджета — те же, что у колонки; приходят из фонового потока
    public static void Command(string c, double v)
    {
        ui.BeginInvoke(new Action(() =>
        {
            if (c == "playpause") Toggle();
            else if (c == "play") { if (!wants) Toggle(); }
            else if (c == "pause") { if (wants) Toggle(); }
            else if (c == "next") Next(true);
            else if (c == "prev") Prev();
            else if (c == "seek") Seek(v);
            else if (c == "volume") SetVolume(v);
        }));
    }
}
