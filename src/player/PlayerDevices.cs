// «Где играет» → другое устройство Resonance в сети: телефон или плеер на другом компьютере.
// Весь плеер показывает его и управляет им, музыка отсюда включается там. Образец — android/…/ui/MainViewModel.kt
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

sealed partial class PlayerWindow
{
    Border pairBox;
    TextBox pairCode;
    TextBlock pairTitle, pairNote;
    Peer pairPeer;
    Action pairThen;          // что сделать, когда код подошёл
    bool pairBusy;

    bool ToDevice { get { return Sources.Choice.StartsWith(Devices.Prefix, StringComparison.Ordinal); } }
    string DeviceId { get { return ToDevice ? Sources.Choice.Substring(Devices.Prefix.Length) : null; } }

    void InitDevices()
    {
        Sources.DeviceSnap = Devices.Snap;
        Sources.DeviceCommand = Devices.Command;
        Devices.Failed += m => Dispatcher.BeginInvoke(new Action(() => Toast(m, false)));
        Devices.Lost += (id, code) => Dispatcher.BeginInvoke(new Action(() =>
        {
            Peer p = Devices.Find(id);
            string name = p != null ? p.Title : "устройством";
            bool chosen = DeviceId == id;
            if (chosen) Choose(Sources.Auto);
            if (!code) { Toast("Нет связи с " + name, false); return; }
            /* старая версия сама требует код — спрашиваем один раз */
            Devices.ForgetCode(id);
            if (p != null && chosen) AskCode(p, () => Choose(Devices.Prefix + id));
        }));
        /* ищем устройства, только пока окно открыто: это нужно, чтобы выбрать, а не чтобы играть */
        IsVisibleChanged += (s, e) => Devices.Listen(IsVisible);
        if (DeviceId != null) WatchDevice(DeviceId);
    }

    void WatchDevice(string id)
    {
        Peer p = Devices.Find(id);
        if (p == null || p.Host.Length == 0) { Choose(Sources.Auto); return; }
        Devices.Use(p, Devices.Code(id) ?? "");
    }

    static string KindName(Peer p) { return p.Kind == "phone" ? "телефон" : "компьютер"; }

    // ---------- «Где играет»: найденные устройства ----------
    void AddDevices(StackPanel items, string choice)
    {
        List<Peer> peers = Devices.Visible();
        string chosen = DeviceId;
        bool listed = false;
        if (peers.Count > 0 || chosen != null) items.Children.Add(Caption("Устройства в сети"));
        if (chosen != null) items.Children.Add(Item("Музыка на устройстве", BrowsePeer, true));
        foreach (Peer peer in peers)
        {
            Peer p = peer;
            if (p.Id == chosen) listed = true;
            items.Children.Add(Check(p.Title + " — " + KindName(p), choice == Devices.Prefix + p.Id, () => UseDevice(p)));
        }
        /* выбранное устройство сейчас не видно — оставляем его в списке, чтобы выбор было видно */
        if (chosen != null && !listed)
        {
            Peer p = Devices.Find(chosen);
            if (p != null) items.Children.Add(Check(p.Title + " — не видно в сети", true, () => UseDevice(p)));
        }
    }

    void UseDevice(Peer p)
    {
        Devices.Remember(p, Devices.Code(p.Id) ?? "");   // запоминаем адрес: после перезапуска выбор сохранится
        Choose(Devices.Prefix + p.Id);
    }

    // перенести то, что играет здесь, на устройство — с той же секунды
    bool AddTransferToDevices(StackPanel items)
    {
        Song song = Engine.Current;
        Snapshot own = Engine.Snap();
        if (song == null || own == null || now.Source != Engine.Id) return false;
        bool any = false;
        foreach (Peer peer in Devices.Visible())
        {
            Peer p = peer;
            items.Children.Add(Item("Перенести трек на " + p.Title, () => MoveToDevice(p), true));
            any = true;
        }
        return any;
    }

    void MoveToDevice(Peer p)
    {
        Song song = Engine.Current;
        Snapshot own = Engine.Snap();
        if (song == null || own == null) { Toast("Здесь ничего не играет", false); return; }
        double at = Math.Max(0, own.Progress);
        SendSong(p, song, at, () =>
        {
            PauseOwn();
            Choose(Devices.Prefix + p.Id);
            Toast("Играет на " + p.Title, true);
        });
    }

