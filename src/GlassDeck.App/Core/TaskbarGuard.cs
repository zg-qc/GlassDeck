using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 全屏应用避让的是**系统任务栏**，不是 GlassDeck 自己的底部栏：
/// 前台独占全屏 / 无边框全屏时把系统任务栏藏起来；Win 键把任务栏唤出后就一直保持，
/// 再按一次 Win 键收起。退出全屏后恢复可见。
/// 判定与唤出都只读前台窗口和光标位置，不模拟鼠标键盘、不抢焦点。
/// </summary>
public static class TaskbarGuard
{
    private static Settings _cfg;
    private static DispatcherTimer _timer;
    private static bool _started;
    /// <summary>当前这些任务栏窗口是不是我们避让逻辑藏起来的（区别于用户手动用热键藏任务栏）</summary>
    private static readonly HashSet<IntPtr> _hiddenTrays = new();
    private static int? _taskbarHeight;
    /// <summary>Win 键唤出后钉住：保持显示，再按一次才收起</summary>
    private static bool _pinnedOpen;
    /// <summary>鼠标刚离开任务栏的一小段缓冲，避免贴边时来回闪</summary>
    private static DateTime _hoverUntil = DateTime.MinValue;

    public static void Start(Settings cfg)
    {
        _cfg = cfg;
        if (_started) return;
        _started = true;
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _timer.Tick += OnTick;
        _timer.Start();

        // 上次退出前若任务栏子窗口被隐藏过，启动时先把整棵任务栏树恢复显示并归位，
        // 避免只 ShowWindow 后窗口仍被 Windows 挪到屏幕外，主屏只剩一条残留线
        foreach (var tray in TrayWindows())
        {
            RecordHealthyHeight(tray);
            RestoreTrayRegion(tray);
            ShowTaskbarTree(tray);
        }

        ConfigStore.Log("任务栏避让：已启动（全屏 / 普通桌面行为由设置项决定）");
    }

    /// <summary>
    /// Win 键（或临时热键）：任务栏藏着的就唤出来并且一直保持，已经唤出来的再按一下收起。
    /// 不按时间自动收，什么时候收由用户再按一次决定。
    /// </summary>
    public static void ToggleReveal()
    {
        if (_cfg != null && !_cfg.Taskbar.AutoDetect)
        {
            var manual = Math.Clamp(_cfg.Taskbar.ManualMode, 0, 3);
            if (manual is 0 or 1)
            {
                ConfigStore.Log($"任务栏：当前手动模式 {manual}，不响应 Win 唤出");
                return;   // 常驻不需要唤出；纯隐藏模式不接受 Win / 热键唤出
            }
        }

        var trays = TrayWindows();
        if (trays.Count == 0)
        {
            ConfigStore.Log("任务栏：没找到任务栏窗口，本次按键跳过");
            return;
        }

        // 方向只看屏幕上到底露没露，不看 _pinnedOpen / _hiddenTrays 记账：
        // 这两个标志会被系统悄悄改掉（开始菜单开关、Explorer 重建任务栏都会重置窗口区域），
        // 一旦和画面脱钩就会出现“第一下 Win 没反应、第二下才生效”的空按。
        var anyVisible = false;
        foreach (var tray in trays)
            if (TrayReallyVisible(tray)) { anyVisible = true; break; }

        ConfigStore.Log($"任务栏：判定 模式={_cfg?.Taskbar.ManualMode} 自动={_cfg?.Taskbar.AutoDetect} 窗口={trays.Count} 可见={anyVisible} 钉住={_pinnedOpen}");

        if (!anyVisible)
        {
            _pinnedOpen = true;
            foreach (var tray in trays) EnsureShown(tray);
            ConfigStore.Log("任务栏：Win 键唤出，保持显示（再按一次收起）");
        }
        else
        {
            _pinnedOpen = false;
            if (ModeHidesNow())
            {
                foreach (var tray in trays) EnsureHidden(tray);
                ConfigStore.Log("任务栏：再按一次 Win 键，任务栏收起");
            }
            else
            {
                ConfigStore.Log("任务栏：再按一次 Win 键，但当前模式是常驻，保持显示");
            }
        }
    }

