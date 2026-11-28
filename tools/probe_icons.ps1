$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$code = @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Collections.Generic;

public class IconProbe
{
    [ComImport, Guid("B3D83579-1E4F-4A16-A7AE-3A9C0E7B0B14"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int cx, cy; public SIZE(int w, int h) { cx = w; cy = h; } }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string name, IntPtr bc, [MarshalAs(UnmanagedType.IUnknown)] ref object riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int c, ref BITMAP pv);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFO bmi, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors0; }

    // 返回：宽、高、不透明像素占比、内容包围盒（相对整图）
    public static string Probe(string path, int px, string outPng)
    {
        object riid = typeof(IShellItemImageFactory).GUID;
        var factory = (IShellItemImageFactory)null;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref riid, out factory);
        IntPtr hbm = IntPtr.Zero;
        var hr = factory.GetImage(new SIZE(px, px), 0x1 | 0x4 | 0x100, out hbm); // ICONONLY|BIGGERSIZEOK|SCALEUP
        if (hr != 0 || hbm == IntPtr.Zero) return "FAIL hr=0x" + hr.ToString("X");

        var info = new BITMAP();
        GetObject(hbm, Marshal.SizeOf(typeof(BITMAP)), ref info);
        int w = info.bmWidth, h = info.bmHeight;

        var bmi = new BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
        bmi.bmiHeader.biWidth = w; bmi.bmiHeader.biHeight = -h;
        bmi.bmiHeader.biPlanes = 1; bmi.bmiHeader.biBitCount = 32; bmi.bmiHeader.biCompression = 0;
        bmi.bmiHeader.biSizeImage = (uint)(w * h * 4);

        var px32 = new byte[w * h * 4];
        var hdc = CreateCompatibleDC(IntPtr.Zero);
        SelectObject(hdc, hbm);
        var ok = GetDIBits(hdc, hbm, 0, (uint)h, px32, ref bmi, 0);
        DeleteDC(hdc);

        int minX = w, minY = h, maxX = -1, maxY = -1, opaque = 0, corner = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var a = px32[(y * w + x) * 4 + 3];
                if (a > 8)
                {
                    opaque++;
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
            }
        }
        corner = px32[(0 * w + 0) * 4 + 3];

        if (outPng != null)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            for (int y = 0; y < h; y++)
                Marshal.Copy(px32, y * w * 4, (IntPtr)((long)data.Scan0 + y * data.Stride), w * 4);
            bmp.UnlockBits(data);
            bmp.Save(outPng, ImageFormat.Png);
            bmp.Dispose();
        }

        DeleteObject(hbm);
        double cover = (double)opaque / (w * h);
        return string.Format("{0}x{1} cover={2:F2} bbox={3},{4}-{5},{6} corner_alpha={7}",
            w, h, cover, minX, minY, maxX, maxY, corner);
    }
}
'@

Add-Type -TypeDefinition $code -ReferencedAssemblies System.Drawing

$cfg = Get-Content 'D:\GlassDeck\userdata\layout.json' -Raw -Encoding UTF8 | ConvertFrom-Json
$outDir = 'D:\GlassDeck\cache\raw'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$i = 0
$lines = New-Object System.Collections.Generic.List[string]
foreach ($a in ($cfg.Apps | Where-Object { $_.Pinned })) {
    $i++
    $id = if ($a.Aumid) { "shell:AppsFolder\$($a.Aumid)" } else { $a.Path }
    $png = Join-Path $outDir ("{0:d2}_raw.png" -f $i)
    $r = $null
    try { $r = [IconProbe]::Probe($id, 104, $png) } catch { $r = "ERR " + $_.Exception.Message }
    $lines.Add(("{0:d2} {1,-34} {2}" -f $i, $a.Name, $r))
}
[IO.File]::WriteAllLines('D:\GlassDeck\cache\icon_probe.txt', $lines, (New-Object Text.UTF8Encoding $false))
