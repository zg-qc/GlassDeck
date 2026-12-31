using System.Drawing;
using System.Windows.Forms;
using GlassDeck.Interop;

namespace GlassDeck.Core;

/// <summary>
/// 任务栏被藏起来以后，系统工作区仍然把任务栏那条高度让出来，于是最大化窗口、
/// 按工作区铺满的无边框全屏应用，底下总留一条空缝——就是“应用没法完全全屏”的来源。
/// 这里在“任务栏不占位”的模式下把主屏工作区扩成整块屏：任务栏藏着、Win 键唤出来，工作区都一样是整屏，
/// 全屏应用在任何时候都真正铺满；只有常驻模式（任务栏一直在）才换回原来的工作区。
///
/// 两条关键取舍：
/// 1. 扩满时不广播 WM_SETTINGCHANGE：一广播，资源管理器立刻按任务栏把工作区重新算回去
///    （实测 0.3 秒内就被改回原值），等于白做。静默改能一直保持，150ms 的定时器再兜一层自愈。
/// 2. 只动主屏：SPI_SETWORKAREA 按系统约定只作用于主显示器，副屏任务栏下面那条缝改不掉。
/// </summary>
public static class ShellWorkArea
{
    private static readonly object _lock = new();

    /// <summary>扩满之前的主屏工作区（物理像素）；null 表示现在没有扩</summary>
    private static Rectangle? _baseline;

    /// <summary>当前工作区是不是被我们扩成了整屏（自检用）</summary>
    public static bool IsExpanded
    {
        get { lock (_lock) return _baseline != null; }
    }

    /// <summary>
    /// 给界面度量 / 摆位用：扩满期间照样返回原来的工作区。
    /// 不这么做的话，Dock 的图标系数、面板和弹窗的居中位置都会因为工作区突然多出 60px 而整体挪一下。
    /// </summary>
    public static Rectangle For(Screen screen)
    {
        if (screen == null) return Rectangle.Empty;
        lock (_lock)
        {
            if (screen.Primary && _baseline is { } b) return b;
        }
        return screen.WorkingArea;
    }

    /// <summary>
    /// 每轮避让结束后同步一次。
    /// keepExpanded：当前模式是不是“任务栏不占位”（隐藏 / Win 唤出 / 鼠标靠近唤出），是就把主屏工作区保持整屏，
    /// 跟任务栏此刻露没露无关——Win 键唤出来的时候全屏也得是真全屏。
    /// primaryTray：主屏任务栏窗口的矩形，用来推算“任务栏占位时的工作区”和收拾上次强杀的残留。
    /// </summary>
    public static void Sync(bool keepExpanded, Rectangle? primaryTray)
    {
        var screen = Screen.PrimaryScreen;
        if (screen == null) return;
        if (!Read(out var cur)) return;

        var b = screen.Bounds;
        var full = Rectangle.FromLTRB(b.Left, b.Top, b.Right, b.Bottom);
        var trayOnBottom = primaryTray is { } tr && OnBottom(tr, b);

        lock (_lock)
        {
            if (keepExpanded)
            {
                if (_baseline == null)
                {
                    // 第一次扩之前的工作区就是“屏幕减任务栏”，留作还原目标。
                    // 上个进程可能被强杀在整屏上，这时按任务栏上沿反推原来的工作区，别把整屏当成原值。
                    if (cur == full && trayOnBottom) _baseline = Rectangle.FromLTRB(b.Left, b.Top, b.Right, primaryTray!.Value.Top);
                    else _baseline = cur;
                }

                if (cur != full) Write(full, false);   // 静默改：广播会被资源管理器改回去
                return;
            }

            if (_baseline is { } back)
            {
                _baseline = null;
                if (cur != back) Write(back, true);    // 还原时广播，最大化窗口跟着缩回来
                ConfigStore.Log("工作区：已退回任务栏占位时的大小");
                return;
            }

            // 没记账却停在整屏、任务栏又贴底露着：上次退出留下的残留，收回给任务栏让位
            if (cur == full && trayOnBottom)
            {
                Write(Rectangle.FromLTRB(b.Left, b.Top, b.Right, primaryTray!.Value.Top), true);
                ConfigStore.Log("工作区：收回上次退出残留的整屏");
            }
        }
    }

    /// <summary>主屏工作区现在是不是整块屏（撑窗口之前先看这一条，否则窗口会按半截工作区又被缩回去）</summary>
    public static bool IsPrimaryFullScreen()
    {
        var screen = Screen.PrimaryScreen;
        if (screen == null || !Read(out var cur)) return false;
        var b = screen.Bounds;
        return cur.Left == b.Left && cur.Top == b.Top && cur.Right == b.Right && cur.Bottom == b.Bottom;
    }

    /// <summary>退出 / 卸载 / 异常兜底：立刻把工作区还原，别把“工作区比屏幕大”留给用户</summary>
    public static void ReleaseAll()
    {
        lock (_lock)
        {
            if (_baseline is not { } back) return;
            Write(back, true);
            _baseline = null;
            ConfigStore.Log("工作区：已还原成任务栏占位时的大小");
        }
    }

    /// <summary>任务栏是不是贴底露着；自动隐藏的任务栏滑到屏幕外（Bottom 超出底边），这里把它排除掉</summary>
    private static bool OnBottom(Rectangle tray, Rectangle bounds)
    {
        if (Math.Abs(tray.Bottom - bounds.Bottom) > 2) return false;
        if (tray.Top <= bounds.Top + 8) return false;
        return true;
    }

    private static bool Read(out Rectangle r)
    {
        r = Rectangle.Empty;
        var rect = default(Native.RECT);
        if (!Native.SystemParametersInfo(Native.SPI_GETWORKAREA, 0, ref rect, 0)) return false;
        r = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        return true;
    }

    private static void Write(Rectangle r, bool broadcast)
    {
        var rect = new Native.RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
        Native.SystemParametersInfo(Native.SPI_SETWORKAREA, 0, ref rect, broadcast ? Native.SPIF_SENDCHANGE : 0);
    }
}
