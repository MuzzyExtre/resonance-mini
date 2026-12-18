using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Media.Core;
using Windows.Media.Playback;

static partial class Engine
{
    static MediaPlayer prepared, tail;
    static Song preparedSong, failedPreparation;
    static bool buffered, overlapping, processed, preparedProcessed, sleepFading;
    static double overlapLength, fraction = 1;
    public static Func<bool> BlockTransition;

    static void StartTransitions(Dispatcher dispatcher)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick += (s, e) =>
        {
            try { TransitionTick(); }
            catch (Exception ex) { Station.Log("переход: " + ex.Message); CancelTail(); DropPrepared(); }
            timer.Interval = TimeSpan.FromMilliseconds(tail != null || buffered ? 30 : 250);
        };
        timer.Start();
    }

    static void TransitionTick()
    {
        if (tail != null)
        {
            var old = tail.PlaybackSession;
            double remaining = (old.NaturalDuration - old.Position).TotalSeconds;
            fraction = Math.Max(fraction, Math.Min(1, 1 - remaining / overlapLength));
            if (fraction >= 0.999 || old.PlaybackState != MediaPlaybackState.Playing) CancelTail();
            else MixVolume();
            return;
        }
        if (!Playing || player == null || sleepFading || !Library.Preload || Library.Repeat == 2 ||
            (BlockTransition != null && BlockTransition())) return;
        var session = player.PlaybackSession;
        if (session.PlaybackState != MediaPlaybackState.Playing) return;
        Song next = Upcoming;
        if (preparedSong != next) DropPrepared();
        if (next == null || next == failedPreparation) return;
        double duration = session.NaturalDuration.TotalSeconds;
        double left = duration - session.Position.TotalSeconds;
        if (duration <= 0 || left <= 0 || left > Library.Crossfade + 7) return;
        if (prepared == null)
        {
            preparedSong = next;
            var target = prepared = CreatePlayer();
            target.AutoPlay = false;
            target.Volume = 0;
            target.MediaOpened += (s, e) => ui.BeginInvoke(new Action(() => { if (prepared == target) buffered = true; }));
            OpenTrack(target, next, opening, false);
        }
        if (!buffered || Library.Crossfade == 0) return;
        double length = Math.Min(Library.Crossfade, Math.Min(duration / 2, prepared.PlaybackSession.NaturalDuration.TotalSeconds / 2));
        if (left > length || left < 0.08) return;
        overlapping = true;
        overlapLength = left;
        try { Next(false); }
        finally { overlapping = false; }
    }

    internal static double FadeGain(double part) { return Math.Sin(part * Math.PI / 2); }

    static void MixVolume()
    {
        if (player != null) player.Volume = Library.Volume * FadeGain(fraction);
        if (tail != null) tail.Volume = Library.Volume * FadeGain(1 - fraction);
    }

    static void Release(MediaPlayer output)
    {
        if (output == null) return;
        output.Pause();
        output.Source = null;
        output.Dispose();
    }

    static void DropPrepared()
    {
        var old = prepared;
        prepared = null; preparedSong = null; buffered = false;
        Release(old);
    }

    static void CancelTail()
    {
        var old = tail;
        tail = null; fraction = 1;
        Release(old);
        if (old != null && player != null) player.Volume = Library.Volume;
    }

    static bool TakePrepared(Song song, bool play)
    {
        CancelTail();
        failedPreparation = null;
        if (!play || !buffered || preparedSong != song)
        {
            DropPrepared();
            return false;
        }
        var old = player;
        player = prepared;
        processed = preparedProcessed;
        prepared = null; preparedSong = null; buffered = false;
        old.SystemMediaTransportControls.IsEnabled = false;
        if (overlapping) { tail = old; fraction = 0; }
        else Release(old);
        failures = 0;
        MixVolume();
        return true;
    }

    static async void OpenTrack(MediaPlayer target, Song song, int version, bool bypass)
    {
        bool ahead = target == prepared;
        bool dsp = !bypass && Library.ProcessSound;
        if (!ahead) { target.Source = null; processed = false; }
        try
        {
            string path = song.Local ? song.Location : Downloads.Find(song.Id);
            if (path == null) path = await Task.Run(() => Station.YmStream(song.Id));
            if (opening != version || (ahead ? prepared != target : player != target)) return;
            if (path == null) throw new InvalidOperationException("Яндекс Музыка не дала трек");
            MediaSource source = null;
            if (dsp)
            {
                try { source = await Task.Run(() => ProcessedAudio.Open(path)); }
                catch (Exception ex) { Station.Log("Обработка звука недоступна: " + ex.GetType().Name); }
            }
            if (opening != version || (ahead ? prepared != target : player != target))
            {
                if (source != null) source.Dispose();
                return;
            }
            if (ahead) preparedProcessed = source != null;
            else processed = source != null;
            target.Source = source ?? MediaSource.CreateFromUri(new Uri(path));
            if (!ahead && wants) target.Play();
        }
        catch (Exception ex)
        {
            if (opening != version) return;
            if (ahead && target == prepared) { failedPreparation = song; DropPrepared(); }
            else if (!ahead && target == player)
            {
                if (NoNetwork(ex)) { if (wants) GoOffline(); }
                else OutputFailed(target, ex.Message);
            }
        }
    }

    static void OutputFailed(MediaPlayer output, string why)
    {
        if (output == prepared) { failedPreparation = preparedSong; DropPrepared(); return; }
        if (output != player || current == null) return;
        if (!processed) { Failed(why); return; }
        startAt = output.PlaybackSession.Position.TotalSeconds;
        DropPrepared();
        OpenTrack(output, current, ++opening, true);
    }

    public static void SoundChanged()
    {
        DropPrepared();
        if (Library.Crossfade == 0) CancelTail();
        if (player == null || current == null || processed == Library.ProcessSound) return;
        CancelTail();
        startAt = player.PlaybackSession.Position.TotalSeconds;
        OpenTrack(player, current, ++opening, false);
    }
}
