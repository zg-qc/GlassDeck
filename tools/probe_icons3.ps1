$ErrorActionPreference = 'Continue'

$code = @'
using System;
using System.IO;
using System.Runtime.InteropServices;
public class IconCnt2 {
  [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
  static extern int ExtractIconExW(string file, int index, IntPtr[] large, IntPtr[] small, int count);
  public static int Count(string file) {
    if (!File.Exists(file)) return -1;
    try { return ExtractIconExW(file, -1, new IntPtr[1], new IntPtr[1], 1); }
    catch { return -2; }
  }
}
'@
Add-Type -TypeDefinition $code

$cfg = Get-Content 'D:\GlassDeck\userdata\layout.json' -Raw -Encoding UTF8 | ConvertFrom-Json
$targets = @()
foreach ($a in $cfg.Apps) {
  if ($a.Name -eq 'Discord' -or ($a.Path -like '*unsteam_loader64.exe')) { $targets += $a.Path }
}
$lines = New-Object System.Collections.Generic.List[string]
foreach ($p in $targets) {
  $lines.Add("== " + $p + "  exists=" + (Test-Path -LiteralPath $p) + " icons=" + [IconCnt2]::Count($p))
  $dir = [System.IO.Path]::GetDirectoryName($p)
  if (Test-Path -LiteralPath $dir) {
    Get-ChildItem -LiteralPath $dir -Filter *.exe -ErrorAction SilentlyContinue |
      ForEach-Object { $lines.Add("   dir: " + $_.Name + " icons=" + [IconCnt2]::Count($_.FullName)) }
    Get-ChildItem -LiteralPath $dir -Filter *.exe -Recurse -Depth 2 -ErrorAction SilentlyContinue |
      Where-Object { $_.FullName -ne $p } | Select-Object -First 8 |
      ForEach-Object { $lines.Add("   deep: " + $_.FullName.Substring($dir.Length) + " icons=" + [IconCnt2]::Count($_.FullName)) }
  }
}
[IO.File]::WriteAllLines('D:\GlassDeck\cache\iconprobe.txt', $lines, (New-Object Text.UTF8Encoding $false))
'ok'
