$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$code = @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public class IconTry {
  [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
  public static extern int SHDefExtractIconW(string file, int index, uint flags,
      out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIconSize);

  [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
  [DllImport("user32.dll")] public static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon,
      int cx, int cy, int istep, IntPtr hbr, uint flags);

  public static string Grab(string file, int px, string outPng) {
    IntPtr big = IntPtr.Zero, small = IntPtr.Zero;
    uint size = (uint)(256 | (16 << 16));
    var hr = SHDefExtractIconW(file, 0, 0, out big, out small, size);
    if (small != IntPtr.Zero) DestroyIcon(small);
    if (hr != 0 || big == IntPtr.Zero) return "FAIL hr=0x" + hr.ToString("X8");
    try {
      using (var bmp = new Bitmap(px, px, PixelFormat.Format32bppArgb)) {
        using (var g = Graphics.FromImage(bmp)) {
          g.Clear(Color.Transparent);
          g.SmoothingMode = SmoothingMode.AntiAlias;
          g.InterpolationMode = InterpolationMode.HighQualityBicubic;
          var hdc = g.GetHdc();
          DrawIconEx(hdc, 0, 0, big, px, px, 0, IntPtr.Zero, 3);
          g.ReleaseHdc(hdc);
        }
        bmp.Save(outPng, ImageFormat.Png);
      }
      return "OK " + px + "px -> " + outPng;
    } finally { DestroyIcon(big); }
  }
}
'@
Add-Type -TypeDefinition $code -ReferencedAssemblies System.Drawing

$cfg = Get-Content 'D:\GlassDeck\userdata\layout.json' -Raw -Encoding UTF8 | ConvertFrom-Json
$discord = ($cfg.Apps | Where-Object { $_.Name -eq 'Discord' }).Path
$steam = ($cfg.Apps | Where-Object { $_.Path -like '*unsteam_loader64.exe' }).Path
$out = New-Object System.Collections.Generic.List[string]
$targets = @(
  @{ n = 'discord'; f = 'C:\Users\Administrator\AppData\Local\Discord\Discord.exe' },
  @{ n = 'badpun';  f = ([IO.Path]::GetDirectoryName($steam) + '\BadPunPC.exe') },
  @{ n = 'loader_raw'; f = $steam }
)
foreach ($t in $targets) {
  $png = "D:\GlassDeck\cache\try_" + $t.n + ".png"
  try { $out.Add($t.n + " " + [IconTry]::Grab($t.f, 64, $png)) } catch { $out.Add($t.n + " ERR " + $_.Exception.Message) }
}
[IO.File]::WriteAllLines('D:\GlassDeck\cache\icon_try.txt', $out, (New-Object Text.UTF8Encoding $false))
'ok'
