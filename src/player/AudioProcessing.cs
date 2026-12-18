using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using Windows.Storage.Streams;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using NAudio.Dsp;
using NAudio.Wave;
using Windows.Media.Core;
using Windows.Devices.Enumeration;
using System.Collections.Generic;
using Windows.Media.MediaProperties;

// 16-битный PCM. У каждого канала своя история фильтров, у стереопары общий регулятор уровня.
sealed class SoundProcessor
{
    static readonly int[] hz = { 60, 230, 910, 3600, 12000 };
    readonly int channels, rate;
    readonly double? replay;

    internal static double? ParseGain(string header)
    {
        var match = Regex.Match(header, @"REPLAYGAIN_TRACK_GAIN[\x00=\s\uFEFF\u00FF\u00FE]{1,8}([-+]?\d{1,2}(?:\.\d{1,6})?)\s*dB\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        double db;
        if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out db)) return null;
        return Math.Pow(10, Math.Max(-30, Math.Min(12, db)) / 20);
    }

    internal static double? ReadGain(string path)
    {
        if (!Path.IsPathRooted(path)) return null;
        try
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var bytes = new byte[(int)Math.Min(file.Length, 262144)];
                int count = file.Read(bytes, 0, bytes.Length);
                var header = Encoding.GetEncoding(28591).GetString(bytes, 0, count);
                if (!header.StartsWith("ID3") && !header.StartsWith("fLaC") && !header.StartsWith("OggS")) return null;
                var gain = ParseGain(header);
                if (gain != null || !header.StartsWith("ID3")) return gain;
                // В TXXX текст бывает в UTF-16 с BOM перед значением.
                return ParseGain(Encoding.Unicode.GetString(bytes, 0, count)) ??
                    ParseGain(Encoding.Unicode.GetString(bytes, 1, count - 1));
            }
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
    readonly BiQuadFilter[,] filters;
    int[] previous;
    double gain = 1, trim = 1;

    public SoundProcessor(int sampleRate, int count, double? replayGain = null)
    {
        replay = replayGain;
        channels = count; rate = sampleRate;
        filters = new BiQuadFilter[channels, hz.Length];
    }

    public void Process(byte[] data, int length)
    {
        int[] bands = Library.Bands;
        if (previous != bands)
        {
            int boost = 0;
            for (int i = 0; i < hz.Length; i++)
            {
                boost = Math.Max(boost, bands[i]);
                for (int ch = 0; ch < channels; ch++)
                    filters[ch, i] = bands[i] == 0 || hz[i] >= rate / 2 ? null :
                        BiQuadFilter.PeakingEQ(rate, hz[i], 0.85f, bands[i]);
            }
            trim = Math.Pow(10, -boost / 20.0);
            previous = bands;
        }
        // Мягкое выравнивание RMS с ограничением усиления тихих фрагментов.
        if (Library.Level && replay.HasValue) gain = replay.Value;
        else if (Library.Level && length > 0)
        {
            double sum = 0;
            for (int i = 0; i < length; i += 2)
            {
                double x = BitConverter.ToInt16(data, i) / 32768.0;
                sum += x * x;
            }
            double rms = Math.Sqrt(sum * 2 / length);
            if (rms > 0.003)
            {
                double target = Math.Max(0.35, Math.Min(1.8, 0.15 / rms));
                gain += (target - gain) * (1 - Math.Exp(-length / (2.0 * channels * rate * (target < gain ? 0.15 : 2))));
            }
        }
        else gain = 1;
        for (int i = 0; i < length; i += 2)
        {
            float x = BitConverter.ToInt16(data, i);
            int ch = (i / 2) % channels;
            for (int b = 0; b < hz.Length; b++)
                if (filters[ch, b] != null) x = filters[ch, b].Transform(x);
            double v = x * gain * trim / 32768;
            if (Math.Abs(v) > 0.92) v = Math.Sign(v) * (0.92 + 0.079 * Math.Tanh((Math.Abs(v) - 0.92) / 0.079));
            int sample = (int)Math.Round(v * 32768);
            data[i] = (byte)sample;
            data[i + 1] = (byte)(sample >> 8);
        }
    }
}

