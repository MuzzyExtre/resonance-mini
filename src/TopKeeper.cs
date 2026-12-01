// «Поверх всех окон» надо отстаивать: при Alt+Tab другое окно того же уровня (игра, плеер на весь экран,
// чужой оверлей, панель задач) встаёт выше, и Windows виджет обратно не поднимает. После каждой смены
// активного окна возвращаем его наверх — без захвата фокуса. И раз в две секунды на всякий случай.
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

    const uint Foreground = 0x0003, SwitchEnd = 0x0015, MinimizeEnd = 0x0017;
    static readonly IntPtr TopmostLevel = new IntPtr(-1);
    const uint KeepAsIs = 0x0001 | 0x0002 | 0x0010 | 0x0200;   // не двигать, не менять размер, не активировать, владельца не трогать

    readonly WinEvent call;   // ссылку держим сами, пока Windows может по ней вызывать
    readonly IntPtr[] hooks;
    readonly DispatcherTimer soon, slow;
    readonly Func<IntPtr[]> windows;
    int left;

    // windows — что поднимать, снизу вверх; пустой массив — сейчас не надо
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

    void Raise()
    {
        foreach (IntPtr h in windows())
            if (h != IntPtr.Zero) SetWindowPos(h, TopmostLevel, 0, 0, 0, 0, KeepAsIs);
    }

    public void Dispose()
    {
        soon.Stop(); slow.Stop();
        foreach (IntPtr h in hooks) if (h != IntPtr.Zero) UnhookWinEvent(h);
    }
}
