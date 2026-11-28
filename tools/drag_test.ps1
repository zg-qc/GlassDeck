Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Drg {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);
  public static void Drag(int x1,int y1,int x2,int y2) {
    SetCursorPos(x1,y1);
    System.Threading.Thread.Sleep(120);
    mouse_event(0x0002,0,0,0,IntPtr.Zero);   // left down
    System.Threading.Thread.Sleep(120);
    for (int i=1;i<=40;i++) {
      int x = x1 + (x2-x1)*i/40, y = y1 + (y2-y1)*i/40;
      SetCursorPos(x,y);
      System.Threading.Thread.Sleep(45);
    }
    System.Threading.Thread.Sleep(250);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);   // left up
  }
}
"@
[Drg]::Drag(1840, 995, 960, 430)
Start-Sleep -Seconds 2

