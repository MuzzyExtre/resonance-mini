using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

static class YouTubeBridge
{
    const string Host = "com.resonance.mini.music";
    const string Origin = "chrome-extension://pabfoilpagbamdamkclbkocmfnccgckb/";
    const int MaxFrame = 1024 * 1024;
    static readonly string[] BrowserKeys = { @"Software\Google\Chrome\NativeMessagingHosts\", @"Software\Microsoft\Edge\NativeMessagingHosts\" };
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    static readonly SemaphoreSlim requests = new SemaphoreSlim(1);
    static readonly AutoResetEvent disconnected = new AutoResetEvent(false);
    static volatile NamedPipeServerStream connection;
    static bool started;

    static string PipeName { get { return "ResonanceYouTube-" + WindowsIdentity.GetCurrent().User.Value; } }
    public static bool Connected { get { return connection != null; } }
    public static string ExtensionFolder { get { return Path.Combine(Station.Dir, "YouTubeMusicExtension"); } }

    public static void Register()
    {
        Assembly app = Assembly.GetExecutingAssembly();
        string folder = ExtensionFolder;
        Directory.CreateDirectory(folder);
        foreach (string file in new[] { "manifest.json", "background.js", "music.js" })
        {
            using (Stream contents = app.GetManifestResourceStream("YouTubeExtension." + file))
            using (Stream output = File.Create(Path.Combine(folder, file)))
                contents.CopyTo(output);
        }

        string manifest = Path.Combine(Station.Dir, Host + ".json");
        var data = new Dictionary<string, object>
        {
            { "name", Host }, { "description", "Resonance YouTube Music" }, { "path", app.Location },
            { "type", "stdio" }, { "allowed_origins", new[] { Origin } }
        };
        File.WriteAllText(manifest, new JavaScriptSerializer().Serialize(data), Utf8);
        foreach (string key in BrowserKeys)
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key + Host)) k.SetValue(null, manifest);
    }

    public static bool IsHost(string[] args)
    {
        return args.Length > 0 && args[0].StartsWith("chrome-extension://", StringComparison.Ordinal);
    }

    public static int RunHost(string origin)
    {
        if (origin != Origin) return 1;
        try
        {
            using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut))
            using (Stream input = Console.OpenStandardInput())
            using (Stream output = Console.OpenStandardOutput())
            {
                pipe.Connect(2000);
                while (true)
                {
                    byte[] request = ReadFrame(pipe);
                    if (request == null) return 0;
                    WriteFrame(output, request);
                    byte[] response = ReadFrame(input);
                    if (response == null) return 0;
                    WriteFrame(pipe, response);
                }
            }
        }
        catch (IOException) { return 1; }
        catch (TimeoutException) { return 1; }
    }

    public static void Start()
    {
        if (started) return;
        started = true;
        Thread server = new Thread(Listen) { IsBackground = true, Name = "YouTube Music" };
        server.Start();
    }

    static void Listen()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        while (true)
        {
            try
            {
                using (var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 4096, 4096, security))
                {
                    pipe.WaitForConnection();
                    connection = pipe;
                    disconnected.WaitOne();
                }
            }
            catch (IOException) { Thread.Sleep(1000); }
        }
    }

    public static async Task<Dictionary<string, object>> Request(string action, Uri url = null, double value = 0, bool more = false)
    {
        await requests.WaitAsync().ConfigureAwait(false);
        try
        {
            NamedPipeServerStream pipe = connection;
            if (pipe == null) return null;
            try
            {
                var json = new JavaScriptSerializer { MaxJsonLength = MaxFrame };
                var message = new Dictionary<string, object>
                {
                    { "action", action }, { "url", url == null ? "" : url.AbsoluteUri },
                    { "value", value }, { "more", more }
                };
                byte[] bytes = Utf8.GetBytes(json.Serialize(message));
                Task<byte[]> exchange = ExchangeAsync(pipe, bytes);
                using (var timer = new CancellationTokenSource())
                {
                    if (await Task.WhenAny(exchange, Task.Delay(16000, timer.Token)).ConfigureAwait(false) == exchange)
                    {
                        timer.Cancel();
                        byte[] reply = await exchange.ConfigureAwait(false);
                        if (reply != null) return json.Deserialize<Dictionary<string, object>>(Utf8.GetString(reply));
                    }
                    else
                    {
                        // Закрытие канала завершает фоновое чтение, даже если браузер больше не отвечает.
                        Task observed = exchange.ContinueWith(failed => { var ignored = failed.Exception; },
                            TaskContinuationOptions.OnlyOnFaulted);
                    }
                }
            }
            catch (Exception e) { Station.Log("YouTube Music: связь с браузером — " + e.GetType().Name); }
            connection = null;
            try { pipe.Dispose(); }
            finally { disconnected.Set(); }
            return null;
        }
        finally { requests.Release(); }
    }

    static async Task<byte[]> ExchangeAsync(Stream stream, byte[] request)
    {
        byte[] header = BitConverter.GetBytes(request.Length);
        await stream.WriteAsync(header, 0, header.Length).ConfigureAwait(false);
        await stream.WriteAsync(request, 0, request.Length).ConfigureAwait(false);
        if (!await ReadAsync(stream, header).ConfigureAwait(false)) return null;
        int n = BitConverter.ToInt32(header, 0);
        if (n <= 0 || n > MaxFrame) throw new IOException("Недопустимый размер сообщения");
        byte[] response = new byte[n];
        return await ReadAsync(stream, response).ConfigureAwait(false) ? response : null;
    }

    static async Task<bool> ReadAsync(Stream stream, byte[] bytes)
    {
        for (int offset = 0; offset < bytes.Length;)
        {
            int read = await stream.ReadAsync(bytes, offset, bytes.Length - offset).ConfigureAwait(false);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    static byte[] ReadFrame(Stream stream)
    {
        byte[] header = new byte[4];
        if (!Read(stream, header)) return null;
        int n = BitConverter.ToInt32(header, 0);
        if (n <= 0 || n > MaxFrame) throw new IOException("Недопустимый размер сообщения");
        byte[] data = new byte[n];
        return Read(stream, data) ? data : null;
    }

    static bool Read(Stream stream, byte[] bytes)
    {
        for (int offset = 0; offset < bytes.Length;)
        {
            int read = stream.Read(bytes, offset, bytes.Length - offset);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    static void WriteFrame(Stream stream, byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxFrame) throw new IOException("Недопустимый размер сообщения");
        byte[] header = BitConverter.GetBytes(bytes.Length);
        stream.Write(header, 0, header.Length);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }
}
