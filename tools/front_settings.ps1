Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class FShim {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
}
"@
$root = [System.Windows.Automation.AutomationElement]::RootElement
$kids = $root.FindAll([System.Windows.Automation.TreeScope]::Children,
    [System.Windows.Automation.Condition]::TrueCondition)
$found = $null
foreach ($k in $kids) {
    if ($k.Current.Name -like "*设置*") { $found = $k.Current.NativeWindowHandle; "win: $($k.Current.Name) hwnd=$found rect=$($k.Current.BoundingRectangle)" }
}
if ($null -eq $found) { "no settings window"; return }
$h = [IntPtr]$found
[FShim]::ShowWindow($h, 5) | Out-Null
[FShim]::SetWindowPos($h, [IntPtr](-1), 1440, 160, 460, 660, 0x0040) | Out-Null
[FShim]::SetForegroundWindow($h) | Out-Null
"foreground ok"
