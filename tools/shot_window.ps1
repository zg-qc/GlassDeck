Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Text;
using System.Drawing;
using System.Runtime.InteropServices;

public class Shot2
{
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    public struct RECT { public int L, T, R, B; }
    public delegate bool EnumProc(IntPtr h, IntPtr lp);

    public static IntPtr FindNot(uint pid, string exclude)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, lp) =>
        {
            uint q;
            GetWindowThreadProcessId(h, out q);
            if (q == pid)
            {
                var t = new StringBuilder(256);
                GetWindowText(h, t, 256);
                var s = t.ToString();
                if (s.Length > 0 && !s.Contains(exclude)) { found = h; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static string Move(IntPtr hwnd, int x, int y)
    {
        SetWindowPos(hwnd, new IntPtr(-1), x, y, 0, 0, 0x0001 | 0x0010 | 0x0040);
        RECT r;
        GetWindowRect(hwnd, out r);
        return (r.R - r.L) + "x" + (r.B - r.T) + " @ " + r.L + "," + r.T;
    }

    public static string Shoot(IntPtr hwnd, string path, uint flags)
    {
        RECT r;
        GetWindowRect(hwnd, out r);
        int w = r.R - r.L, hh = r.B - r.T;
        if (w <= 0 || hh <= 0) return "empty";

        var bmp = new Bitmap(w, hh);
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr hdc = g.GetHdc();
            var mem = CreateCompatibleDC(hdc);
            var hbmp = CreateCompatibleBitmap(hdc, w, hh);
            var old = SelectObject(mem, hbmp);
            PrintWindow(hwnd, mem, flags);
            var src = Image.FromHbitmap(hbmp);
            g.DrawImage(src, 0, 0);
            src.Dispose();
            SelectObject(mem, old);
            DeleteDC(mem);
            g.ReleaseHdc(hdc);
        }
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        bmp.Dispose();
        return w + "x" + hh;
    }
}
"@

$p = Get-Process GlassDeck
$hwnd = [Shot2]::FindNot([uint32]$p.Id, 'Dock')
if ($hwnd -eq [IntPtr]::Zero) {
    'not found' | Set-Content 'D:\GlassDeck\cache\shot.txt' -Encoding UTF8
} else {
    $moved = [Shot2]::Move($hwnd, 160, 900)
    Start-Sleep -Milliseconds 700
    $r = [Shot2]::Shoot($hwnd, 'D:\GlassDeck\cache\settings_pw.png', 2)
    "moved=$moved shot=$r" | Set-Content 'D:\GlassDeck\cache\shot.txt' -Encoding UTF8
}
