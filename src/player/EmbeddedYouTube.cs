using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

sealed class EmbeddedYouTube : IDisposable
{
    static Task<CoreWebView2Environment> environmentTask;
    // Локальный URL для идентификатора ResonanceMini.app из манифеста Windows.
    const string Page = "https://resonancemini.app/embedded-player.html";
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 256 * 1024 };
    readonly Action<string> status;
    readonly Action playing;
    readonly byte[] html = EmbeddedWebRuntime.Resource("player.html");
    List<YouTubeTrack> queue = new List<YouTubeTrack>();
    int queueIndex;
    string publicPlaylist = "";
    Dictionary<string, object> pending;
    string key = "";
    readonly TaskCompletionSource<bool> loaded = new TaskCompletionSource<bool>();
    readonly Mixer.SessionGain audioGain = new Mixer.SessionGain();
    const double embedQuietVolume = 0.05;
    double? quietVolume;
    bool quietApplied;
    DateTime nextGainCheck;
    bool visible, ready, wasPlaying, disposed;
    volatile Snapshot current;
    public Snapshot Current { get { return current; } }
    public bool Failed { get; private set; }

    public WebView2CompositionControl View { get; private set; }

    public EmbeddedYouTube(Action<string> status, Action playing)
    {
        this.status = status;
        this.playing = playing;
        View = new WebView2CompositionControl { MinWidth = 200, MinHeight = 200, DefaultBackgroundColor = System.Drawing.Color.FromArgb(17, 17, 17) };
    }

    public async Task Initialize()
    {
        EmbeddedWebRuntime.ConfigureLoader();
        if (environmentTask == null || environmentTask.IsFaulted || environmentTask.IsCanceled)
        {
            // Профиль встроенного плеера отделён от прежнего окна входа.
            string dataFolder = Path.Combine(Library.Home ?? Station.Dir, "youtube-embed-webview");
            environmentTask = CoreWebView2Environment.CreateAsync(null, dataFolder);
        }
        var environment = await environmentTask;
        if (disposed) return;
        await View.EnsureCoreWebView2Async(environment);
        if (disposed) return;
        var core = View.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NewWindowRequested += (s, e) => { e.Handled = true; };
        core.NavigationStarting += (s, e) => { if (!string.Equals(e.Uri, Page, StringComparison.Ordinal)) e.Cancel = true; };
        core.AddWebResourceRequestedFilter(Page, CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += (s, e) =>
        {
            if (e.Request.Uri == Page)
                e.Response = environment.CreateWebResourceResponse(new MemoryStream(html), 200, "OK",
                    "Content-Type: text/html; charset=utf-8\r\nReferrer-Policy: strict-origin-when-cross-origin");
        };
        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += (s, e) =>
        {
            ready = false;
            Failed = true;
            current = null;
            loaded.TrySetResult(false);
            status("Встроенный проигрыватель отключился. Откройте трек ещё раз.");
        };
        core.Navigate(Page);
        if (await Task.WhenAny(loaded.Task, Task.Delay(15000)) != loaded.Task && !disposed)
        {
            Failed = true;
            status("YouTube долго загружает встроенный проигрыватель. Откройте трек ещё раз.");
        }
    }

    public void Load(IList<YouTubeTrack> tracks, int index, string playlist)
    {
        queue = new List<YouTubeTrack>();
        foreach (YouTubeTrack track in tracks)
            if (YouTubeMusic.IsVideoId(track.Id)) queue.Add(track);
        queueIndex = Math.Max(0, Math.Min(index, queue.Count - 1));
        publicPlaylist = playlist;
        LoadCurrent();
    }

    void LoadCurrent()
    {
        key = Guid.NewGuid().ToString("N");
        current = null;
        wasPlaying = false;
        pending = new Dictionary<string, object>
        {
            { "action", "load" }, { "key", key }, { "id", queue.Count > 0 ? queue[queueIndex].Id : "" },
            { "list", publicPlaylist }
        };
        if (ready) Send(pending);
    }

    void Step(int delta)
    {
        int next = queueIndex + delta;
        if (next < 0 || next >= queue.Count) return;
        queueIndex = next;
        LoadCurrent();
    }

    public void SetVisible(bool value)
    {
        if (visible == value) return;
        visible = value;
        if (ready) PublishVisibility();
    }

    void PublishVisibility()
    {
        Send(new Dictionary<string, object> { { "action", "visibility" }, { "visible", visible } });
    }

    public void Command(string action, double value)
    {
        if (!ready) return;
        if (queue.Count > 0 && action == "next") Step(1);
        else if (queue.Count > 0 && action == "prev") Step(-1);
        else if (action == "volume") SetVolume(value);
        else Send(new Dictionary<string, object> { { "action", action }, { "value", value } });
    }

    void SetVolume(double value)
    {
        quietVolume = value > 0 && value < embedQuietVolume ? (double?)value : null;
        quietApplied = quietVolume.HasValue && ApplyAudioGain(quietVolume.Value / embedQuietVolume);
        nextGainCheck = DateTime.UtcNow.AddMilliseconds(500);
        if (!quietVolume.HasValue) ApplyAudioGain(1);
        SetEmbedVolume(quietVolume.HasValue ? embedQuietVolume : Math.Round(value, 2));
    }

    void SetEmbedVolume(double value)
    {
        Send(new Dictionary<string, object> { { "action", "volume" }, { "value", value } });
    }

    bool ApplyAudioGain(double multiplier)
    {
        var core = View.CoreWebView2;
        if (core == null) return false;
        try
        {
            var pids = new HashSet<uint> { core.BrowserProcessId };
            foreach (var process in core.Environment.GetProcessInfos()) pids.Add((uint)process.ProcessId);
            return audioGain.Set(pids, multiplier);
        }
        catch (InvalidOperationException) { return false; }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    void Send(Dictionary<string, object> message)
    {
        if (disposed || View.CoreWebView2 == null) return;
        try { View.CoreWebView2.PostWebMessageAsJson(json.Serialize(message)); }
        catch (InvalidOperationException) { }
    }

    void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (disposed || e.Source != Page) return;
        Dictionary<string, object> data;
        try { data = json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson); }
        catch (Exception ex) { Station.Log("YouTube: проигрыватель — " + ex.GetType().Name); return; }
        if (data == null) return;

        switch (Value(data, "type") as string)
        {
            case "ready":
                Failed = false;
                ready = true;
                status("");
                PublishVisibility();
                if (pending != null) Send(pending);
                loaded.TrySetResult(true);
                break;
            case "state":
                if (Equals(Value(data, "key"), key)) UpdateState(data);
                break;
            case "autoplayBlocked":
                status("Нажмите Play на видео, чтобы начать воспроизведение.");
                break;
            case "error":
                int code = (int)Number(data, "code");
                if (code == 101 || code == 150 || code == 100)
                    status("YouTube ограничивает воспроизведение этого трека во встроенном плеере.");
                else if (code == 153)
                    status("YouTube отклонил встроенный проигрыватель (код 153).");
                else status("YouTube не смог воспроизвести трек (код " + code + ").");
                break;
        }
    }

    void UpdateState(Dictionary<string, object> data)
    {
        string id = Value(data, "id") as string ?? "";
        if (!YouTubeMusic.IsVideoId(id)) return;
        string title = Value(data, "title") as string ?? "", artist = Value(data, "artist") as string ?? "";
        string cover = YouTubeMusic.VideoCover(id);
        if (queue.Count > 0)
        {
            YouTubeTrack track = queue[queueIndex];
            if (id != track.Id) return;
            if (track.Title.Length > 0 && track.Title != id) title = track.Title;
            if (track.Artist.Length > 0) artist = track.Artist;
            if (YouTubeMusic.CoverUrl(track.Cover)) cover = track.Cover;
        }
        bool active = Flag(data, "playing");
        if (quietVolume.HasValue && active && DateTime.UtcNow >= nextGainCheck)
        {
            nextGainCheck = DateTime.UtcNow.AddSeconds(1);
            quietApplied = ApplyAudioGain(quietVolume.Value / embedQuietVolume);
        }
        current = new Snapshot
        {
            Source = YouTubeMusic.Source, Name = YouTubeMusic.Name, Phase = "connected", Id = YouTubeMusic.Source + ":" + id,
            Title = title.Length > 0 ? title : id, Artist = artist.Length > 0 ? artist : YouTubeMusic.Name, HasTrack = true, Playing = active,
            Cover = cover,
            HasNext = queue.Count == 0 ? Flag(data, "next") : queueIndex + 1 < queue.Count,
            HasPrev = queue.Count == 0 ? Flag(data, "prev") : queueIndex > 0,
            Duration = Number(data, "duration"), Progress = Number(data, "position"),
            Volume = quietApplied && quietVolume.HasValue ? quietVolume.Value : Number(data, "volume")
        };
        if (active && !wasPlaying) { status(""); playing(); }
        wasPlaying = active;
        if (visible && Flag(data, "ended") && queueIndex + 1 < queue.Count) Step(1);
    }

    static object Value(Dictionary<string, object> data, string key)
    {
        object value;
        return data.TryGetValue(key, out value) ? value : null;
    }

    static bool Flag(Dictionary<string, object> data, string key) { return Equals(Value(data, key), true); }

    static double Number(Dictionary<string, object> data, string key)
    {
        double n;
        return double.TryParse(Convert.ToString(Value(data, key), CultureInfo.InvariantCulture), NumberStyles.Float,
            CultureInfo.InvariantCulture, out n) && !double.IsInfinity(n) && !double.IsNaN(n) ? n : 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (quietVolume.HasValue) ApplyAudioGain(1);
        View.Dispose();
    }
}
