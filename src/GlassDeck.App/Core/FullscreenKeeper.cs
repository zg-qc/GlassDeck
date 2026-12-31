using System.Drawing;
using System.Windows.Forms;
using System.Text;
using GlassDeck.Interop;

namespace GlassDeck.Core;

/// <summary>
/// 锁屏再解锁、切用户来回、改分辨率之后，资源管理器会把主屏工作区重新算回“减掉任务栏”的高度，
/// 并按这个新工作区把最大化窗口缩回去；我们随后把工作区静默写回整屏（不广播），
/// 已经缩掉的窗口不会自己长回来——用户看到的就是“假全屏”：窗口是最大化的，底下却留一条缝。
///
/// 实测（自建最大化窗口）：最大化窗口被缩到 1020 之后，SetWindowPos 撑到整屏是有效的，
/// 窗口会回到 −9/−9 的整屏外框且仍保持最大化状态，不需要先还原再最大化（那样会闪）。
/// 所以这里在每轮避让之后顺手把主屏上没铺满的最大化窗口撑回去。
/// </summary>
public static class FullscreenKeeper
{
    /// <summary>同一个窗口这么短的时间内不重复撑，避免窗口自己重排时来回抖</summary>
    private static readonly Dictionary<IntPtr, DateTime> _lastFix = new();
    /// <summary>扫描节流：所有调用点（自动识别 / 手动模式）共用，350ms 一次就够跟上解锁后的重排</summary>
    private static DateTime _lastScan = DateTime.MinValue;
    private static DateTime _lastLog = DateTime.MinValue;

    /// <summary>
    /// 把主屏上“最大化但没铺满整屏”的窗口撑回整屏，返回处理了几个。
    /// 只在任务栏不占位的模式里调用：常驻模式下工作区本来就该少一条任务栏，窗口不铺满是正常的。
    /// </summary>
    public static int EnsurePrimaryMaximized()
    {
        var now = DateTime.Now;
        if ((now - _lastScan).TotalMilliseconds < 350) return 0;

        var screen = Screen.PrimaryScreen;
        if (screen == null) return 0;

        // 工作区还没回到整屏就先不动窗口：这时候撑上去，系统会按半截工作区把它再缩回来，白闪一下
        if (!ShellWorkArea.IsPrimaryFullScreen())
        {
            _lastScan = now;
            return 0;
        }

        _lastScan = now;
        var b = screen.Bounds;
        var me = Native.GetCurrentProcessId();
        var count = 0;

        Native.EnumWindows((h, _) =>
        {
            try
            {
                // 只看真最大化：图标化、隐藏、自己进程的窗口都不动
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || !Native.IsZoomed(h)) return true;

                Native.GetWindowThreadProcessId(h, out var pid);
                if (pid == 0 || pid == me) return true;

                var cls = ClassOf(h);
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

                if (!Native.GetWindowRect(h, out var r)) return true;
                var w = r.Right - r.Left;
                var hh = r.Bottom - r.Top;

                // 只收拾本来就铺满整宽的窗口：整宽说明它是在主屏上最大化的，
                // 而不是用户特意拖成“小窗但仍是最大化”的怪状态
                if (w < b.Width - 24) return true;
                if (hh >= b.Height - 2) return true;       // 已经铺满，不碰

                if (_lastFix.TryGetValue(h, out var t) && (now - t).TotalMilliseconds < 1500) return true;

                Native.SetWindowPos(h, IntPtr.Zero, b.Left, b.Top, b.Width, b.Height,
                    Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);
                _lastFix[h] = now;
                count++;
            }
            catch { /* 单个窗口处理失败不影响其它窗口 */ }
            return true;
        }, IntPtr.Zero);

        if (count > 0 && (now - _lastLog).TotalSeconds >= 5)
        {
            _lastLog = now;
            ConfigStore.Log($"全屏保持：把 {count} 个没铺满整屏的最大化窗口撑回整屏");
        }

        return count;
    }

    /// <summary>退出时清掉记账，下次启动重新算</summary>
    public static void Reset()
    {
        _lastFix.Clear();
        _lastScan = DateTime.MinValue;
    }

    private static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(256);
        var n = Native.GetClassName(h, sb, sb.Capacity);
        return n <= 0 ? "" : sb.ToString();
    }
}
