param(
  [string]$match = "GlassDeck",
  [string]$out   = "D:\GlassDeck\cache\win_cap.png",
  [uint32]$flags = 2
)
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public class Cap2 {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }

  public static List<string> _names = new List<string>();
  public static IntPtr _hit = IntPtr.Zero;
  public static void Scan(string m) {
    _names.Clear(); _hit = IntPtr.Zero;
    EnumWindows((h, l) => {
      var len = GetWindowTextLength(h);
      if (len > 0) {
        var sb = new StringBuilder(len + 1);
        GetWindowText(h, sb, len + 1);
        var t = sb.ToString();
        if (t.Contains(m)) {
          _names.Add(t);
          RECT r; GetWindowRect(h, out r);
          var w = r.R - r.L; var hh = r.B - r.T;
          if (_hit == IntPtr.Zero && w > 200 && hh > 200 && IsWindowVisible(h)) _hit = h;
        }
      }
      return true;
    }, IntPtr.Zero);
  }
}
'@
[Cap2]::Scan($match)
"windows: " + ($Cap2::_names -join " / ")
$h = [Cap2]::_hit
if ($h -eq [IntPtr]::Zero) { "no visible window matched"; exit 1 }
$r = New-Object Cap2+RECT
[Cap2]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.R - $r.L
$ht = $r.B - $r.T
$bmp = New-Object System.Drawing.Bitmap $w, $ht
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[Cap2]::PrintWindow($h, $hdc, $flags) | Out-Null
$g.ReleaseHdc($hdc)
$g.Dispose()
$bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
"ok $w x $ht -> $out"
