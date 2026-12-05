using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Threading;

static partial class Station
{
    static Dictionary<string, object> MusicPayload(string type, string id)
    {
        return new Dictionary<string, object> { { "command", "playMusic" }, { "type", type }, { "id", id } };
    }

    static Dictionary<string, object> SeekPayload(double position)
    {
        return new Dictionary<string, object> { { "command", "rewind" }, { "position", position } };
    }

    // В потоке работы со Станцией. started вызывается после подтверждения воспроизведения нужного трека.
    public static string TransferTrack(string id, double position, Action started)
    {
        if (!IsTrackId(id)) return "Не удалось определить трек Яндекс Музыки";
        ClientWebSocket connection;
        int before;
        bool alreadyPlaying;
        lock (sync)
        {
            if (phase != "connected" || socket == null || socket.State != WebSocketState.Open) return "Колонка не подключена";
            connection = socket;
            before = seq;
            alreadyPlaying = playing && Str(player, "id") == id;
        }

        if (!alreadyPlaying)
        {
            if (!Send(MusicPayload("track", id), connection)) return "Колонка не ответила";
            if (!WaitForTrack(connection, id, before, null, 8000)) return "Станция не подтвердила запуск трека";
        }

        if (position <= 0.5 && !alreadyPlaying) { started(); return null; }

        lock (sync) before = seq;
        bool sent = Send(SeekPayload(position), connection, id);
        lock (sync)
        {
            if (socket != connection || phase != "connected" || !playing || Str(player, "id") != id)
                return "Воспроизведение на Станции изменилось во время переноса";
        }
        started();
        return sent && WaitForTrack(connection, id, before, position, 3500)
            ? null : "Трек играет на Станции. Позицию перенести не удалось";
    }

    static bool WaitForTrack(ClientWebSocket connection, string id, int after, double? position, int timeout)
    {
        Stopwatch timer = Stopwatch.StartNew();
        lock (sync)
        {
            while (socket == connection && phase == "connected" && connection.State == WebSocketState.Open)
            {
                if (seq != after && playing && Str(player, "id") == id)
                {
                    if (!position.HasValue) return true;
                    double progress = Num(player, "progress");
                    if (Math.Abs(progress - position.Value) <= 1.5) return true;
                }
                int remaining = timeout - (int)timer.ElapsedMilliseconds;
                if (remaining <= 0) return false;
                Monitor.Wait(sync, remaining);
            }
        }
        return false;
    }
}
