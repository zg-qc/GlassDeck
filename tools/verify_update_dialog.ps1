param([string]$Shot = "D:\GlassDeck\cache\v3.png")
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Text; using System.Collections.Generic;
public class W3 {
  public delegate bool EnumProc(IntPtr h, IntPtr lp);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr lp);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
  public static IntPtr FindPanel(uint pid) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, lp) => {
      uint p; GetWindowThreadProcessId(h, out p);
      if (p != pid || !IsWindowVisible(h)) return true;
      var t = new StringBuilder(256); GetWindowText(h, t, 256);
      if (t.ToString().StartsWith("GlassDeck")) { RECT rr; GetWindowRect(h, out rr); if (rr.Right - rr.Left > 900) { found = h; return false; } }
      return true;
    }, IntPtr.Zero);
    return found;
  }
  public static List<string> Dialogs(uint pid, int w, int h2) {
    var list = new List<string>();
    EnumWindows((h, lp) => {
      uint p; GetWindowThreadProcessId(h, out p);
      if (p != pid || !IsWindowVisible(h)) return true;
      var t = new StringBuilder(256); GetWindowText(h, t, 256);
      RECT r; GetWindowRect(h, out r);
      if (r.Right - r.Left < 800 || r.Bottom - r.Top < 400) { /* 弹窗一般小 */ }
      list.Add(t + "|" + r.Left + "," + r.Top + "," + r.Right + "," + r.Bottom);
      return true;
    }, IntPtr.Zero);
    return list;
  }
}
'@
try { [W3]::SetProcessDpiAwarenessContext([IntPtr]-4) | Out-Null } catch {}
$proc = Get-Process GlassDeck | Select-Object -First 1
$panel = [W3]::FindPanel([uint32]$proc.Id)
if ($panel -eq [IntPtr]::Zero) { Write-Output "no panel"; exit 1 }

$r = New-Object W3+RECT
[W3]::GetWindowRect($panel, [ref]$r) | Out-Null
Write-Output ("panel before " + $r.Left + "," + $r.Top)

# 先把可能开着的弹窗点掉（"稍后" 在 owner 中心下方约 +90）
$closeX = [int](($r.Left + $r.Right) / 2 + 90)
$closeY = [int](($r.Top + $r.Bottom) / 2 + 60)
[W3]::SetCursorPos($closeX, $closeY) | Out-Null; Start-Sleep -Milliseconds 100
[W3]::mouse_event(0x0002, 0, 0, 0, [IntPtr]::Zero); [W3]::mouse_event(0x0004, 0, 0, 0, [IntPtr]::Zero)
Start-Sleep -Milliseconds 500

# 把面板挪到屏幕左上角，便于分辨“屏幕居中”与“贴面板居中”
[W3]::SetWindowPos($panel, [IntPtr]::Zero, 60, 60, 0, 0, 0x0001 -bor 0x0004) | Out-Null
Start-Sleep -Milliseconds 700
[W3]::GetWindowRect($panel, [ref]$r) | Out-Null
Write-Output ("panel moved " + $r.Left + "," + $r.Top)

# 点 ⋯（按钮在面板右上，距右边约 74，距顶约 30）
[W3]::SetCursorPos($r.Right - 74, $r.Top + 30) | Out-Null
Start-Sleep -Milliseconds 120
[W3]::mouse_event(0x0002, 0, 0, 0, [IntPtr]::Zero); [W3]::mouse_event(0x0004, 0, 0, 0, [IntPtr]::Zero)
Start-Sleep -Milliseconds 600

# 菜单项顺序：重新识别 / 新建分组 / 检查更新 / 设置 → 下、下、回车
[System.Windows.Forms.SendKeys]::SendWait("{DOWN}{DOWN}{ENTER}")
Start-Sleep -Seconds 4

$dh = [W3]::Dialogs([uint32]$proc.Id)
Write-Output "windows:"
foreach ($d in $dh) { Write-Output $d }

$b = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bmp = New-Object System.Drawing.Bitmap ([int]$b.Width), ([int]$b.Height)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($b.Left, $b.Top, 0, 0, (New-Object System.Drawing.Size ([int]$b.Width), [int]$b.Height))
$g.Dispose(); $bmp.Save($Shot, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
Write-Output ("shot " + $Shot)
