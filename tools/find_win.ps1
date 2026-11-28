Add-Type @"
using System;
using System.Collections.Generic;
using System.Text;
using System.Runtime.InteropServices;
public class WinAll {
  delegate bool EnumProc(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr p);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int n);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  public static List<string> Find(string needle) {
    var res = new List<string>();
    EnumWindows((h, p) => {
      var sb = new StringBuilder(256); GetWindowTextW(h, sb, 256);
      if (sb.ToString().Contains(needle)) res.Add(h.ToInt64() + "|" + sb);
      return true;
    }, IntPtr.Zero);
    return res;
  }
}
"@
$w = [WinAll]::Find("tdrop2")
$w | ForEach-Object { $_ }