    // ---------- включить музыку на выбранном устройстве ----------
    Peer ChosenPeer()
    {
        string id = DeviceId;
        return id != null ? Devices.Find(id) : null;
    }

    /* свой или скачанный файл устройство заберёт отсюда по билету, трек Яндекса включит само по ссылке */
    Dictionary<string, object> SongRequest(Peer p, Song s, double at)
    {
        Dictionary<string, object> c;
        if (LanFile(s) != null)
        {
            if (lan == null) { Toast("Включите управление по сети для передачи файлов", false); return null; }
            Share(s);
            c = LanClient.Command("open", at, LanId(s));
            c["port"] = lan.Port; c["ticket"] = LanServer.Ticket();
        }
        else if (!s.Local && MusicLink.TrackId(s.Id))
            c = LanClient.Command("link", at, Ym.TrackPath(s));
        else { Toast("Этот трек на другое устройство не передать", false); return null; }
        c["title"] = Cut(s.Title, 160); c["artist"] = Cut(s.Artist, 160); c["duration"] = s.Duration;
        return c;
    }

    void SendSong(Peer p, Song s, double at, Action done = null)
    {
        var c = SongRequest(p, s, at);
        if (c == null) return;
        string refused = (string)c["cmd"] == "link" ? "На " + p.Title + " не вошли в Яндекс" : p.Title + " не смогло включить трек";
        Toast("Включаю на " + p.Title + "…", true);
        RunOnDevice(p, Devices.Code(p.Id) ?? "", c, refused, done);
    }

    // волна или свой плейлист Яндекса (list: номер, «3» — «Мне нравится»)
    void SendYandex(string cmd, string id)
    {
        Peer p = ChosenPeer();
        if (p == null) { Toast("Устройство не выбрано", false); return; }
        string code = Devices.Code(p.Id) ?? "";
        Toast("Включаю на " + p.Title + "…", true);
        RunOnDevice(p, code, LanClient.Command(cmd, 0, id), "На " + p.Title + " не вошли в Яндекс", null);
    }