    /// <summary>自检用：说清现在藏了几个任务栏、Win 键是不是钉着的</summary>
    internal static string ProbeState() =>
        $"藏起 {_hiddenTrays.Count} 个 · 钉住={_pinnedOpen} · 该藏={ModeHidesNow()}";

    /// <summary>按当前状态判断任务栏此刻该不该藏（用来决定"收起"要不要真的动手）</summary>
    private static bool ModeHidesNow()
    {
        if (_cfg == null) return false;
        if (!_cfg.Taskbar.AutoDetect)
            return Math.Clamp(_cfg.Taskbar.ManualMode, 0, 3) != 0;

        var mode = ForegroundIsFullscreen()
            ? Math.Clamp(_cfg.Taskbar.FullscreenMode, 0, 2)
            : Math.Clamp(_cfg.Taskbar.NormalMode, 0, 2);
        return mode != 0;
    }

    /// <summary>自动识别开启时循环快捷键无效；关闭后在 Win 唤出 / 鼠标靠近之间互斥切换</summary>
    public static void CycleCurrentMode()
    {
        if (_cfg == null) return;
        if (_cfg.Taskbar.AutoDetect)
        {
            ConfigStore.Log("任务栏：自动识别开启，循环任务栏模式快捷键无效");
            return;
        }

        // 手动控制下：循环键只负责 Win 唤出 ↔ 鼠标靠近；常驻 / 隐藏由显示隐藏键负责
        var manual = Math.Clamp(_cfg.Taskbar.ManualMode, 0, 3);
        SetManualMode(manual == 3 ? 2 : 3);
    }

    /// <summary>手动控制下，显示/隐藏快捷键只在常驻和隐藏之间互斥切换；自动识别开启时无效</summary>
    public static void ToggleResidentHidden()
    {
        if (_cfg == null) return;
        if (_cfg.Taskbar.AutoDetect)
        {
            ConfigStore.Log("任务栏：自动识别开启，隐藏/显示任务栏快捷键无效");
            return;
        }

        var manual = Math.Clamp(_cfg.Taskbar.ManualMode, 0, 3);
        SetManualMode(manual == 1 ? 0 : 1);
    }

    private static void SetManualMode(int mode)
    {
        _cfg.Taskbar.ManualMode = Math.Clamp(mode, 0, 3);
        _pinnedOpen = false;   // 换模式时把"Win 键钉住"的状态清掉，按新模式重新判定
        ConfigStore.Save(_cfg);
        ConfigStore.Log($"任务栏手动模式：{ManualModeName(_cfg.Taskbar.ManualMode)}");
        ApplyManualMode();
    }

    private static string ManualModeName(int mode) => mode switch
    {
        0 => "常驻",
        1 => "隐藏",
        2 => "Win 唤出",
        3 => "鼠标靠近",
        _ => "未知"
    };

    /// <summary>手动热键显示任务栏后，也把可能被挪偏的任务栏窗口归位，避免主屏残留一条线</summary>
    public static void FixTrayPositions()
    {
        foreach (var tray in TrayWindows()) FixTrayPosition(tray);
    }

    private static void RecordHealthyHeight(IntPtr tray)
    {
        try
        {
            if (!Native.GetWindowRect(tray, out var r)) return;
            var b = System.Windows.Forms.Screen.FromHandle(tray).Bounds;
            var h = r.Bottom - r.Top;
            if (h is >= 36 and <= 64 && r.Right - r.Left >= 200 && Math.Abs(r.Bottom - b.Bottom) <= 2)
                _taskbarHeight = h;
        }
        catch { /* 高度取不到时用 48 兜底 */ }
    }

    private static Native.RECT NormalRect(IntPtr tray)
    {
        var b = System.Windows.Forms.Screen.FromHandle(tray).Bounds;
        var h = _taskbarHeight ?? 48;
        return new Native.RECT { Left = b.Left, Top = b.Bottom - h, Right = b.Right, Bottom = b.Bottom };
    }

