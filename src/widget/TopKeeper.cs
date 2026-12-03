// «Поверх всех окон» надо отстаивать: при Alt+Tab другое окно того же уровня (игра, плеер на весь экран,
// чужой оверлей, панель задач) встаёт выше, и Windows виджет обратно не поднимает. После каждой смены
// активного окна (и раз в две секунды) смотрим, не закрыл ли кто-то виджет, и только тогда возвращаем его
// наверх — без захвата фокуса. Лишний подъём не нужен: от перестановки окон виджет может моргать.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

sealed class TopKeeper : IDisposable
{
    delegate void WinEvent(IntPtr hook, uint what, IntPtr hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEvent call, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint command);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Box box);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }

    static readonly uint Self = (uint)Process.GetCurrentProcess().Id;
    const uint Foreground = 0x0003, SwitchEnd = 0x0015, MinimizeEnd = 0x0017;
    static readonly IntPtr TopmostLevel = new IntPtr(-1);
    const uint KeepAsIs = 0x0001 | 0x0002 | 0x0010 | 0x0200;   // не двигать, не менять размер, не активировать, владельца не трогать

    readonly WinEvent call;   // ссылку держим сами, пока Windows может по ней вызывать
    readonly IntPtr[] hooks;
    readonly DispatcherTimer soon, slow;
    readonly Func<IntPtr[]> windows;
    int left;

    // windows — подложка и над ней виджет; пустой массив — сейчас не надо
    public TopKeeper(Func<IntPtr[]> windows)
    {
        this.windows = windows;
        /* приложение, на которое переключились, расставляет свои окна не сразу — повторяем несколько раз */
        soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        soon.Tick += (s, e) => { Raise(); if (--left <= 0) soon.Stop(); };
        slow = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        slow.Tick += (s, e) => Raise();
        slow.Start();
        call = (hook, what, hwnd, obj, child, thread, time) => { Raise(); left = 5; soon.Stop(); soon.Start(); };
        /* свои окна (меню, подсказки) пропускаем: их виджет перекрывать не должен */
        const uint OutOfContext = 0, SkipOwn = 2;
        hooks = new[]
        {
            SetWinEventHook(Foreground, Foreground, IntPtr.Zero, call, 0, 0, OutOfContext | SkipOwn),
            SetWinEventHook(SwitchEnd, SwitchEnd, IntPtr.Zero, call, 0, 0, OutOfContext | SkipOwn),
            SetWinEventHook(MinimizeEnd, MinimizeEnd, IntPtr.Zero, call, 0, 0, OutOfContext | SkipOwn)
        };
    }

    // что-то только что переставило окна — проверим несколько раз подряд, не дожидаясь двух секунд
    public void Nudge() { left = 8; soon.Stop(); soon.Start(); }

    void Raise()
    {
        IntPtr[] w = windows();
        if (w.Length != 2 || w[1] == IntPtr.Zero) return;
        IntPtr glass = w[0], widget = w[1];
        if (!Hidden(widget, glass)) return;
        /* сначала сам виджет, потом подложка сразу под него: так она ни на миг не оказывается сверху */
        SetWindowPos(widget, TopmostLevel, 0, 0, 0, 0, KeepAsIs);
        if (glass != IntPtr.Zero) SetWindowPos(glass, widget, 0, 0, 0, 0, KeepAsIs);
    }

    /* виджет потерял «поверх всех», под ним не оказалось подложки или его закрывает чужое окно. Прозрачные для
       мыши и скрытые системой окна (оверлеи видеокарты и тому подобное) не в счёт — с ними не соревнуемся */
    static bool Hidden(IntPtr widget, IntPtr glass)
    {
        const int ExStyle = -20, Topmost = 0x8, ClickThrough = 0x20, Cloaked = 14;
        const uint Previous = 3;   // окно выше по порядку
        if ((GetWindowLong(widget, ExStyle) & Topmost) == 0) return true;
        Box mine, box;
        if (!GetWindowRect(widget, out mine)) return false;
        IntPtr h = GetWindow(widget, Previous);
        for (int i = 0; h != IntPtr.Zero && i < 500; i++, h = GetWindow(h, Previous))
        {
            if (h == glass) return true;
            if (!IsWindowVisible(h) || (GetWindowLong(h, ExStyle) & ClickThrough) != 0) continue;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            int cloaked;
            if (pid == Self || (DwmGetWindowAttribute(h, Cloaked, out cloaked, 4) == 0 && cloaked != 0)) continue;
            if (GetWindowRect(h, out box) && box.Left < mine.Right && box.Right > mine.Left && box.Top < mine.Bottom && box.Bottom > mine.Top) return true;
        }
        return false;
    }

    public void Dispose()
    {
        soon.Stop(); slow.Stop();
        foreach (IntPtr h in hooks) if (h != IntPtr.Zero) UnhookWinEvent(h);
    }
}
