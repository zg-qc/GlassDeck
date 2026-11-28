Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public class WheelShot {
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
}
"@
$h = [WheelShot]::FindWindow($null, "GlassDeck 启动面板")
if ($h -eq [IntPtr]::Zero) { "panel hwnd not found"; exit 1 }
# WM_MOUSEWHEEL=0x020A，delta=-120 向下滚，坐标用屏幕像素
$lp = [IntPtr]([int64](1000 -band 0xFFFF) -bor ([int64](500 -band 0xFFFF) -shl 16))
$w  = [IntPtr]([int64](0xFF88) -shl 16)   # -120 as unsigned short
for ($i=0; $i -lt 5; $i++) { [WheelShot]::PostMessage($h, 0x020A, $w, $lp) | Out-Null; Start-Sleep -Milliseconds 120 }
"wheel posted to $h"
