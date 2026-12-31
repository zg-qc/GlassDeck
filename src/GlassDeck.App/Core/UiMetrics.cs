using System;
using System.Windows.Forms;
using GlassDeck.Interop;

namespace GlassDeck.Core;

/// <summary>
/// 分辨率自适应：同一套 DIP 尺寸在 1366×768 上偏大、在 2560×1440 / 4K 上偏小。
/// 这里按屏幕工作区算一个 0.8～1.6 的缩放系数，供面板与 Dock 共用。
/// </summary>
public static class UiMetrics
{
    public static double ScaleFor(int workWidth, int workHeight)
    {
        if (workWidth <= 0 || workHeight <= 0) return 1.0;
        var ratio = Math.Min(workWidth / 1920.0, workHeight / 1080.0);
        return Math.Clamp(ratio, 0.8, 1.6);
    }

    public static double ScaleFor(Screen screen)
        => ScaleFor(screen, 1.0);

    /// <summary>
    /// 按屏幕算系数，dpiScale 是这块屏的缩放（125% = 1.25）。
    /// 必须先把工作区换算成 DIP 再算系数：WPF 的尺寸本身就是 DIP，会被系统再乘一次 DPI，
    /// 直接拿物理像素算等于把 DPI 放大两遍——125% 的那块屏上图标和高亮会比 100% 屏大一圈，
    /// 这就是"不同显示器大小下高亮大小异常"的来源。
    /// </summary>
    public static double ScaleFor(Screen screen, double dpiScale)
    {
        if (screen == null) return 1.0;
        // 任务栏藏起来时主屏工作区会被临时扩满，这里必须读“原工作区”，
        // 否则 Dock 的图标和高亮会在每次藏任务栏时变大一圈
        var wa = ShellWorkArea.For(screen);
        var d = dpiScale <= 0 ? 1.0 : dpiScale;
        return ScaleFor((int)Math.Round(wa.Width / d), (int)Math.Round(wa.Height / d));
    }

    /// <summary>某块显示器的缩放系数；取不到就当 100%</summary>
    public static double DpiScaleOf(Screen screen)
    {
        if (screen == null) return 1.0;
        try
        {
            var b = screen.Bounds;
            var mon = Native.MonitorFromPoint(
                new Native.POINT { X = b.Left + b.Width / 2, Y = b.Top + b.Height / 2 },
                Native.MONITOR_DEFAULTTONEAREST);
            if (mon != IntPtr.Zero &&
                Native.GetDpiForMonitor(mon, Native.MDT_EFFECTIVE_DPI, out var dx, out _) == 0 && dx > 0)
                return dx / 96.0;
        }
        catch { }
        return 1.0;
    }

    public static int Px(int basePx, double scale, int min, int max)
        => Math.Clamp((int)Math.Round(basePx * scale), min, max);
}
