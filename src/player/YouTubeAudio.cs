using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

static class YouTubeAudio
{
    const string YtDlpVersion = "2026.11.23";
    const string DenoVersion = "2.9.8";
    static readonly CancellationTokenSource shutdown = new CancellationTokenSource();

    public static void Stop() { shutdown.Cancel(); }

    public static void Download(string id, string work)
    {
        if (!YouTubeMusic.IsVideoId(id)) throw new ArgumentException("Некорректный трек YouTube Music.");
        if (!Environment.Is64BitOperatingSystem) throw new InvalidDataException("Загрузка YouTube Music требует 64-разрядную Windows.");
        shutdown.Token.ThrowIfCancellationRequested();

        bool arm64 = string.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"), "ARM64", StringComparison.OrdinalIgnoreCase);
        string platform = arm64 ? "arm64" : "x64";
        string tools = Path.Combine(Library.Home ?? Station.Dir, "youtube-tools", YtDlpVersion + "-" + DenoVersion, platform);
        Directory.CreateDirectory(tools);
        string ytDlp = Path.Combine(tools, "yt-dlp.exe");
        string deno = Path.Combine(tools, "deno.exe");
        string ytAsset = arm64 ? "yt-dlp_arm64.exe" : "yt-dlp.exe";
        string denoAsset = "deno-" + (arm64 ? "aarch64" : "x86_64") + "-pc-windows-msvc.zip";
        GetTool(ytDlp, "https://github.com/yt-dlp/yt-dlp/releases/download/" + YtDlpVersion + "/" + ytAsset,
            arm64 ? "9bb324203d02970b70dab6c9f6a48bd5ff185db7859d562cdacd1dc655ccb72a" :
                    "622ed48023cac1daa52a3bf3a6ac38f03514de214b5f0fa069389fd0f6d17e5c", null);
        GetTool(deno, "https://github.com/denoland/deno/releases/download/v" + DenoVersion + "/" + denoAsset,
            arm64 ? "b413b92b735b50c198e8fe3b85af1aa50e29d5f72e229aab701d132286e14cef" :
                    "cba84b26e0df5ae7f74fc66b86a95b866872a86292ebd84fa1e959927edd93bf", "deno.exe");

        var start = new ProcessStartInfo
        {
            FileName = ytDlp, WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            Arguments = "--ignore-config --no-plugin-dirs --no-js-runtimes --js-runtimes \"deno:" + deno + "\"" +
                " --no-remote-components --no-cache-dir --no-playlist --no-progress --no-warnings --socket-timeout 20" +
                " --retries 2 --format \"bestaudio[ext=m4a][protocol=https]\" --output audio.m4a -- https://www.youtube.com/watch?v=" + id
        };
        shutdown.Token.ThrowIfCancellationRequested();
        using (Process process = Process.Start(start))
        using (shutdown.Token.Register(() => StopProcess(process)))
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(8 * 60 * 1000))
            {
                StopProcess(process);
                throw new TimeoutException("YouTube Music не успел скачать трек.");
            }
            shutdown.Token.ThrowIfCancellationRequested();
            if (!Task.WaitAll(new Task[] { output, error }, 5000)) throw new TimeoutException("Загрузчик YouTube Music не ответил.");
            if (process.ExitCode != 0)
            {
                string details = error.Result;
                if (details.IndexOf("Sign in", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new InvalidDataException("YouTube требует вход для скачивания этого трека.");
                if (details.IndexOf("Requested format is not available", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new InvalidDataException("YouTube не отдал аудиодорожку M4A для этого трека.");
                throw new InvalidDataException("Не удалось скачать аудиодорожку с YouTube Music.");
            }
        }
        using (var audio = File.OpenRead(Path.Combine(work, "audio.m4a")))
        {
            byte[] header = new byte[8];
            if (audio.Read(header, 0, header.Length) != header.Length || header[4] != 'f' || header[5] != 't' || header[6] != 'y' || header[7] != 'p')
                throw new InvalidDataException("YouTube Music вернул файл в неожиданном формате.");
        }
    }

    static void StopProcess(Process process)
    {
        try { process.Kill(); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    static void GetTool(string path, string url, string hash, string entry)
    {
        if (File.Exists(path)) return;
        string temp = path + "." + Guid.NewGuid().ToString("N");
        string extracted = temp + ".exe";
        try
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "ResonanceMini";
            request.Timeout = 60000;
            request.ReadWriteTimeout = 60000;
            using (var response = request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var package = File.Create(temp)) input.CopyTo(package);
            string actual;
            using (var sha = SHA256.Create())
            using (var package = File.OpenRead(temp)) actual = BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "");
            if (!string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Проверка загрузчика YouTube Music не прошла.");
            if (entry == null) File.Move(temp, path);
            else
            {
                using (var zip = ZipFile.OpenRead(temp)) zip.GetEntry(entry).ExtractToFile(extracted);
                File.Move(extracted, path);
            }
        }
        catch (WebException e) { throw new InvalidDataException("Не удалось загрузить компоненты YouTube Music с GitHub.", e); }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
            try { File.Delete(extracted); } catch (IOException) { }
        }
    }
}
