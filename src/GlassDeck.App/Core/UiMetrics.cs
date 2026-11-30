using System.Windows.Forms;

namespace GlassDeck.Core;

/// <summary>
/// 分辨率自适应：同一套 DIP 尺寸在 1366×768 上偏大、在 2560×1440 / 4K 上偏小。
/// 这里按屏幕工作区（物理像素）算一个 0.8～1.6 的缩放系数，供面板与 Dock 共用。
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
    {
        if (screen == null) return 1.0;
        var wa = screen.WorkingArea;
        return ScaleFor(wa.Width, wa.Height);
    }

    public static int Px(int basePx, double scale, int min, int max)
        => Math.Clamp((int)Math.Round(basePx * scale), min, max);
}
