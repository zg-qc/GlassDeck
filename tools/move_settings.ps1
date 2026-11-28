Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class WShim {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
  public delegate bool EnumProc(IntPtr h, IntPtr p);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, System.Text.StringBuilder sb, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
"@
$script:target = [IntPtr]::Zero
$procId = (Get-Process -Name GlassDeck).Id
$cb = [WShim+EnumProc]{
    param($h, $p)
    $sb = New-Object System.Text.StringBuilder 256
    [WShim]::GetWindowTextW($h, $sb, 256) | Out-Null
    $wpid = 0
    [WShim]::GetWindowThreadProcessId($h, [ref]$wpid) | Out-Null
    if ($wpid -eq $procId -and $sb.ToString() -like "*设置*") { $script:target = $h }
    return $true
}
[WShim]::EnumWindows($cb, [IntPtr]::Zero) | Out-Null
if ($script:target -eq [IntPtr]::Zero) { "no settings window"; return }
[WShim]::SetWindowPos($script:target, [IntPtr](-1), 1440, 200, 460, 640, 0x0040 -bor 0x0001) | Out-Null
"settings moved -> $($script:target)"
