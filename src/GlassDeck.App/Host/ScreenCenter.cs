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
    public static void Apply(Window win, Window reference)
    {
        try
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

            var wa = screen.WorkingArea;
            var left = wa.Left / sx;
            var top = wa.Top / sy;
            var width = wa.Width / sx;
            var height = wa.Height / sy;

            win.Left = left + (width - win.ActualWidth) / 2;
            win.Top = top + (height - win.ActualHeight) / 2;
        }
        catch { }
    }
}
