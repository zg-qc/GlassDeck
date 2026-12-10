param([int]$X = 82, [int]$Y = 150, [string]$Out = "D:\GlassDeck\cache\panel111.png")

Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public class WinClick {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
    public delegate bool EnumProc(IntPtr h, IntPtr p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    public static IntPtr Find(string title) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, p) => {
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, 512);
            if (sb.ToString() == title && IsWindowVisible(h)) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
    public static void Click(IntPtr h, int x, int y) {
        IntPtr lp = (IntPtr)((y << 16) | (x & 0xFFFF));
        SendMessage(h, 0x0200, IntPtr.Zero, lp);              // WM_MOUSEMOVE
        SendMessage(h, 0x0201, (IntPtr)1, lp);                // WM_LBUTTONDOWN (MK_LBUTTON)
        SendMessage(h, 0x0202, IntPtr.Zero, lp);              // WM_LBUTTONUP
    }
}
'@

$h = [WinClick]::Find("GlassDeck 启动面板")
if ($h -eq [IntPtr]::Zero) { "not found" | Out-File ($Out + ".txt") -Encoding UTF8; exit 1 }

[WinClick]::Click($h, $X, $Y)
Start-Sleep -Milliseconds 600

$r = New-Object WinClick+RECT
[void][WinClick]::GetWindowRect($h, [ref]$r)
$w = $r.Right - $r.Left
$hh = $r.Bottom - $r.Top
$bmp = New-Object System.Drawing.Bitmap $w, $hh
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $w, $hh))
$g.Dispose()
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

$procs = (Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match 'Discord|QQ|WeGame|Steam$' } | Select-Object -ExpandProperty ProcessName) -join ','
"clicked $X,$Y  running=$procs" | Out-File ($Out + ".txt") -Encoding UTF8