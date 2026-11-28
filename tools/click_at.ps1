Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Clk2 {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);
  public static void Click(int x,int y) {
    SetCursorPos(x,y); System.Threading.Thread.Sleep(200);
    mouse_event(0x0002,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(90);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);
    System.Threading.Thread.Sleep(400);
  }
  public static void RightClick(int x,int y) {
    SetCursorPos(x,y); System.Threading.Thread.Sleep(220);
    mouse_event(0x0008,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(80);
    mouse_event(0x0010,0,0,0,IntPtr.Zero);
    System.Threading.Thread.Sleep(600);
  }
}
"@
[Clk2]::Click(958, 455)
Start-Sleep -Milliseconds 800
