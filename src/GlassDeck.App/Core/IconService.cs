using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GlassDeck.Core;
using GlassDeck.Interop;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;

namespace GlassDeck.Core;

/// <summary>
/// 图标服务：拿真实 256px 图标 → 统一 squircle 蒙版 → 存 PNG 缓存 → 按需解码。
/// 关键纪律：只解码到实际显示需要的像素宽度，绝不常驻 256px 位图。
/// </summary>
public static class IconService
{
    private static readonly Dictionary<string, BitmapSource> MemCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> MemOrder = new();
    private const int MemLimit = 200;

    public static BitmapSource Get(string identity, int displayPx)
    {
        if (string.IsNullOrWhiteSpace(identity)) return null;

        // 尺寸按档取：拖图标大小滑块时每移动一格都是新尺寸，若按精确像素做键，
        // 每个刻度都要重新走一遍 Shell 抽图 + 逐像素归一化（98 个应用 = 一次几秒），
        // 这就是"改图标大小卡死"的根因。档位量化后相邻刻度直接命中内存/磁盘缓存。
        displayPx = Bucket(displayPx);
        var key = displayPx + "|" + identity;
        if (MemCache.TryGetValue(key, out var cached)) return cached;

        try
        {
            var cacheFile = CachePath(identity, displayPx);
            if (!File.Exists(cacheFile)) Build(identity, displayPx, cacheFile);
            var bmp = LoadFrozen(cacheFile, displayPx);
            Remember(key, bmp);
            return bmp;
        }
        catch (Exception ex)
        {
            ConfigStore.Log($"图标失败 [{identity}] {ex.Message}");
            return null;
        }
    }

    /// <summary>请求尺寸 → 档位（向上取整到常用档）。档位够用就行：显示时 WPF 还会按 DIP 缩一次</summary>
    private static int Bucket(int px)
    {
        if (px <= 64) return 64;
        if (px <= 96) return 96;
        if (px <= 128) return 128;
        if (px <= 160) return 160;
        if (px <= 192) return 192;
        if (px <= 256) return 256;
        return (int)(Math.Ceiling(px / 64.0) * 64);
    }

    private static void Remember(string key, BitmapSource bmp)
    {
        if (MemCache.ContainsKey(key)) return;
        MemCache[key] = bmp;
        MemOrder.Enqueue(key);
        while (MemOrder.Count > MemLimit)
        {
            var old = MemOrder.Dequeue();
            MemCache.Remove(old);
        }
    }

