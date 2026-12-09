using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

// сочетание клавиш: модификаторы как у RegisterHotKey (Alt 1, Ctrl 2, Shift 4, Win 8) и код клавиши
struct Combo
{
    public int Mods, Vk;
    public Combo(int mods, int vk) { Mods = mods; Vk = vk; }
    public bool Empty { get { return Vk == 0; } }
    public string Key { get { return Mods + "," + Vk; } }
    public override string ToString() { return Hotkeys.Text(this); }
}

/* Глобальные сочетания клавиш для управления музыкой. Их задаёт сам пользователь — в виджете или в плеере,
   список общий (hotkeys.json рядом с остальными настройками). Сочетание в Windows может держать только одна
   программа, поэтому регистрирует их тот из двух, кто запустился первым; закроется он — подхватит второй. */
static class Hotkeys
{
    public const int Alt = 1, Ctrl = 2, Shift = 4, Win = 8;
    public static readonly string[] Actions = { "playpause", "next", "prev", "volup", "voldown", "like" };

    public static string Name(string action)
    {
        switch (action)
        {
            case "playpause": return "Пауза / продолжить";
            case "next": return "Следующий трек";
            case "prev": return "Предыдущий трек";
            case "volup": return "Громче";
            case "voldown": return "Тише";
            case "like": return "Мне нравится";
            default: return action;
        }
    }

    static string FilePath { get { return Path.Combine(Station.Dir, "hotkeys.json"); } }

    static readonly Dictionary<string, Combo> map = new Dictionary<string, Combo>();
    static readonly HashSet<string> failed = new HashSet<string>();   // не зарегистрировались — сочетание занял кто-то ещё
    static DateTime fileAt = DateTime.MinValue;
    static Mutex owner;
    static bool owns;
    static HwndSource sink;
    static Action<string> handler;
    static DispatcherTimer timer;
    static readonly List<int> registered = new List<int>();

    // ---------- список ----------
    public static Combo Get(string action) { Combo c; return map.TryGetValue(action, out c) ? c : new Combo(); }

    public static bool Broken(string action) { return owns && failed.Contains(action); }

    public static string ActionOf(Combo c)
    {
        foreach (KeyValuePair<string, Combo> p in map) if (p.Value.Key == c.Key) return p.Key;
        return null;
    }

