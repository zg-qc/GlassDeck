Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class VD {
  [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")] public class Mgr {}
  [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  public interface IMgr {
    int IsWindowOnCurrentVirtualDesktop(IntPtr h, out int on);
    int GetWindowDesktopId(IntPtr h, out Guid id);
    int MoveWindowToDesktop(IntPtr h, ref Guid id);
  }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  public static string Id(IntPtr h) {
    if (h == IntPtr.Zero) return "no-window";
    var m = (IMgr)new Mgr();
    Guid g; int hr = m.GetWindowDesktopId(h, out g);
    return hr == 0 ? g.ToString() : "hr=" + hr;
  }
}
'@
$dock = [VD]::FindWindow('HwndWrapper[GlassDeck;;9e4cbcaf-c633-403e-8e02-5e4175a5a8cf', $null)
$dock = [VD]::FindWindow($null, 'GlassDeck Dock')
$prog = [VD]::FindWindow('Progman', $null)
"progman id = " + [VD]::Id($prog)
"dock     id = " + [VD]::Id($dock)
