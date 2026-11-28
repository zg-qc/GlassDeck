Add-Type @"
using System;
using System.Runtime.InteropServices;
public class F3 {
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
  public static void Click(int x,int y) {
    SetCursorPos(x,y); System.Threading.Thread.Sleep(220);
    mouse_event(0x0002,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(90);
    mouse_event(0x0004,0,0,0,IntPtr.Zero);
    System.Threading.Thread.Sleep(600);
  }
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
  public static void Key(byte vk) {
    keybd_event(vk, 0, 0, IntPtr.Zero); System.Threading.Thread.Sleep(60);
    keybd_event(vk, 0, 2, IntPtr.Zero); System.Threading.Thread.Sleep(320);
  }
}
"@
if ($env:F3MODE -eq 'select') {
  [F3]::Drag(480, 378, 700, 560)
  [F3]::RightClick(480, 470)
} elseif ($env:F3MODE -eq 'click') {
  [F3]::Click([int]$env:F3X, [int]$env:F3Y)
} elseif ($env:F3MODE -eq 'drag') {
  [F3]::Drag([int]$env:F3X1, [int]$env:F3Y1, [int]$env:F3X2, [int]$env:F3Y2)
} elseif ($env:F3MODE -eq 'rclick') {
  [F3]::RightClick([int]$env:F3X, [int]$env:F3Y)
} elseif ($env:F3MODE -eq 'key') {
  $keys = $env:F3KEYS -split ','
  foreach ($k in $keys) { [F3]::Key([byte]$k) }
}
Start-Sleep -Milliseconds 800
