param([int]$minW = 200, [int]$minH = 100, [int]$maxW = 900, [string]$out = 'D:\GlassDeck\cache\cap_any2.png')
$sig = @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public class CapAny2 {
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr p);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  public struct RECT { public int L, T, R, B; }
  delegate bool EnumProc(IntPtr h, IntPtr p);
  public static IntPtr last;
  public static string titles = "";
  public static IntPtr Pick(uint pid, int minW, int minH, int maxW) {
    IntPtr found = IntPtr.Zero;
    titles = "";
    EnumWindows((h, p) => {
      uint wpid; GetWindowThreadProcessId(h, out wpid);
      if (wpid != pid) return true;
      if (!IsWindowVisible(h)) return true;
      RECT r; GetWindowRect(h, out r);
      int w = r.R - r.L, hh = r.B - r.T;
      var t = new StringBuilder(512); GetWindowTextW(h, t, 512);
      titles += t.ToString() + " | " + w + "x" + hh + "\n";
      if (w >= minW && w <= maxW && hh >= minH && found == IntPtr.Zero) found = h;
      return true;
    }, IntPtr.Zero);
    last = found;
    return found;
  }
}
'@
Add-Type -TypeDefinition $sig
Add-Type -AssemblyName System.Drawing
$p = Get-Process GlassDeck | Select-Object -First 1
$h = [CapAny2]::Pick([uint32]$p.Id, $minW, $minH, $maxW)
Write-Output ([CapAny2]::titles)
if ($h -eq [IntPtr]::Zero) { 'no window matched'; exit 1 }
$r = New-Object CapAny2+RECT
[CapAny2]::GetWindowRect($h, [ref]$r) | Out-Null
$w = $r.R - $r.L; $hh = $r.B - $r.T
$bmp = New-Object System.Drawing.Bitmap $w, $hh
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[CapAny2]::PrintWindow($h, $hdc, 2) | Out-Null
$g.ReleaseHdc($hdc)
$g.Dispose()
$bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
"ok $w x $hh -> $out"
