using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

sealed partial class PlayerWindow
{
    Border peerPrompt;
    List<Song> peerQueueSongs = new List<Song>();
    string lastPeer;
    void RefreshSharedQueue()
    {
        var queue = Devices.QueueFor(DeviceId);
        if (queue != null && queue.Count > 0) deviceQueue = null;
        if (queue == null && lastPeer == DeviceId && peerQueueSongs.Count == 0) return;
        if (queue == null) queue = new List<Song>();
        bool same = lastPeer == DeviceId && queue.Count == peerQueueSongs.Count;
        for (int i = 0; same && i < queue.Count; i++)
            same = queue[i].QueueToken == peerQueueSongs[i].QueueToken && queue[i].Title == peerQueueSongs[i].Title;
        if (same) return;
        if (lastPeer != DeviceId) HidePeerPanel();
        lastPeer = DeviceId;
        peerQueueSongs = queue;
        BuildSide();
        if (view == "queue") { songs = QueueSongs(); KeepPlace(Rows); FillActions(); }
    }

    void SendPeer(string kind, string id = "", double value = 0, Song song = null)
    {
        Peer peer = ChosenPeer();
        if (peer == null) return;
        var cmd = song == null ? LanClient.Command(kind, value, id) : SongRequest(peer, song, value);
        if (cmd == null) return;
        if (song != null) cmd["cmd"] = (string)cmd["cmd"] == "link" ? "queueLink" : "queueOpen";
        RunOnDevice(peer, Devices.Code(peer.Id) ?? "", cmd, "Устройство не приняло команду", () =>
        {
            if (song != null) Toast("Добавлено в очередь на " + peer.Title, true);
        });
    }

    sealed class PeerTrack
    {
        public string Id, Label;
        public override string ToString() { return Label; }
    }

    static List<PeerTrack> ReadTracks(Peer peer, string code, CancellationToken token)
    {
        var result = new List<PeerTrack>();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var page = LanClient.Get(peer, code, "/library?offset=" + result.Count);
            var rows = page["tracks"] as System.Collections.IList;
            if (rows == null || rows.Count + result.Count > 100000) throw new System.IO.IOException();
            foreach (Dictionary<string, object> row in rows)
                result.Add(new PeerTrack { Id = Text(row, "id"), Label = Text(row, "artist") + " — " + Text(row, "title") });
            if (!page.ContainsKey("next")) return result;
            if (rows.Count == 0 || Number(page, "next") != result.Count) throw new System.IO.IOException();
        }
    }

    CancellationTokenSource browsing;
    async void BrowsePeer()
    {
        HidePeerPanel();
        var peer = ChosenPeer();
        if (peer == null) return;
        string code = Devices.Code(peer.Id) ?? "";
        var panel = new DockPanel();
        var close = Pill("Закрыть", "", false, HidePeerPanel);
        DockPanel.SetDock(close, Dock.Bottom);
        panel.Children.Add(close);
        var title = Ui.Label(peer.Name + " · загружаю музыку…", 15, Ui.White, FontWeights.Bold, Ui.Text);
        DockPanel.SetDock(title, Dock.Top);
        panel.Children.Add(title);
        var searchBox = new TextBox { Height = 36, Margin = new Thickness(0, 10, 0, 10), ToolTip = "Поиск по названию или исполнителю" };
        DockPanel.SetDock(searchBox, Dock.Top);
        panel.Children.Add(searchBox);
        var list = new ListBox { Foreground = Ui.White, Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 0, 10) };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingStackPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        panel.Children.Add(list);
        peerPrompt = new Border { Child = panel, Padding = new Thickness(20), MaxWidth = 640,
            Margin = new Thickness(24), Background = System.Windows.Media.Brushes.Black, CornerRadius = new CornerRadius(14) };
        Grid.SetRow(peerPrompt, 1);
        rootGrid.Children.Add(peerPrompt);
        Action playTrack = () =>
        {
            var track = list.SelectedItem as PeerTrack;
            if (track != null && DeviceId == peer.Id) SendPeer("playId", track.Id);
        };
        list.MouseDoubleClick += (s, e) => playTrack();
        peerPrompt.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Escape) { HidePeerPanel(); e.Handled = true; }
            if (e.Key == Key.Enter) { playTrack(); e.Handled = true; }
        };
        browsing = new CancellationTokenSource();
        var token = browsing.Token;
        try
        {
            var tracks = await Task.Run(() => ReadTracks(peer, code, token));
            if (token.IsCancellationRequested) return;
            title.Text = peer.Name + " · " + tracks.Count + " · двойной щелчок для запуска";
            Action filter = () =>
            {
                string query = searchBox.Text.Trim();
                list.ItemsSource = query == "" ? tracks :
                    tracks.FindAll(t => t.Label.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
                if (list.Items.Count > 0) list.SelectedIndex = 0;
            };
            searchBox.TextChanged += (s, e) => filter();
            filter();
        }
        catch (Exception)
        {
            if (token.IsCancellationRequested) return;
            HidePeerPanel();
            Toast("Не удалось прочитать музыку на " + peer.Name, false);
        }
    }

    void HidePeerPanel()
    {
        if (browsing != null) { browsing.Cancel(); browsing.Dispose(); browsing = null; }
        if (peerPrompt != null) rootGrid.Children.Remove(peerPrompt);
        peerPrompt = null;
    }

}
