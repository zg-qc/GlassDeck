Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Drg2 {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);
  public static void Drag(int x1,int y1,int x2,int y2) {
    SetCursorPos(x1,y1);
    System.Threading.Thread.Sleep(300);
    mouse_event(0x0002,0,0,0,IntPtr.Zero);
    System.Threading.Thread.Sleep(300);
    for (int i=0;i<6;i++) {
      SetCursorPos(x1+3, y1+3); System.Threading.Thread.Sleep(70);
      SetCursorPos(x1, y1);     System.Threading.Thread.Sleep(70);
    }
    for (int i=1;i<=50;i++) {
      int x = x1 + (x2-x1)*i/50, y = y1 + (y2-y1)*i/50;
      SetCursorPos(x,y);
      System.Threading.Thread.Sleep(60);
    }
    System.Threading.Thread.Sleep(500);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);
  }
}
"@
[Drg2]::Drag(1096, 150, 960, 430)
Start-Sleep -Seconds 2
