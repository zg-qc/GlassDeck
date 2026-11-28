param(
  [string]$match = "GlassDeck Dock",
  [string]$out   = "D:\GlassDeck\cache\dock_cap.png",
  [int]$minW = 40,
  [int]$minH = 20
)
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public class Cap4 {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  public static List<string> Names = new List<string>();
  public static IntPtr Hit = IntPtr.Zero;
  public static void Scan(string m, int minW, int minH) {
    Names.Clear(); Hit = IntPtr.Zero;
    EnumWindows((h, l) => {
      var len = GetWindowTextLength(h);
      if (len > 0) {
        var sb = new StringBuilder(len + 1);
        GetWindowText(h, sb, len + 1);
        var t = sb.ToString();
        if (t.Contains(m)) {
          RECT r; GetWindowRect(h, out r);
          Names.Add("[" + t + "] " + (r.R-r.L) + "x" + (r.B-r.T));
          if (Hit == IntPtr.Zero && (r.R-r.L) >= minW && (r.B-r.T) >= minH && IsWindowVisible(h)) Hit = h;
        }
      }
      return true;
    }, IntPtr.Zero);
  }
}
'@
[Cap4]::Scan($match, $minW, $minH)
"windows: " + ([Cap4]::Names -join " / ")
$h = [Cap4]::Hit
if ($h -eq [IntPtr]::Zero) { "no visible window matched"; exit 1 }
$r = New-Object Cap4+RECT
[Cap4]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.R - $r.L
$ht = $r.B - $r.T
$bmp = New-Object System.Drawing.Bitmap $w, $ht
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[Cap4]::PrintWindow($h, $hdc, 2) | Out-Null
$g.ReleaseHdc($hdc)
$g.Dispose()
$bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
"ok $w x $ht -> $out"
