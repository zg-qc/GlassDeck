Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Clk3 {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);
  public static void Click(int x,int y) { SetCursorPos(x,y); System.Threading.Thread.Sleep(200); mouse_event(0x0002,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(90); mouse_event(0x0004,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(500); }
}
"@
[Clk3]::Click(1206, 429)
Start-Sleep -Milliseconds 1200