    private static string CachePath(string identity, int px)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("v6|" + identity + "|" + px)))[..24];
        return Path.Combine(ConfigStore.IconCacheDir, hash + ".png");
    }

    private static BitmapSource LoadFrozen(string file, int px)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.DecodePixelWidth = px;
        img.UriSource = new Uri(file);
        img.EndInit();
        img.Freeze();
        return img;
    }

    private static void Build(string identity, int px, string outFile)
    {
        using var raw = FetchRaw(identity, Math.Max(px, 64));
        if (raw == null) throw new InvalidOperationException("取不到图标");

        var probe = Describe(raw);
        ConfigStore.Log($"图标源 [{identity}] {probe}");

        var dump = Environment.GetEnvironmentVariable("GLASSDECK_DUMP_RAW");
        if (dump == "1")
        {
            try
            {
                var dumpDir = Path.Combine(ConfigStore.IconCacheDir, "raw");
                Directory.CreateDirectory(dumpDir);
                raw.Save(Path.Combine(dumpDir, Path.GetFileName(outFile)), ImageFormat.Png);
            }
            catch { /* 诊断用，失败无所谓 */ }
        }

        using var squared = Normalize(raw, px);
        squared.Save(outFile, ImageFormat.Png);
    }

    /// <summary>诊断用：源图尺寸、不透明占比、内容包围盒</summary>
    private static string Describe(Bitmap bmp)
    {
        var w = bmp.Width;
        var h = bmp.Height;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, DrawingPixelFormat.Format32bppArgb);
        var buf = new byte[Math.Abs(data.Stride) * h];
        Marshal.Copy(data.Scan0, buf, 0, buf.Length);
        var stride = Math.Abs(data.Stride);
        bmp.UnlockBits(data);

        var minX = w;
        var minY = h;
        var maxX = -1;
        var maxY = -1;
        var cover = 0;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (buf[y * stride + x * 4 + 3] <= 8) continue;
                cover++;
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
            }
        }
        var pct = (double)cover / (w * h);
        return $"{w}x{h} cover={pct:F2} bbox={minX},{minY}-{maxX},{maxY} cA={buf[3]}";
    }

    private static Bitmap FetchRaw(string identity, int px)
    {
        // 0) 这个 exe 自己没塞图标资源（Squirrel 的 Update.exe、Steam 游戏的 loader 之类）：
        //    Shell 只会给系统那张"空白通用程序"图，看着就是坏图标。
        //    去同一个目录里找一个真有图标的 exe 顶替（主程序一般跟目录同名 / 体积最大）。
        if (IconCountOfExe(identity) == 0)
        {
            var buddy = FindSiblingExeWithIcon(identity);
            if (buddy != null)
            {
                var alt = FromExeIcon(buddy, px);
                if (alt != null)
                {
                    ConfigStore.Log($"图标替补 [{identity}] ← {Path.GetFileName(buddy)}");
                    return alt;
                }
            }
        }

        // 1) 走 Shell 命名空间（支持 exe / .lnk / UWP 的 shell:AppsFolder\AUMID）
        foreach (var name in new[] { identity, identity.StartsWith("shell:") ? identity : null })
        {
            if (name == null) continue;
            try
            {
                var bmp = FromShellItem(name, px);
                if (bmp != null) return bmp;
            }
            catch { /* 继续尝试下一种 */ }
        }

        // 2) 回退：exe / 快捷方式按关联图标取
        var path = identity;
        if (path.StartsWith("shell:AppsFolder\\"))
            path = path["shell:AppsFolder\\".Length..];
        if (File.Exists(path))
        {
            var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon != null) return icon.ToBitmap();
        }
        return null;
    }

    /// <summary>这个 exe 里塞了几个图标资源：-1 = 不是可读 exe，0 = 没塞图标</summary>
    private static int IconCountOfExe(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return -1;
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return -1;
            if (!File.Exists(path)) return -1;
            return Native.ExtractIconEx(path, -1, null, null, 0);
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>
    /// 同一目录里挑一个"真有图标"的 exe 顶替这个没图标的：
    /// 先看有没有跟目录同名的（主程序通常如此），再看体积（主程序一般最大），
    /// 卸载器/崩溃上报/更新器这类噪音直接排除。
    /// </summary>
    private static string FindSiblingExeWithIcon(string exePath)
    {
        var dir = Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;

        var selfName = Path.GetFileName(exePath);
        var dirName = new DirectoryInfo(dir).Name;
        var noise = new[]
        {
            "unins", "uninstall", "crash", "unitycrashhandler", "crashpad", "updater",
            "update", "setup", "install", "helper", "installer", "notification"
        };

        string best = null;
        long bestScore = -1;
        foreach (var f in Directory.EnumerateFiles(dir, "*.exe"))
        {
            var name = Path.GetFileName(f);
            if (string.Equals(name, selfName, StringComparison.OrdinalIgnoreCase)) continue;

            var stem = Path.GetFileNameWithoutExtension(name);
            foreach (var n in noise)
            {
                if (stem.StartsWith(n, StringComparison.OrdinalIgnoreCase)) { stem = null; break; }
            }
            if (stem == null) continue;
            if (IconCountOfExe(f) <= 0) continue;

            long score = 0;
            if (string.Equals(stem, dirName, StringComparison.OrdinalIgnoreCase)) score += 1000;
            try { score += new FileInfo(f).Length / 65536; } catch { /* 拿不到大小就算了 */ }
            if (score > bestScore) { bestScore = score; best = f; }
        }
        return best;
    }

    /// <summary>按显示尺寸直接从 exe 里抽图标（比 Shell 的 32px 放大更清楚）</summary>
    private static Bitmap FromExeIcon(string path, int px)
    {
        try
        {
            IntPtr big = IntPtr.Zero;
            IntPtr small = IntPtr.Zero;
            var size = (uint)(Math.Min(256, Math.Max(16, px)) | (16 << 16));   // LOWORD=大图标，HIWORD=小图标
            var hr = Native.SHDefExtractIconW(path, 0, 0, out big, out small, size);
            if (small != IntPtr.Zero) Native.DestroyIcon(small);
            if (hr != 0 || big == IntPtr.Zero) return null;
            try
            {
                return FromIconHandle(big, px);
            }
            finally
            {
                Native.DestroyIcon(big);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>HICON → 32bpp 位图：画在透明 DIB 上，32 位图标的 alpha 能保住</summary>
    private static Bitmap FromIconHandle(IntPtr hIcon, int px)
    {
        var bmp = new Bitmap(px, px, DrawingPixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var hdc = g.GetHdc();
            try
            {
                Native.DrawIconEx(hdc, 0, 0, hIcon, px, px, 0, IntPtr.Zero, Native.DI_NORMAL);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        return bmp;
    }

    private static Bitmap FromShellItem(string parsingName, int px)
    {
        object obj = null;
        Native.SHCreateItemFromParsingName(parsingName, IntPtr.Zero,
            typeof(Native.IShellItemImageFactory).GUID, out obj);
        var factory = (Native.IShellItemImageFactory)obj;
        var hr = factory.GetImage(new Native.SIZE(px, px),
            Native.SIIGBF.ICONONLY | Native.SIIGBF.BIGGERSIZEOK | Native.SIIGBF.SCALEUP, out var hbm);
        if (hr != 0 || hbm == IntPtr.Zero) return null;
        try
        {
            return FromHBitmapWithAlpha(hbm);
        }
        finally
        {
            Native.DeleteObject(hbm);
        }
    }

    /// <summary>
    /// 直接从 DIB 读 32bpp 像素并反预乘。
    /// 原来用 Image.FromHbitmap 会丢掉 alpha 通道，透明区域变纯黑，
    /// 图标在玻璃底上就带一圈黑边（也是"黑底方块"的根因）。
    /// </summary>
    private static Bitmap FromHBitmapWithAlpha(IntPtr hbm)
    {
        var info = new Native.BITMAP();
        if (Native.GetObject(hbm, Marshal.SizeOf<Native.BITMAP>(), ref info) == 0) return null;

        var w = info.bmWidth;
        var h = info.bmHeight;
        if (w <= 0 || h <= 0) return null;

        var bmi = new Native.BITMAPINFO
        {
            bmiHeader = new Native.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,          // 负数 = 自上而下
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,       // BI_RGB
                biSizeImage = (uint)(w * h * 4)
            }
        };

        var pixels = new byte[w * h * 4];
        var hdc = Native.CreateCompatibleDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return null;
        try
        {
            Native.SelectObject(hdc, hbm);
            var got = Native.GetDIBits(hdc, hbm, 0, (uint)h, pixels, ref bmi, 0);
            if (got == 0) return null;
        }
        finally
        {
            Native.DeleteDC(hdc);
        }

        // Shell 给的是预乘 alpha：RGB 已经是 a/255 乘过的，直接贴图会偏暗发黑。
        // 对非全透明/全不透明像素做一次反预乘，边界就干净了。
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            if (a == 0)
            {
                pixels[i] = pixels[i + 1] = pixels[i + 2] = 0;
            }
            else if (a < 255)
            {
                pixels[i] = (byte)Math.Min(255, pixels[i] * 255 / a);
                pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] * 255 / a);
                pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] * 255 / a);
            }
        }

        var bmp = new Bitmap(w, h, DrawingPixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, DrawingPixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < h; y++)
                Marshal.Copy(pixels, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    /// <summary>
    /// 统一图标观感：
    /// 1) 清掉 alpha 极低的"淡底板"（很多快捷方式图标是"整幅半透明深色板 + 中间小图"，
    ///    底板 alpha 只有 13 左右，看着就是图标后面多出一块区域）；
    /// 2) 按可见内容算包围盒、裁掉多余留白；
    /// 3) 等比缩放进正方形画布（保留自身宽高比，不裁圆角、不加描边），
    ///    这样不同来源的图标在 Dock 里视觉尺寸一致。
    /// </summary>
    private static Bitmap Normalize(Bitmap src, int px)
    {
        var w = src.Width;
        var h = src.Height;
        var pixels = new byte[w * h * 4];
        var data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, DrawingPixelFormat.Format32bppArgb);
        var stride = Math.Abs(data.Stride);
        for (var y = 0; y < h; y++)
            Marshal.Copy(data.Scan0 + y * stride, pixels, y * w * 4, w * 4);
        src.UnlockBits(data);

        // 1) 清掉"淡的东西"：很多快捷方式/网页图标是"整幅画布带一圈 alpha 20~60 的淡边框
        //    + 中间一小块图案"，那圈边框在深色 Dock 上就是图标后面多出来的那块区域，
        //    也正是"图标大小不一"的来源。alpha 低于 90 一律当背景，正常图标的
        //    抗锯齿边缘最多损失 1px，肉眼无感。
        const byte Cut = 90;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] < Cut) pixels[i] = 0;
        }

        // 2) 可见内容包围盒
        var minX = w;
        var minY = h;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (pixels[(y * w + x) * 4 + 3] < Cut) continue;
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
            }
        }
        if (maxX < minX || maxY < minY) return ScaleIntoCanvas(src, px); // 全透明，退回原样
        var cw = maxX - minX + 1;
        var ch = maxY - minY + 1;

        using var clean = new Bitmap(w, h, DrawingPixelFormat.Format32bppArgb);
        var dstData = clean.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, DrawingPixelFormat.Format32bppArgb);
        var dstStride = Math.Abs(dstData.Stride);
        for (var y = 0; y < h; y++)
            Marshal.Copy(pixels, y * w * 4, dstData.Scan0 + y * dstStride, w * 4);
        clean.UnlockBits(dstData);

        using var crop = clean.Clone(new Rectangle(minX, minY, cw, ch), DrawingPixelFormat.Format32bppArgb);
        return ScaleIntoCanvas(crop, px);
    }

    /// <summary>等比缩放到 px×px 画布，四周留 4% 呼吸位，居中，透明底</summary>
    private static Bitmap ScaleIntoCanvas(Bitmap src, int px)
    {
        var canvas = new Bitmap(px, px, DrawingPixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(canvas);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingMode = CompositingMode.SourceOver;
        g.Clear(System.Drawing.Color.Transparent);

        var pad = Math.Max(1, (int)Math.Round(px * 0.04));
        var box = px - pad * 2;
        var ratio = Math.Min((double)box / src.Width, (double)box / src.Height);
        var dw = Math.Max(1, (int)Math.Round(src.Width * ratio));
        var dh = Math.Max(1, (int)Math.Round(src.Height * ratio));
        var dx = (px - dw) / 2;
        var dy = (px - dh) / 2;

        // 实心方形图标切圆角（22%），圆形/自带圆角/宽扁图标保持原样
        var round = LooksSquare(src);
        if (round)
        {
            var radius = Math.Max(3, (int)Math.Round(Math.Min(dw, dh) * 0.22));
            using var path = RoundedPath(new Rectangle(dx, dy, dw, dh), radius);
            g.SetClip(path, CombineMode.Replace);
        }

        g.DrawImage(src, new Rectangle(dx, dy, dw, dh),
            new Rectangle(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);

        if (round) g.ResetClip();
        return canvas;
    }

    /// <summary>
    /// 判断这张图标是不是"实心方形"。是的话给它切圆角，统一成 GlassBoard 那种 squircle 观感；
    /// 本来就是圆形 / 自带透明圆角 / 宽扁的图标保持原样，避免二次裁切。
    /// </summary>
    private static bool LooksSquare(Bitmap src)
    {
        var w = src.Width;
        var h = src.Height;
        if (w < 6 || h < 6) return false;

        // 宽高比接近 1
        var ratio = (double)Math.Min(w, h) / Math.Max(w, h);
        if (ratio < 0.86) return false;

        // 四个角必须是不透明的，才说明这是一整块方形实心图
        var inset = Math.Max(2, (int)Math.Round(Math.Min(w, h) * 0.06));
        var pts = new[]
        {
            new Point(inset, inset),
            new Point(w - 1 - inset, inset),
            new Point(inset, h - 1 - inset),
            new Point(w - 1 - inset, h - 1 - inset)
        };
        var data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, DrawingPixelFormat.Format32bppArgb);
        var stride = Math.Abs(data.Stride);
        try
        {
            foreach (var p in pts)
            {
                var a = Marshal.ReadByte(data.Scan0, p.Y * stride + p.X * 4 + 3);
                if (a < 110) return false;
            }
        }
        finally
        {
            src.UnlockBits(data);
        }
        return true;
    }

    private static GraphicsPath RoundedPath(Rectangle r, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

}
