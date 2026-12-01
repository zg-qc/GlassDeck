using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GlassDeck.Host;

namespace GlassDeck.Core;

/// <summary>
/// 「钉在桌面上」的整块模糊底图：一次截整个虚拟桌面，之后面板/底栏无论怎么移动，
/// 都只是从这张图里换一块 Viewbox —— 背景永远跟着桌面、不跟着窗口平移，
/// 也不需要把窗口先变纯色（那样会"变黑"）。
/// </summary>
public sealed class ScreenBackdrop
{
    public BitmapSource Bitmap { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public double Sx { get; init; } = 1;
    public double Sy { get; init; } = 1;

    /// <summary>屏幕物理矩形 → 位图里的绝对矩形（ImageBrush.Viewbox 用）</summary>
    public Rect ViewFor(int x, int y, int w, int h)
    {
        if (Bitmap == null) return Rect.Empty;
        var vx = (x - X) * Sx;
        var vy = (y - Y) * Sy;
        var vw = Math.Max(1, w * Sx);
        var vh = Math.Max(1, h * Sy);
        // 夹在位图内，避免拖到屏幕外时出现黑块
        vx = Math.Min(Math.Max(0, vx), Math.Max(0, Bitmap.PixelWidth - 1));
        vy = Math.Min(Math.Max(0, vy), Math.Max(0, Bitmap.PixelHeight - 1));
        vw = Math.Min(vw, Bitmap.PixelWidth - vx);
        vh = Math.Min(vh, Bitmap.PixelHeight - vy);
        return new Rect(vx, vy, Math.Max(1, vw), Math.Max(1, vh));
    }

    /// <summary>生成一张按窗口矩形裁好的画刷</summary>
    public ImageBrush BrushFor(int x, int y, int w, int h)
    {
        return new ImageBrush(Bitmap)
        {
            Stretch = Stretch.Fill,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = ViewFor(x, y, w, h)
        };
    }

    /// <summary>只改已有画刷的 Viewbox（拖动时每帧调，开销≈0）</summary>
    public static bool Retarget(Brush brush, int x, int y, int w, int h, ScreenBackdrop bd)
    {
        if (brush is ImageBrush ib && bd != null && ib.ViewboxUnits == BrushMappingMode.Absolute)
        {
            ib.Viewbox = bd.ViewFor(x, y, w, h);
            return true;
        }
        return false;
    }
}

public static class BackdropService
{
    private static ScreenBackdrop _current;

    public static ScreenBackdrop Current => _current;

    /// <summary>截整个虚拟桌面（含副屏），1/4 缩放后两遍盒式模糊</summary>
    public static ScreenBackdrop Capture()
    {
        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
        // 二次屏常跑游戏，1/4 已经够糊；再用 radius 3 兜一层
        var bmp = MaterialService.SnapshotScaled(vs.X, vs.Y, vs.Width, vs.Height, 4, 3,
                                                 out var sx, out var sy);
        if (bmp == null) return null;

        _current = new ScreenBackdrop
        {
            Bitmap = bmp,
            X = vs.X,
            Y = vs.Y,
            Sx = sx,
            Sy = sy
        };
        return _current;
    }
}

/// <summary>
/// 壁纸/主题变了以后重建整屏底图。静止快照的代价是"换了壁纸还显示旧壁纸"，
/// 这里在系统广播外观变更时把我们的窗口先藏起来一帧、重截一次，再让各窗口换上新底图。
/// </summary>
public static class BackdropRefresh
{
    private static bool _busy;
    private static DispatcherTimer _debounce;

    /// <summary>防抖调度：换壁纸常常连着广播好几次</summary>
    public static void Schedule()
    {
        var app = Application.Current;
        if (app == null) return;
        app.Dispatcher.Invoke(() =>
        {
            _debounce ??= new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(700)
            };
            _debounce.Stop();
            _debounce.Tick -= OnTick;
            _debounce.Tick += OnTick;
            _debounce.Start();
        });
    }

    private static void OnTick(object sender, EventArgs e)
    {
        _debounce?.Stop();
        Rebuild();
    }

    private static void Rebuild()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var wins = new List<Window>();
            var app = Application.Current;
            if (app != null)
                foreach (Window w in app.Windows)
                    if (w.IsVisible) wins.Add(w);

            var olds = wins.Select(w => w.Opacity).ToArray();
            foreach (var w in wins) w.Opacity = 0;
            Pump(60);                      // 让合成器真的把窗口摘掉一帧，否则会截到自己
            var bd = BackdropService.Capture();
            for (var i = 0; i < wins.Count; i++) wins[i].Opacity = olds[i];

            foreach (var w in wins)
            {
                try
                {
                    switch (w)
                    {
                        case DockWindow d: d.ReloadBackdrop(bd); break;
                        case LauncherWindow l: l.ReloadBackdrop(bd); break;
                    }
                }
                catch (Exception ex) { ConfigStore.Log("换底图失败：" + ex.Message); }
            }
            ConfigStore.Log($"壁纸变化：底图已重建（{wins.Count} 个窗口）");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("重建底图失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>不卡 UI 的等待：转一会儿消息泵，让合成器把"窗口已隐藏"这一帧吃掉</summary>
    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(ms)
        };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }
}
