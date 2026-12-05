using System;

static class VolumeScale
{
    public static double Step(double volume, int direction, bool wholePercent)
    {
        int level = (int)Math.Round(volume * 1000);
        int change = wholePercent || level > 50 || (level == 50 && direction > 0) ? 10 : 1;
        int next = level + Math.Sign(direction) * change;
        if (level > 50 && next < 50) next = 50;
        return Math.Max(0, Math.Min(1000, next)) / 1000.0;
    }

    public static double Position(double volume) { return Math.Sqrt(Math.Max(0, Math.Min(1, volume))); }

    public static double Volume(double position, bool wholePercent)
    {
        return Math.Round(position * position, wholePercent ? 2 : 3);
    }

    public static string Text(double volume)
    {
        return (Math.Max(0, volume) * 100).ToString("0.#") + "%";
    }
}
