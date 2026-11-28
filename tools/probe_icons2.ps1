$ErrorActionPreference = 'Continue'

$code = @'
using System;
using System.IO;
using System.Runtime.InteropServices;
public class IconCnt {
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

$targets = @(
  'D:\ProgramFiles\Steam\steamapps\common\这是谐音梗\BadPunPC\unsteam_loader64.exe',
  'C:\Users\Administrator\AppData\Local\Discord\Update.exe',
  'C:\Users\Administrator\AppData\Local\Discord\app-1.0.9201\Discord.exe'
)
$lines = New-Object System.Collections.Generic.List[string]
foreach ($p in $targets) {
  $lines.Add("== " + $p + "  icons=" + [IconCnt]::Count($p))
  $dir = [System.IO.Path]::GetDirectoryName($p)
  if (Test-Path -LiteralPath $dir) {
    Get-ChildItem -LiteralPath $dir -Filter *.exe -ErrorAction SilentlyContinue |
      Select-Object -First 10 |
      ForEach-Object { $lines.Add("   dir: " + $_.Name + " icons=" + [IconCnt]::Count($_.FullName)) }
    Get-ChildItem -LiteralPath $dir -Filter *.exe -Recurse -Depth 2 -ErrorAction SilentlyContinue |
      Where-Object { $_.FullName -ne $p } | Select-Object -First 10 |
      ForEach-Object { $lines.Add("   deep: " + $_.FullName.Substring($dir.Length) + " icons=" + [IconCnt]::Count($_.FullName)) }
  }
}
# Discord 目录下 app-* 子目录
Get-ChildItem -LiteralPath 'C:\Users\Administrator\AppData\Local\Discord' -Directory -ErrorAction SilentlyContinue |
  ForEach-Object { $lines.Add("   subdir: " + $_.Name) }
[IO.File]::WriteAllLines('D:\GlassDeck\cache\iconprobe.txt', $lines, (New-Object Text.UTF8Encoding $false))
'ok'
