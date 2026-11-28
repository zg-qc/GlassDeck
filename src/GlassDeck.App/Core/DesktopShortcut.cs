using System.IO;

namespace GlassDeck.Core;

/// <summary>
/// 在桌面放一个指向 GlassDeck 自己的快捷方式。
/// 已经有指向同一个 exe 的快捷方式就不重建（用户改过名字/位置也尊重）。
/// </summary>
public static class DesktopShortcut
{
    public const string FileName = "GlassDeck.lnk";

    public static string ExePath => Environment.ProcessPath
                                    ?? Path.Combine(AppContext.BaseDirectory, "GlassDeck.exe");

    public static string DesktopDir => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <returns>created=true 表示这次真的新建了；false 表示本来就有可用的</returns>
    public static (bool created, string path, string message) Create()
    {
        try
        {
            var exe = ExePath;
            var dir = DesktopDir;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                return (false, null, "找不到 GlassDeck.exe，没法建快捷方式。");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return (false, null, "桌面目录不可用，没法建快捷方式。");

            var link = Path.Combine(dir, FileName);

            if (File.Exists(link) && SameTarget(link, exe))
                return (false, link, "桌面上已经有指向当前程序的快捷方式了，没有重复创建。");

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                return (false, null, "系统不支持创建快捷方式（WScript.Shell 不可用）。");

            dynamic shell = Activator.CreateInstance(shellType);
            dynamic sc = shell.CreateShortcut(link);
            sc.TargetPath = exe;
            sc.WorkingDirectory = Path.GetDirectoryName(exe);
            sc.IconLocation = exe + ",0";
            sc.Description = "GlassDeck 玻璃启动坞";
            sc.WindowStyle = 1;
            sc.Save();

            ConfigStore.Log($"桌面快捷方式：{link} → {exe}");
            return (true, link, "已在桌面创建 GlassDeck 快捷方式。");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("创建桌面快捷方式失败：" + ex.Message);
            return (false, null, "创建快捷方式失败：" + ex.Message);
        }
    }

    private static bool SameTarget(string link, string exe)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return false;
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic sc = shell.CreateShortcut(link);
            var target = (string)sc.TargetPath;
            return !string.IsNullOrEmpty(target) &&
                   string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
