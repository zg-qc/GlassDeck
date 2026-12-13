using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 全屏应用避让的是**系统任务栏**，不是 GlassDeck 自己的底部栏：
/// 前台独占全屏 / 无边框全屏时把系统任务栏藏起来；Win 键或临时热键呼出后停留一会儿，
/// 鼠标离开任务栏且仍在全屏中再收回去。退出全屏后恢复可见。
/// 判定与临时呼出都只读前台窗口和光标位置，不模拟鼠标键盘、不抢焦点。
/// </summary>
public static class TaskbarGuard
{
    private static Settings _cfg;
    private static DispatcherTimer _timer;
    private static bool _started;
    /// <summary>当前这些任务栏窗口是不是我们避让逻辑藏起来的（区别于用户手动用热键藏任务栏）</summary>
    private static readonly HashSet<IntPtr> _hiddenTrays = new();
    /// <summary>被 Win 键 / 临时热键呼出后，保持显示到这个时刻为止</summary>
    private static DateTime _revealedUntil = DateTime.MinValue;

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

        // 上次退出前若任务栏子窗口被隐藏过，启动时先把整棵任务栏树恢复显示，避免启动后只剩一条边框
        foreach (var tray in TrayWindows()) ShowTaskbarTree(tray);

        ConfigStore.Log("任务栏避让：已启动（全屏 / 普通桌面行为由设置项决定）");
    }

    /// <summary>Win 键或临时热键：把被避让藏起来的系统任务栏显出来，并留一段停留时间</summary>
    public static void RevealTemporary()
    {
        var delay = _cfg == null ? 900 : Math.Max(900, _cfg.Dock.AutoHideDelayMs);
        _revealedUntil = DateTime.Now.AddMilliseconds(delay);
        foreach (var tray in TrayWindows()) ShowTray(tray);
        ConfigStore.Log("任务栏避让：快捷键 / Win 键临时呼出");
    }

    private static void OnTick(object sender, EventArgs e)
    {
        try
        {
            if (Hotkeys.ManualTaskbarHidden) return;   // 用户用热键手动藏的，避让逻辑不抢

            var trays = TrayWindows();
            if (trays.Count == 0) return;

            var fullscreen = ForegroundIsFullscreen();
            var mode = fullscreen
                ? Math.Clamp(_cfg?.Taskbar.FullscreenMode ?? 1, 0, 2)
                : Math.Clamp(_cfg?.Taskbar.NormalMode ?? 0, 0, 2);

            // 0=常驻；1=隐藏，只靠 Win / 临时热键呼出；2=自动隐藏，鼠标靠近也呼出
            var keepHidden = mode != 0;
            var temporarilyShown = DateTime.Now < _revealedUntil;
            var hover = mode == 2 && CursorNearAny(trays);
            if (hover) _revealedUntil = DateTime.Now.AddSeconds(1.0);
            var shouldHide = keepHidden && !temporarilyShown && !hover;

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

    /// <summary>退出 / 崩溃兜底：把避让逻辑藏起来的系统任务栏恢复，不能留给用户看不见的任务栏</summary>
    public static void Restore()
    {
        foreach (var tray in _hiddenTrays) ShowTaskbarTree(tray);
        if (_hiddenTrays.Count > 0)
            ConfigStore.Log("任务栏避让：退出时已恢复系统任务栏");
        _hiddenTrays.Clear();
    }

    private static void HideTray(IntPtr tray)
    {
        if (!_hiddenTrays.Add(tray)) return;
        Native.ShowWindow(tray, Native.SW_HIDE);
        ConfigStore.Log("任务栏避让：前台全屏占用，已隐藏该显示器任务栏");
    }

    private static void ShowTray(IntPtr tray)
    {
        if (!_hiddenTrays.Remove(tray)) return;
        ShowTaskbarTree(tray);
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

    private static List<IntPtr> TrayWindows()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            var cls = ClassOf(h);
            if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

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
