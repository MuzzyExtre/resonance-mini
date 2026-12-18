using System;
using System.IO;

static class VolumeScale
{
    // ---------- шаг: колесо, стрелки и горячие клавиши ----------
    // выбирают в виджете или в плеере, он у них общий — поэтому в отдельном файле
    public static readonly int[] Steps = { 1, 2, 5, 10 };   // в процентах
    internal static string FilePath = Path.Combine(Station.Dir, "volume-step.txt");
    static int percent = 1;
    static DateTime fileAt = DateTime.MinValue;

    public static int Percent
    {
        get
        {
            try
            {
                DateTime at = File.GetLastWriteTimeUtc(FilePath);   // файла нет — дата из 1601 года
                if (at == fileAt) return percent;
                int v;
                percent = File.Exists(FilePath) && int.TryParse(File.ReadAllText(FilePath).Trim(), out v) && Array.IndexOf(Steps, v) >= 0 ? v : 1;
                fileAt = at;
            }
            catch { }   // файл как раз пишет другая программа — пока прежний шаг
            return percent;
        }
        set
        {
            percent = value;
            try { File.WriteAllText(FilePath, value.ToString()); fileAt = File.GetLastWriteTimeUtc(FilePath); }
            catch (Exception e) { Station.Log("шаг громкости: не записался — " + e.Message); }
        }
    }

    public static double Step(double volume, int direction, bool wholePercent) { return Step(volume, direction, wholePercent, Percent); }

    /* до 5% шаг в десять раз мельче: там слышна и десятая доля процента. Границу не перескакиваем.
       Станция понимает только целые проценты — у неё шаг всегда полный */
    public static double Step(double volume, int direction, bool wholePercent, int percent)
    {
        int level = (int)Math.Round(volume * 1000);
        bool full = wholePercent || level > 50 || (level == 50 && direction > 0);
        int next = level + Math.Sign(direction) * percent * (full ? 10 : 1);
        if (!wholePercent && (level > 50 && next < 50 || level < 50 && next > 50)) next = 50;
        return Math.Max(0, Math.Min(1000, next)) / 1000.0;
    }

    public static double Nudge(double position, int direction, bool wholePercent)
    {
        return Position(Step(Volume(position, wholePercent), direction, wholePercent));
    }

    public static double Position(double volume) { return Math.Sqrt(Math.Max(0, Math.Min(1, volume))); }

    public static double Volume(double position, bool wholePercent)
    {
        return Math.Round(position * position, wholePercent ? 2 : 3);
    }

    // целыми процентами; пока хоть что-то слышно — не «0%»
    public static string Text(double volume)
    {
        return (volume <= 0 ? 0 : Math.Max(1, (int)Math.Round(volume * 100, MidpointRounding.AwayFromZero))) + "%";
    }
}
