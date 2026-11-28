Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Drg4 {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  public static void Click(int x,int y) {
    SetCursorPos(x,y); System.Threading.Thread.Sleep(180);
    mouse_event(0x0002,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(90);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);
  }
  public static void Drag(int x1,int y1,int x2,int y2) {
    SetCursorPos(x1,y1); System.Threading.Thread.Sleep(280);
    mouse_event(0x0002,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(220);
    int tx = x2-x1, ty = y2-y1, steps = 60;
    for (int i=1;i<=steps;i++) {
      int dx = (tx*i/steps) - (tx*(i-1)/steps);
      int dy = (ty*i/steps) - (ty*(i-1)/steps);
      mouse_event(0x0001, dx, dy, 0, IntPtr.Zero);
      System.Threading.Thread.Sleep(50);
    }
    System.Threading.Thread.Sleep(450);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);
  }
}
"@
[Drg4]::Click(797, 971)
Start-Sleep -Milliseconds 1600
[Drg4]::SetForegroundWindow([IntPtr]330086) | Out-Null
Start-Sleep -Milliseconds 600
[Drg4]::Drag(190, 165, 1100, 403)
Start-Sleep -Seconds 2
