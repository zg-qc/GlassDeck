using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using GlassDeck.Interop;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;

namespace GlassDeck.Core;

/// <summary>
/// 玻璃材质：默认「静态快照毛玻璃」——只在创建/移动/换壁纸时截图并模糊一次，
/// 之后就是一张冻结位图，GPU 与 CPU 增量都≈0，不会和 Wallpaper Engine 抢显卡。
/// </summary>
public static class MaterialService
{
    public static BitmapSource Snapshot(int x, int y, int w, int h, int radius = 3)
    {
        if (w <= 0 || h <= 0) return null;
        try
        {
            using var full = new Bitmap(w, h, DrawingPixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(full))
            {
                g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h), CopyPixelOperation.SourceCopy);
            }

            // 先缩小再模糊：1000×100 的区域降到 1/4 分辨率，模糊开销降到 1/16，观感几乎无损
            var dw = Math.Max(8, w / 4);
            var dh = Math.Max(4, h / 4);
            using var small = new Bitmap(dw, dh, DrawingPixelFormat.Format32bppArgb);
            using (var g2 = Graphics.FromImage(small))
            {
                g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g2.DrawImage(full, 0, 0, dw, dh);
            }

            BoxBlur(small, radius);
            BoxBlur(small, radius);

            var hbm = small.GetHbitmap();
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(
                    hbm, IntPtr.Zero, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { Native.DeleteObject(hbm); }
        }
        catch (Exception ex)
        {
            ConfigStore.Log("材质快照失败：" + ex.Message);
            return null;
        }
    }

    /// <summary>截一块屏幕区域并缩放/模糊成"钉在桌面"的底图，返回位图与缩放比</summary>
    public static BitmapSource SnapshotScaled(int x, int y, int w, int h, int div, int radius,
                                              out double sx, out double sy)
    {
        sx = 1; sy = 1;
        if (w <= 0 || h <= 0) return null;
        div = Math.Max(1, div);
        try
        {
            using var full = new Bitmap(w, h, DrawingPixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(full))
                g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h), CopyPixelOperation.SourceCopy);

            var dw = Math.Max(8, (int)Math.Ceiling(w / (double)div));
            var dh = Math.Max(4, (int)Math.Ceiling(h / (double)div));
            using var small = new Bitmap(dw, dh, DrawingPixelFormat.Format32bppArgb);
            using (var g2 = Graphics.FromImage(small))
            {
                g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g2.DrawImage(full, 0, 0, dw, dh);
            }

            BoxBlur(small, radius);
            BoxBlur(small, radius);

            var hbm = small.GetHbitmap();
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(
                    hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                sx = dw / (double)w;
                sy = dh / (double)h;
                return src;
            }
            finally { Native.DeleteObject(hbm); }
        }
        catch (Exception ex)
        {
            ConfigStore.Log("整屏快照失败：" + ex.Message);
            return null;
        }
    }

    private static void BoxBlur(Bitmap bmp, int radius)
    {
        if (radius <= 0) return;
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, DrawingPixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var bytes = Math.Abs(stride) * bmp.Height;
            var buf = new byte[bytes];
            Marshal.Copy(data.Scan0, buf, 0, bytes);

            var tmp = new byte[bytes];
            var w = bmp.Width;
            var h = bmp.Height;

            // 水平
            for (var y = 0; y < h; y++)
            {
                var row = y * stride;
                for (var x = 0; x < w; x++)
                {
                    var sumB = 0; var sumG = 0; var sumR = 0; var sumA = 0; var n = 0;
                    for (var k = -radius; k <= radius; k++)
                    {
                        var xx = x + k;
                        if (xx < 0 || xx >= w) continue;
                        var o = row + xx * 4;
                        sumB += buf[o]; sumG += buf[o + 1]; sumR += buf[o + 2]; sumA += buf[o + 3];
                        n++;
                    }
                    var p = row + x * 4;
                    tmp[p] = (byte)(sumB / n); tmp[p + 1] = (byte)(sumG / n);
                    tmp[p + 2] = (byte)(sumR / n); tmp[p + 3] = (byte)(sumA / n);
                }
            }

            // 垂直
            for (var x = 0; x < w; x++)
            {
                for (var y = 0; y < h; y++)
                {
                    var sumB = 0; var sumG = 0; var sumR = 0; var sumA = 0; var n = 0;
                    for (var k = -radius; k <= radius; k++)
                    {
                        var yy = y + k;
                        if (yy < 0 || yy >= h) continue;
                        var o = yy * stride + x * 4;
                        sumB += tmp[o]; sumG += tmp[o + 1]; sumR += tmp[o + 2]; sumA += tmp[o + 3];
                        n++;
                    }
                    var p = y * stride + x * 4;
                    buf[p] = (byte)(sumB / n); buf[p + 1] = (byte)(sumG / n);
                    buf[p + 2] = (byte)(sumR / n); buf[p + 3] = (byte)(sumA / n);
                }
            }

            Marshal.Copy(buf, 0, data.Scan0, bytes);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}
