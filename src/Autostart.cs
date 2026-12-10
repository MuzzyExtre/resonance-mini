using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

/* Запуск вместе с Windows. В реестре записан путь к одной копии программы. Если её потом запускают из другой
   папки, запись указывает на прежнюю, отставшую, и после перезагрузки открывается старая версия. Поэтому более
   новая копия при запуске переписывает запись на себя; выключенный автозапуск сама не включает. */
static class Autostart
{
    internal static string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Get(string name)
    {
        try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(name) != null; }
        catch { return false; }
    }

    public static void Set(string name, string exe, string args, bool on)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(name, "\"" + exe + "\"" + (args.Length > 0 ? " " + args : ""));
                else k.DeleteValue(name, false);
            }
        }
        catch (Exception e) { Station.Log("автозапуск: " + e.Message); }
    }

    // true — запись вела на старую или удалённую копию и теперь ведёт на эту
    public static bool Follow(string name, string exe, string args)
    {
        try
        {
            string line;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) line = k == null ? null : k.GetValue(name) as string;
            string other = Target(line);
            if (other == null || string.Equals(Path.GetFullPath(other), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) return false;
            /* временная копия скоро исчезнет — автозапуск ей не отдаём */
            if (Path.GetFullPath(exe).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) return false;
            if (File.Exists(other) && VersionOf(other) >= VersionOf(exe)) return false;
            Set(name, exe, args, true);
            Station.Log("автозапуск: вместо старой копии " + other + " — " + exe);
            return true;
        }
        catch (Exception e) { Station.Log("автозапуск: " + e.Message); return false; }
    }

    static string Target(string line)
    {
        if (string.IsNullOrEmpty(line) || line[0] != '"') return null;   // записали не мы — не трогаем
        int end = line.IndexOf('"', 1);
        return end > 1 ? line.Substring(1, end - 1) : null;
    }

    static Version VersionOf(string exe)
    {
        FileVersionInfo i = FileVersionInfo.GetVersionInfo(exe);
        return new Version(i.FileMajorPart, i.FileMinorPart, i.FileBuildPart);
    }
}