    void RunOnDevice(Peer p, string code, Dictionary<string, object> c, string refused, Action done)
    {
        Task.Run(() =>
        {
            string error = Devices.Send(p, code, c, refused);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (error == Devices.NeedCode) { AskCode(p, () => RunOnDevice(p, Devices.Code(p.Id) ?? "", c, refused, done)); return; }
                if (error != null) { Toast(error, false); return; }
                if (done != null) done();
            }));
        });
    }

    static string Cut(string s, int n) { s = s ?? ""; return s.Length > n ? s.Substring(0, n) : s; }

    // ---------- список на устройстве ----------
    /* Протокол передаёт устройству один трек. Чтобы «вперёд», «назад» и конец трека шли по плейлисту, список
       помнит этот плеер: пока на устройстве играет трек из него, следующий включаем отсюда сами */
    List<Song> deviceQueue;
    int deviceAt;
    string deviceQueueFor = "", deviceEnded = "";
    double deviceLast;        // где трек был при прошлом взгляде: доиграв, устройство может вернуть позицию в начало

    void PlayListOnDevice(List<Song> list, int index, Song first = null)
    {
        Peer p = ChosenPeer();
        if (p == null) { Choose(Sources.Auto); return; }
        if (first != null && first.Local && !first.Available) { Toast("Файл не найден: " + System.IO.Path.GetFileName(first.Location), false); return; }
        List<Song> queue = new List<Song>();
        foreach (Song s in list) if (CanSend(s)) queue.Add(s);
        Song start = first ?? (index >= 0 && index < list.Count ? list[index] : null);
        if (start == null || !CanSend(start)) { if (start != null) SendSong(p, start, 0); return; }
        if (!queue.Contains(start)) queue.Insert(0, start);
        if (Devices.QueueFor(p.Id) != null && queue.Count > 1 && queue.Count <= 50)
        {
            var batch = LanClient.Command("openList", queue.IndexOf(start));
            var entries = new List<object>();
            foreach (Song entry in queue)
            {
                var item = SongRequest(p, entry, 0);
                if (item == null) return;
                entries.Add(item);
            }
            batch["items"] = entries;
            deviceQueue = null;
            RunOnDevice(p, Devices.Code(p.Id) ?? "", batch, "Устройство не приняло очередь", null);
            return;
        }
        // Старые клиенты и длинные списки переключаем по одному, как в версии 2.17.1.
        deviceQueue = queue; deviceAt = queue.IndexOf(start); deviceQueueFor = p.Id; deviceEnded = "";
        SendSong(p, start, 0);
    }

    static bool CanSend(Song s) { return s.Available && (LanFile(s) != null || (!s.Local && MusicLink.TrackId(s.Id))); }

    // на устройстве сейчас трек из нашего списка — тот, что включили отсюда последним
    bool DeviceOnQueue(Snapshot s)
    {
        if (deviceQueue == null || deviceQueueFor != DeviceId || deviceAt < 0 || deviceAt >= deviceQueue.Count || !s.HasTrack) return false;
        return Same(s.Title, deviceQueue[deviceAt].Title);
    }

    static bool Same(string a, string b) { return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.CurrentCultureIgnoreCase); }

    // true — переключили по своему списку; false — пусть устройство переключит само
    bool StepOnDevice(int step)
    {
        if (!ToDevice || !DeviceOnQueue(now)) return false;
        /* назад в начале трека — к предыдущему, дальше трёх секунд — в начало этого, как в самом плеере */
        if (step < 0 && now.Progress > 3) { Send("seek", 0); return true; }
        return Jump(deviceAt + step, false);
    }

    /* по кругу: вперемешку и повтор у устройства свои и отсюда скрыты, поэтому список идёт по порядку.
       Сам по себе после последнего трека он останавливается, кнопкой — начинается заново */
    bool Jump(int next, bool auto)
    {
        if (next >= deviceQueue.Count) { if (auto) return true; next = 0; }
        if (next < 0) next = deviceQueue.Count - 1;
        Peer p = ChosenPeer();
        if (p == null) return false;
        deviceAt = next; deviceEnded = "";
        SendSong(p, deviceQueue[next], 0);
        return true;
    }

    // трек из списка доиграл на устройстве — включаем там следующий
    void FollowDeviceQueue(Snapshot s)
    {
        if (!ToDevice || !DeviceOnQueue(s) || s.Duration <= 0) return;
        if (s.Playing) { deviceLast = s.Progress; return; }
        bool ended = s.Progress >= s.Duration - 1.5 || (deviceLast >= s.Duration - 4 && s.Progress < 1.5);
        if (!ended) return;
        string key = deviceAt + "|" + s.Title;
        if (deviceEnded == key) return;   // уже переключаем
        deviceEnded = key;
        deviceLast = 0;
        Jump(deviceAt + 1, true);
    }

    // песню из списка — на устройство; true — забрали себе
    bool PlayOnDevice(Song s)
    {
        if (!ToDevice) return false;
        Peer p = ChosenPeer();
        if (p == null) { Choose(Sources.Auto); return false; }
        if (s.Local && !s.Available) { Toast("Файл не найден: " + System.IO.Path.GetFileName(s.Location), false); return true; }
        SendSong(p, s, 0);
        return true;
    }

    // разделы Яндекса: волна, «Мне нравится», свои плейлисты
    bool YandexOnDevice(string kind)
    {
        if (!ToDevice) return false;
        if (kind == "wave") SendYandex("wave", Quick.PersonalWave);
        else if (Regex.IsMatch(kind, @"\A[0-9]{1,12}\z")) SendYandex("list", kind);
        else Toast("Этот раздел на другом устройстве не включить — выберите трек", false);
        return true;
    }

    // ---------- код устройства: поле прямо в окне, без отдельных окон ----------
    UIElement PairBox()
    {
        pairTitle = Ui.Label("", 14, Ui.White, FontWeights.SemiBold, Ui.Text);
        pairNote = Ui.Label("Код — на том устройстве: «Видимость в сети» или «Управление по сети»", 12, Ui.Dim, FontWeights.Normal, Ui.Text);
        pairNote.TextWrapping = TextWrapping.Wrap;
        pairNote.Margin = new Thickness(0, 4, 0, 10);
        pairCode = new TextBox
        {
            MaxLength = 6, Width = 132, FontSize = 20, FontFamily = Ui.Text, Foreground = Ui.White, CaretBrush = Ui.White,
            Background = Ui.Brush(0x1F, 255, 255, 255), BorderBrush = Ui.Brush(0x40, 255, 255, 255), BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4, 10, 5), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(pairCode, FontNumeralAlignment.Tabular);
        InputMethod.SetIsInputMethodEnabled(pairCode, false);
        pairCode.PreviewTextInput += (s, e) => e.Handled = !Regex.IsMatch(e.Text, @"\A[0-9]+\z");
        DataObject.AddPastingHandler(pairCode, (s, e) =>
        {
            string t = e.DataObject.GetDataPresent(DataFormats.UnicodeText) ? e.DataObject.GetData(DataFormats.UnicodeText) as string : null;
            if (t == null || !Regex.IsMatch(t.Trim(), @"\A[0-9]{1,6}\z")) e.CancelCommand();
        });
        pairCode.TextChanged += (s, e) => { if (pairCode.Text.Length == 6 && !pairBusy) TryCode(); };
        StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(pairCode);
        Border go = Pill("Подключить", "", true, TryCode);
        go.Margin = new Thickness(10, 0, 0, 0);
        go.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(go);
        IconButton close = new IconButton("", 30, 11, false);
        close.Margin = new Thickness(6, 0, 0, 0);
        close.VerticalAlignment = VerticalAlignment.Center;
        close.Click += ClosePairing;
        Ui.Tip(close, "Отмена");
        row.Children.Add(close);
        StackPanel p = new StackPanel { Width = 330 };
        p.Children.Add(pairTitle); p.Children.Add(pairNote); p.Children.Add(row);
        pairBox = new Border
        {
            Child = p, Background = Ui.Brush(0xF2, 0x16, 0x18, 0x1E), BorderBrush = Ui.Brush(0x2E, 255, 255, 255), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Padding = new Thickness(18, 14, 14, 16),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 18, 18),
            Visibility = Visibility.Collapsed, Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 3, Opacity = 0.55 }
        };
        pairBox.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; ClosePairing(); }
            else if (e.Key == Key.Enter) { e.Handled = true; TryCode(); }
        };
        return pairBox;
    }

    // клавиши окна не трогают поле кода
    bool PairingHasFocus { get { return pairBox != null && pairBox.IsVisible && pairBox.IsKeyboardFocusWithin; } }

    void AskCode(Peer p, Action then)
    {
        pairPeer = p; pairThen = then; pairBusy = false;
        pairTitle.Text = "Код устройства «" + p.Title + "»";
        pairNote.Text = "Это устройство просит код: 6 цифр — " + (p.Kind == "phone" ? "в приложении на телефоне, «Устройства» → «Видимость в сети»" : "в плеере на том компьютере, настройки → «Управление по сети»");
        pairNote.Foreground = Ui.Dim;
        pairCode.Text = "";
        pairCode.IsEnabled = true;
        pairBox.Visibility = Visibility.Visible;
        Ui.Fade(pairBox, 1, 140);
        Dispatcher.BeginInvoke(new Action(() => { pairCode.Focus(); Keyboard.Focus(pairCode); }), System.Windows.Threading.DispatcherPriority.Input);
    }

    void ClosePairing()
    {
        pairPeer = null; pairThen = null;
        pairBox.Visibility = Visibility.Collapsed;
    }

    void TryCode()
    {
        Peer p = pairPeer;
        string code = pairCode.Text.Trim();
        if (p == null || pairBusy) return;
        if (!Regex.IsMatch(code, @"\A[0-9]{6}\z")) { PairProblem("Нужно 6 цифр"); return; }
        pairBusy = true;
        pairCode.IsEnabled = false;
        pairNote.Text = "Проверяю…";
        pairNote.Foreground = Ui.Dim;
        Task.Run(() =>
        {
            string error = null;
            try { LanClient.State(p, code); }
            catch (WrongCode) { error = "Неверный код"; }
            catch (Exception e) { error = e.Message.StartsWith("Слишком") ? e.Message : "Нет связи с " + p.Title; }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (pairPeer != p) return;
                pairBusy = false;
                pairCode.IsEnabled = true;
                if (error != null) { PairProblem(error); return; }
                Devices.Remember(p, code);
                Action then = pairThen;
                ClosePairing();
                if (then != null) then();
            }));
        });
    }

    void PairProblem(string text)
    {
        pairNote.Text = text;
        pairNote.Foreground = Ui.Love;
        pairCode.SelectAll();
        pairCode.Focus();
    }
}
