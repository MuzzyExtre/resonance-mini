using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Web.WebView2.Core;

static class EmbeddedWebRuntime
{
    static readonly Assembly Program = typeof(EmbeddedWebRuntime).Assembly;
    static bool loaderConfigured;
    // Имя типа совпадает только у типов из одного экземпляра загруженной сборки.
    static readonly Lazy<Assembly> Core = new Lazy<Assembly>(() => Assembly.Load(Resource("Microsoft.Web.WebView2.Core.dll")));
    static readonly Lazy<Assembly> Wpf = new Lazy<Assembly>(() => Assembly.Load(Resource("Microsoft.Web.WebView2.Wpf.dll")));

    static readonly Lazy<Assembly> Audio = new Lazy<Assembly>(() =>
    {
        using (var input = Program.GetManifestResourceStream("Audio.NAudio.dll"))
        using (var buffer = new MemoryStream())
        {
            input.CopyTo(buffer);
            return Assembly.Load(buffer.ToArray());
        }
    });

    public static void Register()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
        {
            string name = new AssemblyName(args.Name).Name;
            if (name == "NAudio") return Audio.Value;
            if (name == "Microsoft.Web.WebView2.Core") return Core.Value;
            if (name == "Microsoft.Web.WebView2.Wpf") return Wpf.Value;
            return null;
        };
    }

    public static byte[] Resource(string name)
    {
        using (Stream input = Program.GetManifestResourceStream("EmbeddedWeb." + name))
        using (var buffer = new MemoryStream())
        {
            if (input == null) throw new FileNotFoundException(name);
            input.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    public static void ConfigureLoader()
    {
        if (loaderConfigured) return;
        CoreWebView2Environment.SetLoaderDllFolderPath(LoaderFolder());
        loaderConfigured = true;
    }

    public static string LoaderFolder()
    {
        string arch = Environment.Is64BitProcess ?
            (string.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"), "ARM64", StringComparison.OrdinalIgnoreCase) ? "arm64" : "x64") : "x86";
        byte[] source = Resource("WebView2Loader." + arch + ".dll");
        string digest;
        using (var sha = System.Security.Cryptography.SHA256.Create())
            digest = BitConverter.ToString(sha.ComputeHash(source)).Replace("-", "");
        string folder = Path.Combine(Library.Home ?? Station.Dir, "webview2", arch, digest);
        string file = Path.Combine(folder, "WebView2Loader.dll");
        if (File.Exists(file) && File.ReadAllBytes(file).SequenceEqual(source)) return folder;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, source);
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
        }
        catch (IOException)
        {
            if (!File.Exists(file) || !File.ReadAllBytes(file).SequenceEqual(source)) throw;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return folder;
    }
}
