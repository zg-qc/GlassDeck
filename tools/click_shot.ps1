param([int]$X = -1, [int]$Y = -1, [string]$Shot = "")
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$sig = @'
using System;
using System.Runtime.InteropServices;
public class M {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
}
'@
Add-Type -TypeDefinition $sig
try { [M]::SetProcessDpiAwarenessContext([IntPtr]-4) | Out-Null } catch { }
$p = Get-Process GlassDeck -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if ($p) {
    $r = New-Object M+RECT
    [M]::GetWindowRect($p.MainWindowHandle, [ref]$r) | Out-Null
    Write-Output ("rect=" + $r.Left + "," + $r.Top + "," + $r.Right + "," + $r.Bottom + " size=" + ($r.Right-$r.Left) + "x" + ($r.Bottom-$r.Top))
}
if ($X -ge 0 -and $Y -ge 0) {
    [M]::SetCursorPos($X, $Y) | Out-Null
    Start-Sleep -Milliseconds 120
    [M]::mouse_event(0x0002, 0, 0, 0, [IntPtr]::Zero)
    [M]::mouse_event(0x0004, 0, 0, 0, [IntPtr]::Zero)
    Write-Output ("clicked " + $X + "," + $Y)
    Start-Sleep -Milliseconds 700
}
if ($Shot) {
    $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $w = [int]$b.Width; $h = [int]$b.Height
    $bmp = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Left, $b.Top, 0, 0, (New-Object System.Drawing.Size $w, $h))
    $g.Dispose()
    $bmp.Save($Shot, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Output ("shot " + $Shot)
}
