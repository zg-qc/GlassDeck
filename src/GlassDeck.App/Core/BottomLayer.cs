using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using GlassDeck.Interop;

namespace GlassDeck.Core;

/// <summary>
/// 把窗口压到 Z 序最底：只允许盖住桌面，不许盖住别的程序。
/// 只做一次 SetWindowPos(HWND_BOTTOM) 没用：WPF 每次定位（贴边、Show、拖一下）都走
/// HWND_NOTOPMOST，那一下就把窗口顶到普通窗口堆的最上面，看起来就是"不再锁最下层"。
/// 所以在 WM_WINDOWPOSCHANGING 里把这次改动改写成"放到最底"，从根上封住。
/// </summary>
internal static class BottomLayer
{
    /// <summary>
    /// 底栏这类"从不激活"的挂件：永远最底。
    /// </summary>
    public static void KeepAlways(Window win) => Attach(win, always: true);

    /// <summary>
    /// 主界面这类要收键盘的窗口：自己在前台时允许正常显示，
    /// 一旦别的程序切到前台就立刻沉底 —— 打开时看得见、用得上，用完不压别人。
    /// </summary>
    public static void KeepWhenInactive(Window win) => Attach(win, always: false);

    private static void Attach(Window win, bool always)
    {
        if (win == null) return;
        var helper = new WindowInteropHelper(win);
        if (helper.Handle != IntPtr.Zero) Attach(helper.Handle, always);
        else win.SourceInitialized += (_, _) =>
        {
            try { Attach(helper.Handle, always); } catch { }
        };
    }

    private static void Attach(IntPtr hwnd, bool always)
    {
        if (hwnd == IntPtr.Zero) return;
        var src = HwndSource.FromHwnd(hwnd);
        if (src == null) return;
        src.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            => Hook(h, msg, wParam, lParam, ref handled, always));
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled, bool always)
    {
        if (msg == Native.WM_ACTIVATE)
        {
            // WA_INACTIVE：失去前台就立刻沉底，别等下次定位
            var inactive = (wParam.ToInt64() & 0xFFFF) == 0;
            if (inactive) SendToBottom(hwnd);
            return IntPtr.Zero;
        }

        if (msg != Native.WM_WINDOWPOSCHANGING) return IntPtr.Zero;

        try
        {
            if (!always && Native.GetForegroundWindow() == hwnd) return IntPtr.Zero;

            var wp = Marshal.PtrToStructure<Native.WINDOWPOS>(lParam);
            if (wp.hwndInsertAfter == Native.HWND_BOTTOM) return IntPtr.Zero;

            wp.hwndInsertAfter = Native.HWND_BOTTOM;
            // 带 SWP_NOZORDER 时上面的改写不生效，得把这个标志去掉
            wp.flags &= ~Native.SWP_NOZORDER;
            Marshal.StructureToPtr(wp, lParam, false);
        }
        catch { }
        return IntPtr.Zero;
    }

    private static void SendToBottom(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return;
            Native.SetWindowPos(hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        catch { }
    }
}