    static void Read()
    {
        map.Clear();
        try
        {
            if (!File.Exists(FilePath)) { fileAt = DateTime.MinValue; return; }
            fileAt = File.GetLastWriteTimeUtc(FilePath);
            var d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(FilePath)) as Dictionary<string, object>;
            if (d == null) return;
            foreach (string a in Actions)
            {
                object v;
                string s = d.TryGetValue(a, out v) ? v as string : null;
                if (s == null) continue;
                string[] parts = s.Split(',');
                int mods, vk;
                if (parts.Length == 2 && int.TryParse(parts[0], out mods) && int.TryParse(parts[1], out vk) && vk > 0 && vk < 256 && (mods & ~15) == 0)
                    map[a] = new Combo(mods, vk);
            }
        }
        catch (Exception e) { Station.Log("сочетания клавиш: не прочитались — " + e.Message); }
    }

    // c.Empty — убрать. То же сочетание у другого действия снимается: одно сочетание — одно действие
    public static void Set(string action, Combo c)
    {
        Read();
        if (c.Empty) map.Remove(action);
        else
        {
            string other = ActionOf(c);
            if (other != null) map.Remove(other);
            map[action] = c;
        }
        try
        {
            var d = new Dictionary<string, object>();
            foreach (KeyValuePair<string, Combo> p in map) d[p.Key] = p.Value.Key;
            Directory.CreateDirectory(Station.Dir);
            File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(d));
            fileAt = File.GetLastWriteTimeUtc(FilePath);
        }
        catch (Exception e) { Station.Log("сочетания клавиш: не записались — " + e.Message); }
        if (owns) Register();
    }

    // ---------- регистрация (в потоке окна) ----------
    public static void Start(Action<string> act)
    {
        handler = act;
        Read();
        var p = new HwndSourceParameters("ResonanceHotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 };   // окно только для сообщений
        sink = new HwndSource(p);
        sink.AddHook(Hook);
        try { owner = new Mutex(false, @"Local\ResonanceMini.Hotkeys"); } catch (Exception e) { Station.Log("сочетания клавиш: " + e.Message); }
        Tick();
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (s, e) => Tick();
        timer.Start();
    }

    public static void Stop()
    {
        if (timer != null) timer.Stop();
        Unregister();
        if (owns && owner != null) try { owner.ReleaseMutex(); } catch { }
        owns = false;
    }

    static void Tick()
    {
        if (!owns)
        {
            if (owner == null) return;
            try { owns = owner.WaitOne(0); }
            catch (AbandonedMutexException) { owns = true; }   // прошлый владелец закрылся, не попрощавшись
            catch { return; }
            if (owns) { Read(); Register(); }
            return;
        }
        DateTime at = DateTime.MinValue;
        try { at = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue; } catch { }
        if (at != fileAt) { Read(); Register(); }   // поменяли в другой программе
        else if (failed.Count > 0) Register();       // вдруг сочетание освободилось
    }

    static void Unregister()
    {
        if (sink == null) return;
        foreach (int id in registered) UnregisterHotKey(sink.Handle, id);
        registered.Clear();
    }

    static void Register()
    {
        if (sink == null) return;
        Unregister();
        failed.Clear();
        for (int i = 0; i < Actions.Length; i++)
        {
            Combo c = Get(Actions[i]);
            if (c.Empty) continue;
            int id = i + 1;
            bool repeat = Actions[i] == "volup" || Actions[i] == "voldown";   // громкость — держите, и она идёт дальше
            if (RegisterHotKey(sink.Handle, id, c.Mods | (repeat ? 0 : NoRepeat), c.Vk)) registered.Add(id);
            else
            {
                failed.Add(Actions[i]);
                Station.Log("сочетание " + Text(c) + " (" + Name(Actions[i]) + ") занято");
            }
        }
    }

    static IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != 0x0312) return IntPtr.Zero;   // WM_HOTKEY
        int i = w.ToInt32() - 1;
        if (i >= 0 && i < Actions.Length && handler != null)
        {
            handled = true;
            try { handler(Actions[i]); } catch (Exception e) { Station.Log("сочетание клавиш: " + e.Message); }
        }
        return IntPtr.Zero;
    }

    // можно ли занять сочетание прямо сейчас (наши собственные не в счёт)
    static bool Free(Combo c)
    {
        string mine = ActionOf(c);
        if (mine != null && !(owns && failed.Contains(mine))) return true;
        if (!RegisterHotKey(IntPtr.Zero, 0xBFFF, c.Mods | NoRepeat, c.Vk)) return false;
        UnregisterHotKey(IntPtr.Zero, 0xBFFF);
        return true;
    }

    // ---------- названия ----------
    public static string Text(Combo c)
    {
        if (c.Empty) return "";
        string s = "";
        if ((c.Mods & Ctrl) != 0) s += "Ctrl+";
        if ((c.Mods & Alt) != 0) s += "Alt+";
        if ((c.Mods & Shift) != 0) s += "Shift+";
        if ((c.Mods & Win) != 0) s += "Win+";
        return s + KeyName(c.Vk);
    }

    static string KeyName(int vk)
    {
        if (vk >= 0x41 && vk <= 0x5A || vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
        if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
        switch (vk)
        {
            case 0x25: return "←";
            case 0x26: return "↑";
            case 0x27: return "→";
            case 0x28: return "↓";
            case 0x20: return "Пробел";
            case 0x0D: return "Enter";
            case 0x09: return "Tab";
            case 0x1B: return "Esc";
            case 0x08: return "Backspace";
            case 0x2E: return "Delete";
            case 0x2D: return "Insert";
            case 0x24: return "Home";
            case 0x23: return "End";
            case 0x21: return "Page Up";
            case 0x22: return "Page Down";
            case 0x2C: return "Print Screen";
            case 0x13: return "Pause";
            case 0x91: return "Scroll Lock";
            case 0x6A: return "Num *";
            case 0x6B: return "Num +";
            case 0x6D: return "Num -";
            case 0x6E: return "Num .";
            case 0x6F: return "Num /";
            case 0xBA: return ";";
            case 0xBB: return "=";
            case 0xBC: return ",";
            case 0xBD: return "-";
            case 0xBE: return ".";
            case 0xBF: return "/";
            case 0xC0: return "`";
            case 0xDB: return "[";
            case 0xDC: return "\\";
            case 0xDD: return "]";
            case 0xDE: return "'";
            case 0xAD: return "Без звука";
            case 0xAE: return "Тише (медиа)";
            case 0xAF: return "Громче (медиа)";
            case 0xB0: return "Следующий (медиа)";
            case 0xB1: return "Предыдущий (медиа)";
            case 0xB2: return "Стоп (медиа)";
            case 0xB3: return "Пауза (медиа)";
        }
        return "Клавиша " + vk;
    }

    // ---------- что уже занято ----------
    static Dictionary<string, string> system, apps;

    static void Add(Dictionary<string, string> d, int mods, int vk, string what) { d[mods + "," + vk] = what; }
    static void Add(Dictionary<string, string> d, int mods, char key, string what) { Add(d, mods, (int)key, what); }

    static void Known()
    {
        if (system != null) return;
        system = new Dictionary<string, string>();
        apps = new Dictionary<string, string>();
        var s = system;
        Add(s, Win, 'A', "быстрые настройки"); Add(s, Win, 'B', "переход к значкам в трее"); Add(s, Win, 'C', "Copilot");
        Add(s, Win, 'D', "показать рабочий стол"); Add(s, Win, 'E', "Проводник"); Add(s, Win, 'F', "Центр отзывов");
        Add(s, Win, 'G', "Xbox Game Bar"); Add(s, Win, 'H', "голосовой ввод"); Add(s, Win, 'I', "Параметры");
        Add(s, Win, 'J', "подсказки Windows"); Add(s, Win, 'K', "трансляция на экран"); Add(s, Win, 'L', "блокировка компьютера");
        Add(s, Win, 'M', "свернуть все окна"); Add(s, Win, 'N', "уведомления и календарь"); Add(s, Win, 'O', "блокировка поворота экрана");
        Add(s, Win, 'P', "режим проецирования"); Add(s, Win, 'Q', "поиск"); Add(s, Win, 'R', "окно «Выполнить»");
        Add(s, Win, 'S', "поиск"); Add(s, Win, 'T', "кнопки на панели задач"); Add(s, Win, 'U', "специальные возможности");
        Add(s, Win, 'V', "журнал буфера обмена"); Add(s, Win, 'W', "виджеты"); Add(s, Win, 'X', "меню кнопки «Пуск»");
        Add(s, Win, 'Y', "переключение ввода в смешанной реальности"); Add(s, Win, 'Z', "макеты привязки окон");
        for (int i = 0; i <= 9; i++)
        {
            string n = i == 0 ? "10" : i.ToString();
            Add(s, Win, 0x30 + i, n + "-я программа на панели задач");
            Add(s, Win | Shift, 0x30 + i, "новое окно " + n + "-й программы на панели задач");
            Add(s, Win | Ctrl, 0x30 + i, "последнее окно " + n + "-й программы на панели задач");
            Add(s, Win | Alt, 0x30 + i, "список переходов " + n + "-й программы на панели задач");
        }
        Add(s, Win, 0x09, "представление задач"); Add(s, Win, 0x20, "смена раскладки клавиатуры");
        Add(s, Win | Shift, 0x20, "смена раскладки назад"); Add(s, Win | Ctrl, 0x20, "предыдущая раскладка");
        Add(s, Win, 0xBC, "взгляд на рабочий стол"); Add(s, Win, 0xBE, "панель эмодзи"); Add(s, Win, 0xBA, "панель эмодзи");
        Add(s, Win, 0x13, "сведения о системе"); Add(s, Win, 0x24, "свернуть все окна, кроме активного");
        Add(s, Win, 0x25, "окно к левому краю"); Add(s, Win, 0x27, "окно к правому краю");
        Add(s, Win, 0x26, "развернуть окно"); Add(s, Win, 0x28, "свернуть окно");
        Add(s, Win | Shift, 0x25, "окно на соседний монитор"); Add(s, Win | Shift, 0x27, "окно на соседний монитор");
        Add(s, Win | Shift, 0x26, "растянуть окно по высоте"); Add(s, Win | Shift, 0x28, "вернуть высоту окна");
        Add(s, Win | Ctrl, 0x25, "предыдущий рабочий стол"); Add(s, Win | Ctrl, 0x27, "следующий рабочий стол");
        Add(s, Win | Ctrl, 'D', "новый рабочий стол"); Add(s, Win | Ctrl, 0x73, "закрыть рабочий стол");
        Add(s, Win, 0x2C, "снимок экрана в файл"); Add(s, Win | Shift, 'S', "Ножницы — снимок области");
        Add(s, Win | Shift, 'R', "Ножницы — запись экрана");
        Add(s, Win, 0xBB, "экранная лупа"); Add(s, Win, 0x6B, "экранная лупа"); Add(s, Win, 0xBD, "уменьшить в лупе");
        Add(s, Win, 0x6D, "уменьшить в лупе"); Add(s, Win, 0x1B, "закрыть экранную лупу");
        Add(s, Win | Ctrl, 0x0D, "Экранный диктор"); Add(s, Win | Ctrl, 'C', "цветовые фильтры");
        Add(s, Win | Ctrl, 'O', "экранная клавиатура"); Add(s, Win | Ctrl, 'N', "настройки Экранного диктора");
        Add(s, Win | Ctrl, 'Q', "Быстрая помощь"); Add(s, Win | Ctrl, 'S', "распознавание речи");
        Add(s, Win | Ctrl, 'V', "выбор устройства вывода звука"); Add(s, Win | Ctrl, 'F', "поиск компьютеров в сети");
        Add(s, Win | Ctrl | Shift, 'B', "перезапуск видеодрайвера"); Add(s, Win | Shift, 'M', "вернуть свёрнутые окна");
        Add(s, Win | Alt, 'R', "Game Bar — запись"); Add(s, Win | Alt, 'G', "Game Bar — записать последние секунды");
        Add(s, Win | Alt, 0x2C, "Game Bar — снимок игры"); Add(s, Win | Alt, 'B', "включение HDR");
        Add(s, Win | Alt, 'K', "выключить микрофон в звонке"); Add(s, Win | Alt, 'D', "дата и время на панели задач");
        Add(s, Win | Alt, 0x0D, "параметры панели задач"); Add(s, Win, 0x70, "справка Windows");
        Add(s, Ctrl | Shift, 0x1B, "Диспетчер задач"); Add(s, Ctrl | Alt, 0x2E, "экран безопасности (Ctrl+Alt+Del)");
        Add(s, Alt, 0x09, "переключение окон"); Add(s, Alt | Shift, 0x09, "переключение окон назад");
        Add(s, Ctrl | Alt, 0x09, "переключение окон"); Add(s, Alt, 0x73, "закрыть окно");
        Add(s, Alt, 0x1B, "переход к следующему окну"); Add(s, Ctrl, 0x1B, "меню «Пуск»");
        Add(s, Alt, 0x20, "системное меню окна"); Add(s, Alt, 0x2C, "снимок активного окна");
        Add(s, 0, 0x2C, "Ножницы — снимок экрана"); Add(s, Shift, 0x79, "контекстное меню");
        Add(s, Alt, 0x0D, "свойства файла и полный экран");

        var a = apps;
        Add(a, Ctrl, 'A', "выделить всё"); Add(a, Ctrl, 'C', "копировать"); Add(a, Ctrl, 'V', "вставить");
        Add(a, Ctrl, 'X', "вырезать"); Add(a, Ctrl, 'Z', "отменить"); Add(a, Ctrl, 'Y', "повторить");
        Add(a, Ctrl, 'S', "сохранить"); Add(a, Ctrl, 'F', "поиск"); Add(a, Ctrl, 'P', "печать");
        Add(a, Ctrl, 'N', "новый документ или окно"); Add(a, Ctrl, 'O', "открыть"); Add(a, Ctrl, 'W', "закрыть вкладку");
        Add(a, Ctrl, 'T', "новая вкладка"); Add(a, Ctrl, 'R', "обновить страницу"); Add(a, Ctrl, 'L', "адресная строка");
        Add(a, Ctrl, 'B', "жирный шрифт"); Add(a, Ctrl, 'I', "курсив"); Add(a, Ctrl, 'U', "подчёркивание");
        Add(a, Ctrl | Shift, 'T', "вернуть закрытую вкладку"); Add(a, Ctrl | Shift, 'V', "вставить без форматирования");
        Add(a, Ctrl | Shift, 'N', "новая папка или окно инкогнито");
        Add(a, Ctrl, 0x09, "следующая вкладка"); Add(a, Ctrl | Shift, 0x09, "предыдущая вкладка");
        Add(a, Ctrl, 0x25, "на слово влево"); Add(a, Ctrl, 0x27, "на слово вправо");
        Add(a, Ctrl, 0x26, "на абзац вверх"); Add(a, Ctrl, 0x28, "на абзац вниз");
        Add(a, Ctrl | Shift, 0x25, "выделить слово слева"); Add(a, Ctrl | Shift, 0x27, "выделить слово справа");
        Add(a, Ctrl, 0x08, "стереть слово"); Add(a, Ctrl, 0x2E, "стереть слово справа");
        Add(a, Ctrl, 0x24, "в начало документа"); Add(a, Ctrl, 0x23, "в конец документа");
        Add(a, Alt, 0x25, "«Назад» в браузере и Проводнике"); Add(a, Alt, 0x27, "«Вперёд» в браузере и Проводнике");
        Add(a, Alt, 0x26, "на папку выше в Проводнике"); Add(a, Ctrl, 0x20, "автодополнение в редакторах");
        Add(a, Ctrl, 0xBB, "увеличить масштаб"); Add(a, Ctrl, 0xBD, "уменьшить масштаб"); Add(a, Ctrl, 0x30, "обычный масштаб");
        for (int i = 1; i <= 9; i++) Add(a, Ctrl, 0x30 + i, i + "-я вкладка в браузере");
        for (int vk = 0x70; vk <= 0x7B; vk++) Add(a, 0, vk, "F" + (vk - 0x6F) + " в программах (F1 — справка, F2 — переименовать, F5 — обновить…)");
        Add(a, Shift, 0x25, "выделение текста"); Add(a, Shift, 0x27, "выделение текста");
        Add(a, Shift, 0x26, "выделение текста"); Add(a, Shift, 0x28, "выделение текста");
    }

    /* Проверка сочетания: 0 — можно, 1 — можно, но предупреждаем, 2 — нельзя.
       Ограничиваемся тем, что действительно мешает: без модификатора клавиша перестанет печатать,
       а занятое другой программой просто не сработает. */
    public static int Check(Combo c, string action, out string message)
    {
        Known();
        message = "";
        if (c.Empty) return 2;
        bool plainKey = c.Mods == 0 || c.Mods == Shift;
        bool special = c.Vk >= 0x70 && c.Vk <= 0x87 || c.Vk == 0x13 || c.Vk == 0x91 || c.Vk >= 0xAD && c.Vk <= 0xB3;
        if (plainKey && !special)
        {
            message = c.Mods == 0 ? "Добавьте Ctrl, Alt или Win — одна клавиша перестанет работать во всех программах."
                                  : "Shift с этой клавишей нужен для набора текста — добавьте Ctrl, Alt или Win.";
            return 2;
        }
        string what;
        bool windows = system.TryGetValue(c.Key, out what);
        if (!Free(c))
        {
            message = windows ? "Это сочетание Windows держит за собой: " + what + ". Сочетание не сработает — выберите другое."
                              : "Сочетание уже занято другой программой — оно не сработает. Выберите другое.";
            return 2;
        }
        string other = ActionOf(c);
        string moved = other != null && other != action ? " Сейчас оно у «" + Name(other) + "» — там его не станет." : "";
        if (windows)
        {
            message = "Это сочетание использует Windows: " + what + ". Если назначить его здесь, оно перестанет делать это в Windows." + moved;
            return 1;
        }
        if (apps.TryGetValue(c.Key, out what))
        {
            message = "Так во многих программах: " + what + ". Если назначить, в программах оно перестанет это делать — будет управлять музыкой." + moved;
            return 1;
        }
        if (moved.Length > 0) { message = moved.Trim(); return 1; }
        message = "Сочетание свободно.";
        return 0;
    }

    // ---------- окно, где нажимают сочетание ----------
    /* Клавиши ловим низкоуровневым перехватчиком, пока окно активно: так приходят и сочетания с Win, и те,
       что уже назначены, — Windows их не выполняет, пока вы выбираете. */
    public static bool Capture(Window ownerWindow, string action)
    {
        bool saved = false;
        Window d = CaptureWindow(ownerWindow, action, () => saved = true);
        var grab = new KeyGrab(d, (Action<Combo>)d.Tag);
        d.Activated += (s, e) => grab.Active = true;
        d.Deactivated += (s, e) => grab.Active = false;
        d.Closed += (s, e) => grab.Dispose();
        try { d.ShowDialog(); }
        finally { grab.Dispose(); }
        return saved;
    }

    // само окно; в Tag — что делать с нажатым сочетанием
    internal static Window CaptureWindow(Window ownerWindow, string action, Action saved)
    {
        Combo current = Get(action), picked = new Combo();
        Brush warn = Ui.Brush(255, 0xFF, 0xB8, 0x4D), bad = Ui.Brush(255, 0xFF, 0x6B, 0x6B), good = Ui.Brush(255, 0x7C, 0xD9, 0x92);

        Window d = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false, Topmost = true, Background = Ui.Brush(255, 0x22, 0x24, 0x2C), Title = "Сочетание клавиш",
            WindowStartupLocation = WindowStartupLocation.CenterScreen, BorderBrush = Ui.Brush(255, 0x5A, 0x5D, 0x6A), BorderThickness = new Thickness(1)
        };
        if (ownerWindow != null && ownerWindow.IsVisible) { d.Owner = ownerWindow; d.WindowStartupLocation = WindowStartupLocation.CenterOwner; }

        StackPanel p = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Width = 380 };
        TextBlock title = Ui.Label("Сочетание: «" + Name(action) + "»", 15, Ui.White, FontWeights.SemiBold, Ui.Text);
        TextBlock hint = Ui.Label("Нажмите клавиши вместе, например Ctrl+Alt+→. Работает везде, даже когда окно скрыто. Esc — отмена.", 12, Ui.Dim, FontWeights.Normal, Ui.Text);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 6, 0, 14);
        TextBlock keys = Ui.Label(current.Empty ? "…" : Text(current), 22, Ui.White, FontWeights.SemiBold, Ui.Text);
        keys.HorizontalAlignment = HorizontalAlignment.Center;
        Border box = new Border
        {
            Child = keys, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 12, 12, 12),
            Background = Ui.Brush(0x14, 255, 255, 255), BorderBrush = Ui.Brush(0x30, 255, 255, 255), BorderThickness = new Thickness(1)
        };
        TextBlock message = Ui.Label(current.Empty ? "" : "Сейчас назначено это сочетание.", 12, Ui.Faint, FontWeights.Normal, Ui.Text);
        message.TextWrapping = TextWrapping.Wrap;
        message.Margin = new Thickness(0, 10, 0, 16);
        message.MinHeight = 34;

        StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Border save = Button("Назначить", true), clear = Button("Убрать", false), cancel = Button("Отмена", false);
        Action<Border, bool> enable = (b, on) => { b.IsEnabled = on; b.Opacity = on ? 1 : 0.4; };
        enable(save, false);
        if (!current.Empty) buttons.Children.Add(clear);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        p.Children.Add(title); p.Children.Add(hint); p.Children.Add(box); p.Children.Add(message); p.Children.Add(buttons);
        d.Content = p;

        Action accept = () => { if (picked.Empty || !save.IsEnabled) return; Set(action, picked); saved(); d.Close(); };
        save.MouseLeftButtonUp += (s, e) => accept();
        cancel.MouseLeftButtonUp += (s, e) => d.Close();
        clear.MouseLeftButtonUp += (s, e) => { Set(action, new Combo()); saved(); d.Close(); };
        title.MouseLeftButtonDown += (s, e) => { try { d.DragMove(); } catch { } };

        Action<Combo> pressed = c =>
        {
            if (c.Mods == 0 && c.Vk == 0x1B) { d.Close(); return; }          // Esc — отмена
            if (c.Mods == 0 && c.Vk == 0x0D) { accept(); return; }           // Enter — назначить выбранное
            picked = c;
            keys.Text = Text(c);
            string text;
            int level = Check(c, action, out text);
            message.Text = text;
            message.Foreground = level == 0 ? good : level == 1 ? warn : bad;
            enable(save, level < 2);
        };

        d.Tag = pressed;
        return d;
    }

    static Border Button(string text, bool primary)
    {
        TextBlock t = Ui.Label(text, 13, primary ? Brushes.Black : Ui.White, FontWeights.SemiBold, Ui.Text);
        SolidColorBrush bg = primary ? Ui.Brush(255, 255, 255, 255) : Ui.Brush(0x1A, 255, 255, 255);
        Border b = new Border { Child = t, CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 7, 16, 8), Margin = new Thickness(8, 0, 0, 0), Background = bg, Cursor = Cursors.Hand };
        return b;
    }

    sealed class KeyGrab : IDisposable
    {
        readonly HookProc proc;
        IntPtr hook;
        readonly Window window;
        readonly Action<Combo> pressed;
        readonly HashSet<int> held = new HashSet<int>(), swallowed = new HashSet<int>();
        public volatile bool Active;

        public KeyGrab(Window w, Action<Combo> act)
        {
            window = w;
            pressed = act;
            proc = Proc;
            hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);   // WH_KEYBOARD_LL
            if (hook == IntPtr.Zero) Station.Log("сочетания клавиш: перехват клавиш не включился");
            /* без перехвата ловим обычным способом — сочетания с Win и уже назначенные тогда не поймать */
            if (hook == IntPtr.Zero) w.PreviewKeyDown += (s, e) =>
            {
                Key k = e.Key == Key.System ? e.SystemKey : e.Key;
                int vk = KeyInterop.VirtualKeyFromKey(k);
                if (IsModifier(vk)) return;
                e.Handled = true;
                pressed(new Combo(ModsNow(), vk));
            };
        }

        static bool IsModifier(int vk) { return vk >= 0x10 && vk <= 0x12 || vk >= 0xA0 && vk <= 0xA5 || vk == 0x5B || vk == 0x5C; }

        int ModsNow()
        {
            Func<int, bool> down = vk => held.Contains(vk) || (GetAsyncKeyState(vk) & 0x8000) != 0;
            int m = 0;
            if (down(0xA2) || down(0xA3)) m |= Ctrl;
            if (down(0xA4) || down(0xA5)) m |= Alt;
            if (down(0xA0) || down(0xA1)) m |= Shift;
            if (down(0x5B) || down(0x5C)) m |= Win;
            return m;
        }

        IntPtr Proc(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0)
            {
                int msg = w.ToInt32();
                int vk = Marshal.ReadInt32(l);
                bool downMsg = msg == 0x100 || msg == 0x104, upMsg = msg == 0x101 || msg == 0x105;
                if (upMsg)
                {
                    held.Remove(vk);
                    if (swallowed.Remove(vk)) return new IntPtr(1);   // отпускание того, что мы забрали, тоже не отдаём
                }
                else if (downMsg && Active)
                {
                    if (IsModifier(vk)) held.Add(vk);
                    else
                    {
                        Combo c = new Combo(ModsNow(), vk);
                        window.Dispatcher.BeginInvoke(new Action(() => pressed(c)));
                    }
                    swallowed.Add(vk);
                    return new IntPtr(1);
                }
            }
            return CallNextHookEx(hook, code, w, l);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
            Active = false;
        }
    }

    // ---------- Windows ----------
    const int NoRepeat = 0x4000;
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hwnd, int id, int mods, int vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
}
