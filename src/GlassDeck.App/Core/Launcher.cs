using System.IO;
using System.Diagnostics;
using GlassDeck.Models;

namespace GlassDeck.Core;

public static class Launcher
{
    /// <summary>启动一个应用；失败只记日志并返回 false，不弹错误框打断用户。</summary>
    public static bool Launch(AppEntry app)
    {
        try
        {
            if (!string.IsNullOrEmpty(app.Aumid))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "shell:AppsFolder\\" + app.Aumid,
                    UseShellExecute = true
                });
                return true;
            }

            var target = app.LaunchTarget;
            if (string.IsNullOrWhiteSpace(target)) target = app.Path;

            if (target.Contains("://") || IsProtocol(target))
            {
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
                return true;
            }

            if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                target.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
                target.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = target,
                    Arguments = app.Arguments ?? "",
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(target) ?? ""
                };
                Process.Start(psi);
                return true;
            }

            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            ConfigStore.Log($"启动失败 {app.Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>ms-settings: / windowsdefender: 这类协议（不是盘符路径、也不是真实文件）</summary>
    private static bool IsProtocol(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return false;
        if (File.Exists(target)) return false;
        if (target.Length >= 2 && target[1] == ':' && !target.Contains(' ')) return false;  // C:\... 盘符路径
        return target.Contains(':') && !target.Contains('\\');
    }

    public static void OpenFileLocation(AppEntry app)
    {
        try
        {
            var path = app.Path;
            if (string.IsNullOrWhiteSpace(path)) return;
            if (path.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase)) return;

            // 文件夹：直接打开它本身；文件：打开所在目录并选中
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = true
                });
                return;
            }
            if (!File.Exists(path)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ConfigStore.Log("打开位置失败：" + ex.Message);
        }
    }

    /// <summary>回收站的虚拟位置（不是磁盘路径，用 CLSID 定位才稳定）</summary>
    public const string RecycleBinClsid = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    /// <summary>打开回收站；失败只记日志，不弹框</summary>
    public static bool OpenRecycleBin()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "shell:RecycleBinFolder",
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            ConfigStore.Log("打开回收站失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>清空回收站：走系统自己的确认框与进度条，不自作主张删文件</summary>
    public static bool EmptyRecycleBin()
    {
        try
        {
            var hr = Interop.Native.SHEmptyRecycleBin(IntPtr.Zero, null, 0);
            ConfigStore.Log($"清空回收站：hr=0x{hr:X8}");
            return hr == 0;
        }
        catch (Exception ex)
        {
            ConfigStore.Log("清空回收站失败：" + ex.Message);
            return false;
        }
    }
}
