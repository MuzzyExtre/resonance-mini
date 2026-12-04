// Связь виджета с плеером: виджет просит плеер включить волну, плейлист или ссылку и узнаёт и меняет
// его громкость. Канал (named pipe) открыт только для текущего пользователя Windows; одна строка
// запроса — одна строка ответа. Что именно разрешено — решает плеер, а не тот, кто прислал
using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

static class PlayerLink
{
    static string Name
    {
        get
        {
            string sid = "";
            try { sid = WindowsIdentity.GetCurrent().User.Value; } catch { }
            return "ResonancePlayer-" + sid;
        }
    }

    // спросить плеер; null — плеер не открыт или не ответил
    public static string Send(string line, int timeoutMs)
    {
        try
        {
            using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut))
            {
                pipe.Connect(timeoutMs);
                StreamWriter w = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                w.WriteLine(line.Replace('\r', ' ').Replace('\n', ' '));
                StreamReader r = new StreamReader(pipe, new UTF8Encoding(false));
                /* у каналов в .NET Framework нет тайм-аута чтения — ждём ответ сами и, не дождавшись, закрываем канал */
                System.Threading.Tasks.Task<string> read = System.Threading.Tasks.Task.Run(() => ReadLine(r, 400));
                if (!read.Wait(timeoutMs)) return null;
                return read.Result;
            }
        }
        catch { return null; }
    }

    // строка не длиннее max — чужой длинный поток в память не берём
    static string ReadLine(StreamReader r, int max)
    {
        StringBuilder b = new StringBuilder();
        int c;
        while ((c = r.Read()) >= 0)
        {
            if (c == '\n') break;
            if (c != '\r') b.Append((char)c);
            if (b.Length > max) return null;
        }
        return c < 0 && b.Length == 0 ? null : b.ToString();
    }

    // плеер: слушать в фоне; handler вызывается из фонового потока и возвращает ответ
    public static void Serve(Func<string, string> handler)
    {
        Thread t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    PipeSecurity security = new PipeSecurity();
                    security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
                    using (NamedPipeServerStream pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, 1024, 1024, security))
                    {
                        pipe.WaitForConnection();
                        try
                        {
                            StreamReader r = new StreamReader(pipe, new UTF8Encoding(false));
                            string line = ReadLine(r, 600);
                            string answer = line == null ? "error" : handler(line) ?? "error";
                            StreamWriter w = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                            w.WriteLine(answer);
                            pipe.WaitForPipeDrain();
                        }
                        catch (IOException) { }   // виджет не дождался ответа
                    }
                }
                catch (Exception e)
                {
                    /* имя уже занято (второй плеер) или Windows не дала канал — пробуем позже */
                    Station.Log("плеер: связь с виджетом — " + e.Message);
                    Thread.Sleep(5000);
                }
            }
        });
        t.IsBackground = true;
        t.Name = "связь с виджетом";
        t.Start();
    }
}
