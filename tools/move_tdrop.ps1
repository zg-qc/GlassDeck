Add-Type @"
using System;using System.Runtime.InteropServices;
public class W3 { [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr a,int x,int y,int cx,int cy,uint f); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h); }
"@
[W3]::SetWindowPos([IntPtr]330086, [IntPtr](-1), 0, 0, 720, 620, 0x0040) | Out-Null; [W3]::SetForegroundWindow([IntPtr]330086) | Out-Null
