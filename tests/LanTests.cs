using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;

// Окно не показываем, настройки пользователя не читаем, тестовый звук отключён.
sealed partial class PlayerWindow
{
    internal PlayerWindow(bool testOnly) { }
    internal static string TestShare(string path)
    {
        var song = new Song { Location = path };
        Share(song);
        return LanId(song);
    }
    internal static int CountTracks(Peer client)
    {
        return ReadTracks(client, "", System.Threading.CancellationToken.None).Count;
    }
}

static partial class Engine
{
    internal static bool TestOverlap(string file)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        Library.Preload = true;
        Library.Crossfade = 2;
        Init(dispatcher);
        var first = new Song { Location = file, Title = "A" };
        var second = new Song { Location = file, Title = "B" };
        bool overlap = false;
        DateTime deadline = DateTime.UtcNow.AddSeconds(9);
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        tick.Tick += (s, e) =>
        {
            if (tail != null && current == second && fraction > 0 && fraction < 1 && processed &&
                player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing)
                overlap = true;
            if ((overlap && tail == null) || DateTime.UtcNow > deadline) frame.Continue = false;
        };
        tick.Start();
        Play(new[] { first, second }, 0);
        Dispatcher.PushFrame(frame);
        tick.Stop();
        Stop();
        Release(player); player = null;
        return overlap;
    }
}

