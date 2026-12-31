using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GlassDeck.Host;

/// <summary>
/// 把弹窗摆到「它所在那块屏幕」的正中间。
/// 之前是贴父窗口居中：面板在副屏、或者面板本身偏下时，弹窗也跟着偏，看起来像没对齐。
/// 这里先取父窗口所在的显示器，再把 WorkingArea（像素）按该窗口的 DPI 换算成 WPF 单位。
/// </summary>
internal static class ScreenCenter
{
    /// <summary>父窗口所在那块屏的工作区（WPF 逻辑单位）；没有父窗口时用主屏</summary>
    public static Rect WorkArea(Window reference)
    {
        var sx = 1.0;
        var sy = 1.0;
        var screen = System.Windows.Forms.Screen.PrimaryScreen;

        if (reference != null)
        {
            var dpi = VisualTreeHelper.GetDpi(reference);
            sx = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
            sy = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;

            var handle = new WindowInteropHelper(reference).Handle;
            if (handle != IntPtr.Zero) screen = System.Windows.Forms.Screen.FromHandle(handle);
        }

        var wa = Core.ShellWorkArea.For(screen);
        return new Rect(wa.Left / sx, wa.Top / sy, wa.Width / sx, wa.Height / sy);
    }

    public static void Apply(Window win, Window reference)
    {
        try
        {
            var wa = WorkArea(reference);
            var w = win.ActualWidth > 0 ? win.ActualWidth : win.Width;
            var h = win.ActualHeight > 0 ? win.ActualHeight : win.Height;

            // 比屏幕还大就贴左上角，别算出负数坐标把标题和按钮顶到屏幕外
            var maxLeft = Math.Max(wa.Left, wa.Right - w);
            var maxTop = Math.Max(wa.Top, wa.Bottom - h);
            win.Left = Math.Clamp(wa.Left + (wa.Width - w) / 2, wa.Left, maxLeft);
            win.Top = Math.Clamp(wa.Top + (wa.Height - h) / 2, wa.Top, maxTop);
        }
        catch { }
    }
}
