$code = @'
using System;
using System.IO;
using System.Runtime.InteropServices;
public class T1 {
  [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
  public static extern int ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, int count);

  [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
  public static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] phicon, uint[] piconid, uint count, uint flags);

  [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

  public static string Run(string exe, string sibling) {
    string r = "";
    try { r += "count(self)=" + ExtractIconEx(exe, -1, null, null, 0) + "\n"; } catch (Exception e) { r += "count(self) EX " + e.Message + "\n"; }
    try { r += "count(sib)=" + ExtractIconEx(sibling, -1, null, null, 0) + "\n"; } catch (Exception e) { r += "count(sib) EX " + e.Message + "\n"; }
    try {
      var h = new IntPtr[1]; var ids = new uint[1];
      var n = PrivateExtractIcons(sibling, 0, 64, 64, h, ids, 1, 0);
      r += "priv n=" + n + " h=" + h[0] + "\n";
      if (h[0] != IntPtr.Zero) DestroyIcon(h[0]);
    } catch (Exception e) { r += "priv EX " + e.Message + "\n"; }
    return r;
  }
}
'@
Add-Type -TypeDefinition $code

$cfg = Get-Content 'D:\GlassDeck\userdata\layout.json' -Raw -Encoding UTF8 | ConvertFrom-Json
$discord = ($cfg.Apps | Where-Object { $_.Name -eq 'Discord' }).Path
$steam = ($cfg.Apps | Where-Object { $_.Path -like '*unsteam_loader64.exe' }).Path
$out = New-Object System.Collections.Generic.List[string]
$out.Add("DISCORD " + $discord)
$out.Add([T1]::Run($discord, 'C:\Users\Administrator\AppData\Local\Discord\Discord.exe'))
$out.Add("STEAM " + $steam)
$out.Add([T1]::Run($steam, ([IO.Path]::GetDirectoryName($steam) + '\BadPunPC.exe')))
[IO.File]::WriteAllLines('D:\GlassDeck\cache\icon_test.txt', $out, (New-Object Text.UTF8Encoding $false))
'ok'