static class ProcessedAudio
{
    public static MediaSource Open(string path)
    {
        var reader = new MediaFoundationReader(path);
        try
        {
            var format = reader.WaveFormat;
            if (format.BitsPerSample != 16 || reader.Length <= 0) throw new InvalidDataException();
            int rate = format.SampleRate, count = format.Channels;
            double? replay = SoundProcessor.ReadGain(path);
            var dsp = new SoundProcessor(rate, count, replay);
            var pcm = AudioEncodingProperties.CreatePcm((uint)rate, (uint)count, 16);
            var stream = new MediaStreamSource(new AudioStreamDescriptor(pcm))
            {
                CanSeek = true, Duration = reader.TotalTime, BufferTime = TimeSpan.FromMilliseconds(150)
            };
            bool closed = false;
            stream.Starting += (source, args) =>
            {
                var request = args.Request;
                if (!request.StartPosition.HasValue) return;
                var deferral = request.GetDeferral();
                Task.Run(() =>
                {
                    try
                    {
                        lock (reader)
                        {
                            if (closed) return;
                            reader.CurrentTime = request.StartPosition.Value;
                            dsp = new SoundProcessor(rate, count, replay);
                            request.SetActualStartPosition(reader.CurrentTime);
                        }
                    }
                    catch (Exception) { if (!closed) source.NotifyError(MediaStreamSourceErrorStatus.Other); }
                    finally { deferral.Complete(); }
                });
            };
            stream.SampleRequested += (source, args) =>
            {
                var request = args.Request;
                var deferral = request.GetDeferral();
                Task.Run(() =>
                {
                    try
                    {
                        lock (reader)
                        {
                            if (closed) return;
                            var bytes = new byte[rate / 25 * format.BlockAlign];
                            long frame = reader.Position / format.BlockAlign;
                            int n = reader.Read(bytes, 0, bytes.Length);
                            if (n <= 0) { request.Sample = null; return; }
                            dsp.Process(bytes, n);
                            if (n != bytes.Length) Array.Resize(ref bytes, n);
                            IBuffer buffer;
                            using (var writer = new DataWriter()) { writer.WriteBytes(bytes); buffer = writer.DetachBuffer(); }
                            var sample = MediaStreamSample.CreateFromBuffer(buffer,
                                TimeSpan.FromTicks(frame * TimeSpan.TicksPerSecond / rate));
                            sample.Duration = TimeSpan.FromTicks((long)n * TimeSpan.TicksPerSecond / format.AverageBytesPerSecond);
                            request.Sample = sample;
                        }
                    }
                    catch (Exception) { if (!closed) source.NotifyError(MediaStreamSourceErrorStatus.Other); }
                    finally { deferral.Complete(); }
                });
            };
            stream.Closed += (source, args) => Task.Run(() => { lock (reader) { closed = true; reader.Dispose(); } });
            return MediaSource.CreateFromMediaStreamSource(stream);
        }
        catch { reader.Dispose(); throw; }
    }
}

static partial class Engine
{
    internal static DeviceInformation Output;
    internal static List<DeviceInformation> Outputs = new List<DeviceInformation>();
    static bool enumerating;

    public static async void UpdateOutputs()
    {
        if (enumerating) return;
        enumerating = true;
        try
        {
            var devices = await Task.Run(() =>
            {
                var list = new List<DeviceInformation>();
                foreach (var device in WinRt.Wait(DeviceInformation.FindAllAsync(DeviceClass.AudioRender)))
                    if (device.IsEnabled) list.Add(device);
                return list;
            });
            Outputs = devices;
            var chosen = devices.Find(device => device.Id == Library.OutputId);
            if ((chosen == null ? "" : chosen.Id) != (Output == null ? "" : Output.Id)) Route(chosen);
        }
        catch (Exception e) { Station.Log("Устройства вывода: " + e.Message); }
        finally { enumerating = false; }
    }

    static void SetRoute(Windows.Media.Playback.MediaPlayer target)
    {
        if (target == null) return;
        try { target.AudioDevice = Output; }
        catch (Exception ex) { Station.Log("Выход звука: " + ex.Message); }
    }

    public static void Route(DeviceInformation device)
    {
        Output = device;
        SetRoute(player); SetRoute(prepared); SetRoute(tail);
    }

    internal static string Quality = "";
    internal static async void ReadQuality(Song song)
    {
        Quality = "";
        if (song.Remote) return;
        var path = song.Local ? song.Location : Downloads.Find(song.Id);
        if (path == null) return;
        try
        {
            string quality = await Task.Run(() =>
            {
                using (var audio = new MediaFoundationReader(path))
                {
                    double duration = audio.TotalTime.TotalSeconds;
                    return Path.GetExtension(path).TrimStart('.').ToUpperInvariant() + " · " +
                        (audio.WaveFormat.SampleRate / 1000.0).ToString("0.#") + " кГц" +
                        (duration > 0 ? " · ≈" + Math.Round(new FileInfo(path).Length * 0.008 / duration) + " кбит/с" : "");
                }
            });
            if (current == song) Quality = quality;
        }
        catch (Exception) { }
    }
}