static class LanTests
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("OK " + name);
    }

    static void CheckBatch(Dispatcher ui, LanServer server, string path)
    {
        var client = new Peer { Host = "127.0.0.1", Port = server.Port };
        string id = PlayerWindow.TestShare(path);
        var first = new { cmd = "open", id = id, title = "A", port = server.Port, ticket = LanServer.Ticket() };
        var second = new { cmd = "open", id = id, title = "B", port = server.Port, ticket = LanServer.Ticket() };
        var cmd = new Dictionary<string, object> { { "cmd", "openList" }, { "items", new[] { first, second } } };
        Check(LanClient.Send(client, "", cmd), "batch without code");
        var state = LanClient.Get(client, "", "/state");
        Check((string)state["title"] == "A" && ((System.Collections.IList)state["queue"]).Count == 1, "playlist transfer");
        cmd["value"] = 1;
        Check(LanClient.Send(client, "", cmd) && LanClient.State(client, "").Title == "B", "playlist start index");
        cmd["value"] = 0;
        Check(LanClient.Send(client, "", cmd), "restart playlist");
        cmd["items"] = new object[] { first, new { cmd = "invalid" } };
        Check(!LanClient.Send(client, "", cmd), "reject invalid batch");
        Check(((System.Collections.IList)LanClient.Get(client, "", "/state")["queue"]).Count == 1, "invalid batch kept queue");
        ui.Invoke(new Action(Engine.Stop));
    }

    static void CheckAudio(Dispatcher ui, LanServer server)
    {
        Check(Math.Abs(SoundProcessor.ParseGain("REPLAYGAIN_TRACK_GAIN=-6.00 dB").Value - 0.501187) < 0.00001, "ReplayGain Vorbis");
        Check(SoundProcessor.ParseGain("replaygain_track_gain\0+3 dB") > 1, "ReplayGain ID3");
        const int rate = 48000;
        var samples = new byte[rate * 4];
        double original = 0, after = 0;
        for (int i = 0; i < rate; i++)
        {
            short sample = (short)(10000 * Math.Sin(i * 2 * Math.PI * 910 / rate));
            original += sample * sample;
            BitConverter.GetBytes(sample).CopyTo(samples, i * 4);
        }
        Library.Bands = new[] { 0, 0, -12, 0, 0 };
        var processor = new SoundProcessor(rate, 2);
        processor.Process(samples, samples.Length);
        for (int i = 0; i < rate; i++)
        {
            short x = BitConverter.ToInt16(samples, i * 4);
            after += x * x;
            if (BitConverter.ToInt16(samples, i * 4 + 2) != 0) throw new Exception("stereo crosstalk");
        }
        Check(after < original / 8, "910 Hz cut and stereo isolation");
        Check(Math.Abs(Math.Pow(Engine.FadeGain(0.33), 2) + Math.Pow(Engine.FadeGain(0.67), 2) - 1) < 1e-8, "constant-power fade");
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            using (var file = new BinaryWriter(File.Create(path)))
            {
                file.Write(0x46464952); file.Write(samples.Length + 36); file.Write(0x45564157);
                file.Write(0x20746d66); file.Write(16); file.Write((short)1); file.Write((short)2);
                file.Write(rate); file.Write(rate * 4); file.Write((short)4); file.Write((short)16);
                file.Write(0x61746164); file.Write(samples.Length); file.Write(samples);
            }
            using (var source = ProcessedAudio.Open(path))
            using (var output = new Windows.Media.Playback.MediaPlayer())
            using (var done = new System.Threading.ManualResetEvent(false))
            {
                bool ended = false;
                output.IsMuted = true;
                output.CommandManager.IsEnabled = false;
                output.MediaEnded += (sender, args) => { ended = true; done.Set(); };
                output.MediaFailed += (sender, args) => { Console.WriteLine(args.ErrorMessage); done.Set(); };
                output.Source = source;
                output.Play();
                Check(done.WaitOne(8000) && ended, "muted PCM playback");
            }
            Check((bool)ui.Invoke(new Func<bool>(() => Engine.TestOverlap(path))), "two live decoders in crossfade");
            CheckBatch(ui, server, path);
        }
        finally { Library.Bands = new int[5]; if (File.Exists(path)) File.Delete(path); }
    }

    [STAThread]
    public static int Main()
    {
        try
        {
            EmbeddedWebRuntime.Register();
            int fade = 0;
            var slider = (SeekBar)PlayerWindow.SoundSlider("Fade", 0, 0, 12, n => n.ToString(), n => fade = n).Children[1];
            slider.WheelDelta(60);
            Check(fade == 0, "partial wheel");
            slider.WheelDelta(60);
            Check(fade == 1, "one second");
            slider.WheelDelta(2400);
            Check(fade == 12, "upper limit");
            slider.WheelDelta(-240);
            Check(fade == 10, "multiple steps");
            slider.WheelDelta(-2400);
            Check(fade == 0, "lower limit");
            Check(SeekBar.Direction(System.Windows.Input.Key.Left) == -1 && SeekBar.Direction(System.Windows.Input.Key.Down) == -1 &&
                SeekBar.Direction(System.Windows.Input.Key.Right) == 1 && SeekBar.Direction(System.Windows.Input.Key.Up) == 1, "arrow keys");
            var host = new PlayerWindow(true);
            var dispatcher = Dispatcher.CurrentDispatcher;
            var server = new LanServer(host, "test", "PC");
            string file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, "audio");
                Library.YmHere = false;
                for (int i = 0; i < 10001; i++) Library.Published.Add(new Song { Location = file + i });
                server.Start(true);
                var frame = new DispatcherFrame();
                var task = Task.Run(() =>
                {
                    CheckAudio(dispatcher, server);
                    dispatcher.Invoke(new Action(() => Engine.Enqueue(new Song { Location = "example", Title = "First" })));
                    var client = new Peer { Host = "127.0.0.1", Port = server.Port };
                    Check(LanClient.Get(client, "", "/state").ContainsKey("cover"), "state.cover");
                    var second = new Peer { Host = "127.0.0.1", Port = server.Port };
                    var q = (System.Collections.IList)LanClient.Get(second, "", "/state")["queue"];
                    Check(q.Count == 1, "queue visible");
                    var remove = new Dictionary<string, object> { { "cmd", "queueRemove" },
                        { "id", ((Dictionary<string, object>)q[0])["id"] } };
                    Check(LanClient.Send(client, "", remove), "remove without code");
                    Check(((System.Collections.IList)LanClient.Get(second, "", "/state")["queue"]).Count == 0, "queue sync");
                    Check(!LanClient.Send(second, "", remove), "stale queue token");
                    foreach (string cmd in new[] { "link", "wave", "list" })
                        Check(!LanClient.Send(client, "", new Dictionary<string, object> { { "cmd", cmd }, { "id", "3" } }), "disabled " + cmd);
                    var page = LanClient.Get(client, "", "/library?offset=10000");
                    Check((int)page["total"] == 10001 && !page.ContainsKey("next") && ((System.Collections.IList)page["tracks"]).Count == 1, "last page");
                    Check((int)LanClient.Get(client, "", "/library?offset=0")["next"] == 500, "first page");
                    Check(PlayerWindow.CountTracks(client) == 10001, "all pages");
                    string id = PlayerWindow.TestShare(file);
                    using (var http = new System.Net.WebClient { Proxy = null })
                    {
                        string url = "http://127.0.0.1:" + server.Port + "/stream/" + id;
                        Check(http.DownloadData(url).Length == 5, "stream without code or ticket");
                        http.Headers["Origin"] = "https://example.org";
                        try { http.DownloadData(url); throw new Exception("browser accepted"); }
                        catch (System.Net.WebException ex)
                        {
                            using (var r = (System.Net.HttpWebResponse)ex.Response)
                                Check((int)r.StatusCode == 403, "browser blocked");
                        }
                    }
                });
                task.ContinueWith(t => frame.Continue = false);
                Dispatcher.PushFrame(frame);
                task.GetAwaiter().GetResult();
                return 0;
            }
            finally { server.Stop(); File.Delete(file); }
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