    private static void FixTrayPosition(IntPtr tray)
    {
        try
        {
            var r = NormalRect(tray);
            Native.SetWindowPos(tray, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        catch { /* 归位失败不阻断避让逻辑 */ }
    }

    private static void HideTrayRegion(IntPtr tray)
    {
        try
        {
            RecordHealthyHeight(tray);
            // 空区域只裁剪绘制和命中测试，不把 WS_VISIBLE 置 false，XAML 岛不会被系统销毁重排
            var empty = Native.CreateRectRgn(0, 0, 0, 0);
            Native.SetWindowRgn(tray, empty, true);
        }
        catch { /* 区域裁剪失败不阻断避让逻辑 */ }
    }

    private static void RestoreTrayRegion(IntPtr tray)
    {
        try
        {
            Native.SetWindowRgn(tray, IntPtr.Zero, true);
            FixTrayPosition(tray);
        }
        catch { /* 恢复区域失败不阻断避让逻辑 */ }
    }

    private static void OnTick(object sender, EventArgs e)
    {
        try
        {
            if (_cfg != null && !_cfg.Taskbar.AutoDetect)
            {
                ApplyManualMode();   // 关闭自动识别后，由常驻 / 隐藏 / Win 唤出 / 鼠标靠近四种互斥模式接管
                return;
            }

            var trays = TrayWindows();
            if (trays.Count == 0) return;

            var fullscreen = ForegroundIsFullscreen();
            var mode = fullscreen
                ? Math.Clamp(_cfg?.Taskbar.FullscreenMode ?? 1, 0, 2)
                : Math.Clamp(_cfg?.Taskbar.NormalMode ?? 0, 0, 2);

            // 0=常驻；1=隐藏，靠 Win / 热键唤出；2=自动隐藏，鼠标靠近或 Win / 热键唤出
            var keepHidden = mode != 0;
            var hoverNow = mode == 2 && CursorNearAny(trays);
            if (hoverNow) _hoverUntil = DateTime.Now.AddSeconds(0.8);
            var hovering = DateTime.Now < _hoverUntil;
            var shouldHide = keepHidden && !_pinnedOpen && !hovering;

            // 主副屏任务栏必须同步：同一模式下所有显示器的任务栏一起显示或隐藏
            foreach (var tray in trays)
            {
                if (shouldHide) HideTray(tray);
                else ShowTray(tray);
            }
        }
        catch (Exception ex)
        {
            ConfigStore.Log("任务栏避让异常：" + ex.Message);
        }
    }

    private static void ApplyManualMode()
    {
        var trays = TrayWindows();
        if (trays.Count == 0) return;

        // 0=常驻；1=纯隐藏；2=Win / 热键唤出（再按收起）；3=鼠标靠近或 Win / 热键唤出
        var mode = _cfg == null ? 0 : Math.Clamp(_cfg.Taskbar.ManualMode, 0, 3);
        var hoverNow = mode == 3 && CursorNearAny(trays);
        if (hoverNow) _hoverUntil = DateTime.Now.AddSeconds(0.8);
        var hovering = DateTime.Now < _hoverUntil;

        var shouldHide = mode switch
        {
            1 => !_pinnedOpen,
            2 => !_pinnedOpen,
            3 => !_pinnedOpen && !hovering,
            _ => false
        };

        foreach (var tray in trays)
        {
            if (shouldHide) HideTray(tray);
            else ShowTray(tray);
        }
    }

    /// <summary>退出 / 崩溃兜底：把避让逻辑藏起来的系统任务栏恢复，不能留给用户看不见的任务栏</summary>
    public static void Restore()
    {
        foreach (var tray in _hiddenTrays)
        {
            RestoreTrayRegion(tray);
            ShowTaskbarTree(tray);
        }
        if (_hiddenTrays.Count > 0)
            ConfigStore.Log("任务栏避让：退出时已恢复系统任务栏");
        _hiddenTrays.Clear();
    }

    /// <summary>
    /// 该藏就藏：记账里没有它，或者记账说藏着但屏幕其实露着（区域被系统清掉了），都要补一刀。
    /// 以前是“已在集合里就直接 return”，结果是系统把区域改回来之后永远修不回去。
    /// </summary>
    private static void HideTray(IntPtr tray)
    {
        if (_hiddenTrays.Add(tray))
        {
            HideTrayRegion(tray);
            ConfigStore.Log("任务栏避让：前台全屏占用，已隐藏该显示器任务栏");
            return;
        }
        if (TrayReallyVisible(tray)) HideTrayRegion(tray);   // 静默自愈，不刷日志
    }

    /// <summary>该露就露：记账里没有它但屏幕确实被裁没了，也要恢复回来</summary>
    private static void ShowTray(IntPtr tray)
    {
        if (_hiddenTrays.Remove(tray))
        {
            RestoreTrayRegion(tray);
            ShowTaskbarTree(tray);
            return;
        }
        if (!TrayReallyVisible(tray))
        {
            RestoreTrayRegion(tray);
            ShowTaskbarTree(tray);
        }
    }

    /// <summary>按目标状态无条件显隐一次（Win 键切换用，必须真的生效，不能空转）</summary>
    private static void EnsureShown(IntPtr tray)
    {
        _hiddenTrays.Remove(tray);
        RestoreTrayRegion(tray);
        ShowTaskbarTree(tray);

        // 前台若是无边框全屏窗口（浏览器全屏、播放器、WPS 全屏），光恢复区域任务栏还是压在它下面，
        // 用户按一下看不到任何变化就会再按一下。提一下 Z 序：先置顶、马上退回普通层，
        // 只把任务栏抬到普通窗口之上，不长期占着 TopMost。
        try
        {
            const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW;
            Native.SetWindowPos(tray, Native.HWND_TOPMOST, 0, 0, 0, 0, flags);
            Native.SetWindowPos(tray, Native.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
        }
        catch { /* 抬不起来不影响已经恢复的显示 */ }
    }

    private static void EnsureHidden(IntPtr tray)
    {
        _hiddenTrays.Add(tray);
        HideTrayRegion(tray);
    }

    /// <summary>
    /// 任务栏此刻在屏幕上到底露没露。隐藏靠的是把窗口区域裁成空区域（WS_VISIBLE 一直是 true），
    /// 所以单看 IsWindowVisible 分不出来，必须读窗口区域：
    /// GetWindowRgn 返回 0 = 窗口没有区域（整窗可见）；1 = NULLREGION（裁成空了）；
    /// 2/3 = 简单/复杂区域，再看外接矩形有没有面积。
    /// </summary>
    private static bool TrayReallyVisible(IntPtr tray)
    {
        try
        {
            if (!Native.IsWindowVisible(tray)) return false;

            var rgn = Native.CreateRectRgn(0, 0, 0, 0);
            try
            {
                var type = Native.GetWindowRgn(tray, rgn);
                if (type == 0) return true;    // 没有窗口区域 → 整窗渲染，算露着
                if (type == 1) return false;   // 空区域 → 被裁没了
                if (type < 0) return true;     // 判断不了就按露着处理，宁可不错藏

                Native.GetRgnBox(rgn, out var box);
                return (box.Right - box.Left) > 0 && (box.Bottom - box.Top) > 0;
            }
            finally { Native.DeleteObject(rgn); }
        }
        catch { return true; }
    }

    /// <summary>恢复任务栏时连子窗口一起显示并强制重绘：只 ShowWindow 顶层可能让 Windows 11 XAML 岛留在空白状态</summary>
    private static void ShowTaskbarTree(IntPtr root)
    {
        Native.ShowWindow(root, Native.SW_SHOWNA);
        EnumChildWindows(root, ShowChildTree, IntPtr.Zero);
        Native.RedrawWindow(root, IntPtr.Zero, IntPtr.Zero,
            Native.RDW_INVALIDATE | Native.RDW_UPDATENOW | Native.RDW_ALLCHILDREN);
    }

    private static bool ShowChildTree(IntPtr child, IntPtr lParam)
    {
        Native.ShowWindow(child, Native.SW_SHOWNA);
        Native.RedrawWindow(child, IntPtr.Zero, IntPtr.Zero,
            Native.RDW_INVALIDATE | Native.RDW_UPDATENOW | Native.RDW_ALLCHILDREN);
        EnumChildWindows(child, ShowChildTree, IntPtr.Zero);
        return true;
    }

    private static bool CursorNearAny(List<IntPtr> trays)
    {
        if (!Native.GetCursorPos(out var pt)) return false;
        const int edge = 12;   // 隐藏后任务栏贴边即可触发，不用正好压在原矩形上
        foreach (var h in trays)
        {
            if (!Native.GetWindowRect(h, out var r)) continue;
            if (pt.X >= r.Left - edge && pt.X <= r.Right + edge &&
                pt.Y >= r.Top - edge && pt.Y <= r.Bottom + edge) return true;
        }
        return false;
    }

    /// <summary>前台窗口是否铺满所在显示器（独占全屏或无边框窗口化全屏都算）；自己进程、桌面外壳和普通最大化窗口不算</summary>
    private static bool ForegroundIsFullscreen()
    {
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;

        Native.GetWindowThreadProcessId(fg, out var pid);
        if (pid == Native.GetCurrentProcessId()) return false;

        var sb = new StringBuilder(256);
        Native.GetClassName(fg, sb, sb.Capacity);
        var cls = sb.ToString();
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        // 普通最大化窗口仍保留标题栏 / 边框避让，不能因为铺满工作区就当成游戏全屏
        if (Native.IsZoomed(fg)) return false;

        var style = Native.GetWindowLongPtr(fg, Native.GWL_STYLE).ToInt64();
        if ((style & Native.WS_CAPTION) != 0) return false;

        if (!Native.GetWindowRect(fg, out var r)) return false;
        if (r.Right - r.Left < 100 || r.Bottom - r.Top < 100) return false;

        var screen = System.Windows.Forms.Screen.FromHandle(fg);
        if (screen == null) return false;
        var b = screen.Bounds;
        const int tol = 8;
        return r.Left <= b.Left + tol && r.Top <= b.Top + tol
               && r.Right >= b.Right - tol && r.Bottom >= b.Bottom - tol;
    }

    /// <summary>
    /// 任务栏窗口列表。之前只靠 EnumWindows 每次现枚举：
    /// 开始菜单一开一合、任务栏 XAML 岛重建的那一瞬间，枚举会漏掉 Shell_TrayWnd 返回空列表，
    /// 于是这一次按键被判成“没找到任务栏窗口”直接跳过——用户看到的就是“第一下没用、第二下才动”。
    /// 现在顺序改成：先认缓存里还活着的句柄，再按类名直查主/副任务栏，最后枚举兜底补多屏。
    /// </summary>
    private static List<IntPtr> TrayWindows()
    {
        var list = new List<IntPtr>();

        foreach (var h in _trayCache)
            if (Native.IsWindow(h) && !list.Contains(h)) list.Add(h);

        AddTray(list, Native.FindWindow("Shell_TrayWnd", null));
        AddTray(list, Native.FindWindow("Shell_SecondaryTrayWnd", null));

        EnumWindows((h, _) =>
        {
            var cls = ClassOf(h);
            if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") AddTray(list, h);
            return true;
        }, IntPtr.Zero);

        if (list.Count > 0)
        {
            _trayCache.Clear();
            _trayCache.AddRange(list);
        }
        return list;
    }

    private static void AddTray(List<IntPtr> list, IntPtr h)
    {
        if (h == IntPtr.Zero || list.Contains(h)) return;
        list.Add(h);
    }

    /// <summary>上次解析到的任务栏句柄（只在窗口真的销毁后才失效）</summary>
    private static readonly List<IntPtr> _trayCache = new();

    private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);

    private static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(256);
        var n = GetClassName(h, sb, sb.Capacity);
        return n <= 0 ? "" : sb.ToString();
    }
}