sealed partial class PlayerWindow
{
    void SaveSound()
    {
        Library.Save();
        Engine.SoundChanged();
    }

    StackPanel OutputSettings()
    {
        var items = new StackPanel();
        items.Children.Add(Check("Как в Windows", Engine.Output == null, () =>
        {
            Library.OutputId = ""; Engine.Route(null); Library.Save();
        }));
        foreach (var device in Engine.Outputs)
        {
            var chosen = device;
            items.Children.Add(Check(device.Name, device.Id == Library.OutputId, () =>
            {
                Library.OutputId = chosen.Id; Engine.Route(chosen); Library.Save();
            }));
        }
        return items;
    }

    internal static StackPanel SoundSlider(string title, int value, int min, int max, Func<int, string> format, Action<int> save)
    {
        var row = new StackPanel { Margin = new Thickness(26, 3, 16, 5), MinWidth = 212 };
        var head = new DockPanel();
        var label = Ui.Label(format(value), 13, Ui.White, FontWeights.Normal, Ui.Text);
        DockPanel.SetDock(label, Dock.Right);
        head.Children.Add(label);
        head.Children.Add(Ui.Label(title, 13, Ui.White, FontWeights.Normal, Ui.Text));
        var bar = new SeekBar();
        double range = max - min;
        bar.Set((value - min) / range);
        bar.Nudge = (f, step) => (Math.Round(f * range) + step) / range;
        Func<int> current = () => min + (int)Math.Round(bar.Frac * range);
        bar.Moved += () => label.Text = format(current());
        bar.Seek += f =>
        {
            int next = current();
            bar.Set((next - min) / range);
            label.Text = format(next);
            if (value == next) return;
            value = next;
            save(next);
        };
        row.Children.Add(head);
        row.Children.Add(bar);
        return row;
    }

    StackPanel SoundSettings()
    {
        var items = new StackPanel();
        Engine.UpdateOutputs();
        if (Engine.Quality.Length > 0) items.Children.Add(Note(Engine.Quality));
        items.Children.Add(CascadeMenu.Branch("Вывод", Engine.Output == null ? "Windows" : Engine.Output.Name, OutputSettings));
        items.Children.Add(CascadeMenu.Branch("Эквалайзер", "", EqualizerSettings));
        items.Children.Add(Check("Выравнивать громкость", Library.Level, () => { Library.Level = !Library.Level; SaveSound(); }));
        TextBlock preloadIcon = null;
        var preload = MenuRow(Library.Preload ? CheckGlyph : "", "Заранее загружать следующий трек", "", () =>
        {
            Library.Preload = !Library.Preload;
            if (!Library.Preload) Library.Crossfade = 0;
            SaveSound();
        }, true, null, icon => preloadIcon = icon);
        items.Children.Add(preload);
        items.Children.Add(SoundSlider("Crossfade · плавный переход", Library.Crossfade, 0, 12,
            sec => sec == 0 ? "Выкл" : sec + " с", sec =>
            {
                Library.Crossfade = sec;
                if (sec > 0)
                {
                    Library.Preload = true;
                    preloadIcon.Text = CheckGlyph;
                }
                SaveSound();
            }));
        return items;
    }

    StackPanel EqualizerSettings()
    {
        var items = new StackPanel();
        string[] labels = { "60 Гц", "230 Гц", "910 Гц", "3,6 кГц", "12 кГц" };
        for (int i = 0; i < labels.Length; i++)
        {
            int b = i;
            items.Children.Add(SoundSlider(labels[b], Library.Bands[b], -12, 12, db => db + " дБ", db =>
            {
                var bands = (int[])Library.Bands.Clone();
                bands[b] = db;
                Library.Bands = bands;
                SaveSound();
            }));
        }
        items.Children.Add(Rule());
        items.Children.Add(Item("Сбросить", () => { Library.Bands = new int[5]; SaveSound(); }, true));
        items.Children.Add(Item("Больше баса", () => { Library.Bands = new[] { 6, 4, 0, 0, 0 }; SaveSound(); }, true));
        items.Children.Add(Item("Вокал", () => { Library.Bands = new[] { -2, 0, 4, 4, 0 }; SaveSound(); }, true));
        items.Children.Add(Item("Рок", () => { Library.Bands = new[] { 4, 2, -2, 2, 4 }; SaveSound(); }, true));
        return items;
    }
}
