Add-Type @"
using System;using System.Collections.Generic;using System.Text;using System.Runtime.InteropServices;
public class WinAll2 {
  delegate bool EnumProc(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr p);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder sb, int n);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
  public static List<string> Visible() {
    var res = new List<string>();
    EnumWindows((h,p)=>{ if(!IsWindowVisible(h)) return true;
      var sb=new StringBuilder(300); GetWindowTextW(h, sb, 300);
      var cb=new StringBuilder(200); GetClassNameW(h, cb, 200);
      if(sb.Length>0) res.Add(h.ToInt64()+"|"+cb+"|"+sb);
      return true; }, IntPtr.Zero);
    return res;
  }
}
"@
[WinAll2]::Visible() | ForEach-Object { $_ }
