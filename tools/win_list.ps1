Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;

public class WinList
{
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public struct RECT { public int L, T, R, B; }
    public delegate bool EnumProc(IntPtr h, IntPtr lp);

    public static string Dump(uint pid)
    {
        var sb = new StringBuilder();
        EnumWindows((h, lp) =>
        {
            uint q;
            GetWindowThreadProcessId(h, out q);
            if (q == pid)
            {
                var t = new StringBuilder(256);
                GetWindowText(h, t, 256);
                RECT r;
                GetWindowRect(h, out r);
                var ex = GetWindowLong(h, -20);
                sb.AppendLine(t + " | vis=" + IsWindowVisible(h) + " | ex=0x" + ex.ToString("X") +
                              " | " + (r.R - r.L) + "x" + (r.B - r.T) + " @ " + r.L + "," + r.T);
            }
            return true;
        }, IntPtr.Zero);
        return sb.ToString();
    }

    public static void TopMost(uint pid, string title)
    {
        EnumWindows((h, lp) =>
        {
            uint q;
            GetWindowThreadProcessId(h, out q);
            if (q == pid)
            {
                var t = new StringBuilder(256);
                GetWindowText(h, t, 256);
                if (t.ToString().Contains(title))
                    SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);
            }
            return true;
        }, IntPtr.Zero);
    }
}
"@

$p = Get-Process GlassDeck
[WinList]::Dump([uint32]$p.Id) | Set-Content 'D:\GlassDeck\cache\wins3.txt' -Encoding UTF8
[WinList]::TopMost([uint32]$p.Id, '设置')
