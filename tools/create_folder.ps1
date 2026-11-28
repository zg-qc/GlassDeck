Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Mk {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, IntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
  public static void Click(int x,int y) {
    SetCursorPos(x,y); System.Threading.Thread.Sleep(200);
    mouse_event(0x0002,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(90);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);
    System.Threading.Thread.Sleep(450);
  }
  public static void Enter() {
    keybd_event((byte)0x0D, (byte)0x1C, 0, IntPtr.Zero);
    System.Threading.Thread.Sleep(80);
    keybd_event((byte)0x0D, (byte)0x1C, 2, IntPtr.Zero);
    System.Threading.Thread.Sleep(400);
  }
}
"@
[Mk]::Click(1400, 506)
Start-Sleep -Milliseconds 900
[Mk]::Enter()
Start-Sleep -Milliseconds 900
