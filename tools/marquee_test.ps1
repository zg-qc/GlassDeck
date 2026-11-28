Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Mg {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);
  public static void Drag(int x1,int y1,int x2,int y2) {
    SetCursorPos(x1,y1); System.Threading.Thread.Sleep(260);
    mouse_event(0x0002,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(180);
    int tx=x2-x1, ty=y2-y1, steps=40;
    for (int i=1;i<=steps;i++){
      int dx=(tx*i/steps)-(tx*(i-1)/steps);
      int dy=(ty*i/steps)-(ty*(i-1)/steps);
      mouse_event(0x0001, dx, dy, 0, IntPtr.Zero);
      System.Threading.Thread.Sleep(45);
    }
    System.Threading.Thread.Sleep(400);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);
    System.Threading.Thread.Sleep(500);
  }
  public static void RightClick(int x,int y) {
    SetCursorPos(x,y); System.Threading.Thread.Sleep(240);
    mouse_event(0x0008,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(90);
    mouse_event(0x0010,0,0,0,IntPtr.Zero);
    System.Threading.Thread.Sleep(700);
  }
}
"@
[Mg]::Drag(1000, 380, 1330, 570)
[Mg]::RightClick(1134, 492)
Start-Sleep -Milliseconds 900
