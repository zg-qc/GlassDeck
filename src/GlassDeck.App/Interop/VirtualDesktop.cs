using System.Runtime.InteropServices;

namespace GlassDeck.Interop;

/// <summary>
/// 让底栏在"每一个虚拟桌面"上都看得到。
/// 优先尝试 shell 内部的 IVirtualDesktopPinnedApps（真·固定）；拿不到就退化成
/// 每 800ms 用公开的 IVirtualDesktopManager 检测当前桌面，发现底栏落在别的桌面上就搬过来。
/// </summary>
internal static class VirtualDesktop
{
    // ---------- 公开接口：IVirtualDesktopManager（Win10 起就有，版本间稳定）----------
    [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
    private class VirtualDesktopManagerCoClass { }

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, out int onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
        [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }

    private static IVirtualDesktopManager _mgr;
    private static bool _mgrFailed;

    private static IVirtualDesktopManager Mgr()
    {
        if (_mgr != null || _mgrFailed) return _mgr;
        try { _mgr = (IVirtualDesktopManager)new VirtualDesktopManagerCoClass(); }
        catch { _mgrFailed = true; }
        return _mgr;
    }

    /// <summary>当前桌面 Id：拿桌面窗口（Progman）所在的桌面当"当前桌面"</summary>
    private static bool TryGetCurrentDesktopId(out Guid id)
    {
        id = Guid.Empty;
        var mgr = Mgr();
        if (mgr == null) return false;

        var progman = Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero && mgr.GetWindowDesktopId(progman, out id) == 0) return true;

        // 有的系统上 Progman 拿不到，用前台窗口兜底
        var fg = Native.GetForegroundWindow();
        return fg != IntPtr.Zero && mgr.GetWindowDesktopId(fg, out id) == 0;
    }

    private static Guid _lastCur;

    /// <summary>底栏不在当前桌面就搬过来；返回是否真的搬过</summary>
    public static bool FollowCurrentDesktop(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var mgr = Mgr();
        if (mgr == null) return false;
        if (!TryGetCurrentDesktopId(out var cur) || cur == Guid.Empty) return false;

        // 桌面没换就别动：否则某些系统上会每 800ms 搬一次、刷一次日志，底栏还跟着抖
        if (cur == _lastCur) return false;
        _lastCur = cur;

        if (mgr.GetWindowDesktopId(hwnd, out var mine) != 0) return false;
        if (mine == cur) return false;

        if (mgr.MoveWindowToDesktop(hwnd, ref cur) != 0) return false;
        // 搬完可能处于隐藏态：重新显形（不抢焦点），位置也再贴一次
        Native.ShowWindow(hwnd, Native.SW_SHOWNOACTIVATE);
        return true;
    }

    // ---------- 内部接口：IVirtualDesktopPinnedApps（能拿到就最省事）----------
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider10
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr obj);
    }

    [ComImport, Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239")]
    private class ImmersiveShell { }

    private static readonly Guid SID_VirtualDesktopPinnedApps = new("B5A399E7-1C87-46B8-88E9-FC5747B171BD");
    private static readonly Guid IID_VirtualDesktopPinnedApps = new("4CE81583-1A86-463C-9BEA-45A963F0A8E2");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PinWindowDelegate(IntPtr self, IntPtr hwnd);

    private static IntPtr _pinned;

    private static IntPtr GetPinnedApps()
    {
        if (_pinned != IntPtr.Zero) return _pinned;
        try
        {
            var shell = (IServiceProvider10)new ImmersiveShell();
            var sid = SID_VirtualDesktopPinnedApps;
            var iid = IID_VirtualDesktopPinnedApps;
            var hr = shell.QueryService(ref sid, ref iid, out var p);
            if (hr != 0 || p == IntPtr.Zero)
            {
                iid = SID_VirtualDesktopPinnedApps;
                hr = shell.QueryService(ref sid, ref iid, out p);
            }
            if (hr == 0 && p != IntPtr.Zero) _pinned = p;
        }
        catch { }
        return _pinned;
    }

    /// <summary>钉到所有桌面；新系统上这个内部接口常拿不到，失败就靠 FollowCurrentDesktop 兜底</summary>
    public static bool TryPinAllDesktops(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var p = GetPinnedApps();
        if (p == IntPtr.Zero) return false;
        try
        {
            var vtbl = Marshal.ReadIntPtr(p);
            var fn = Marshal.ReadIntPtr(vtbl, 7 * IntPtr.Size);   // 7 = PinWindow
            var pin = Marshal.GetDelegateForFunctionPointer<PinWindowDelegate>(fn);
            return pin(p, hwnd) == 0;
        }
        catch { return false; }
    }
}
