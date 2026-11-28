Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Drg3 {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);
  public static void Drag(int x1,int y1,int x2,int y2) {
    SetCursorPos(x1,y1);
    System.Threading.Thread.Sleep(250);
    mouse_event(0x0002,0,0,0,IntPtr.Zero);         // down
    System.Threading.Thread.Sleep(200);
    int totalX = x2-x1, totalY = y2-y1, steps = 60;
    for (int i=1;i<=steps;i++) {
      int dx = (totalX*i/steps) - (totalX*(i-1)/steps);
      int dy = (totalY*i/steps) - (totalY*(i-1)/steps);
      mouse_event(0x0001, dx, dy, 0, IntPtr.Zero);  // relative move, button stays down
      System.Threading.Thread.Sleep(50);
    }
    System.Threading.Thread.Sleep(400);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);         // up
  }
}
"@
[Drg3]::Drag(947, 971, 1700, 600)
Start-Sleep -Seconds 2




