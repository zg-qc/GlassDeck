using System.IO;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 应用扫描：桌面图标 + 开始菜单快捷方式（用户 + 全局）+ UWP（shell:AppsFolder）+ 内置系统工具。
/// 只在首次运行 / 手动刷新时执行，结果写进配置，之后启动直接读配置，不做全盘扫描。
/// </summary>
public static class AppScanner
{
    public const string GroupSystem = "系统工具";
    public const string GroupDesktop = "桌面";

    private static readonly string[] SkipNames =
    {
        "卸载", "uninstall", "卸载程序", "readme", "帮助", "help", "网站", "website",
        "license", "许可", "更新", "update", "文档", "documentation"
    };

    public static List<AppEntry> Scan(Action<string> progress = null)
    {
        var list = new List<AppEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1) 桌面图标放最前面（用户最想先看到的就是自己桌面上的东西）
        var desktopCount = ScanDesktopInto(list, seen);
        progress?.Invoke($"桌面：{desktopCount} 项");

        // 2) 系统工具单独成组，永远不进「全部」
        var systemCount = ScanSystemTools(list, seen);
        progress?.Invoke($"系统工具：{systemCount} 项");

        // 3) 开始菜单
        var beforeStart = list.Count;
        ScanStartMenu(list, seen);
        progress?.Invoke($"开始菜单：{list.Count - beforeStart} 项");

        // 4) UWP / 商店应用
        try
        {
            ScanUwp(list, seen);
        }
        catch (Exception ex)
        {
            ConfigStore.Log("UWP 扫描失败：" + ex.Message);
        }

        progress?.Invoke($"合计：{list.Count} 项");
        return list
            .OrderBy(a => a.Group == GroupSystem ? 2 : a.Group == GroupDesktop ? 0 : 1)
            .ThenBy(a => a.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    // ---------------- 桌面 ----------------

    private static readonly string[] AppExts = { ".lnk", ".url", ".exe", ".bat", ".cmd" };

    private static readonly string[] JunkNames = { "desktop.ini", "thumbs.db", ".ds_store", ".tmp" };

    /// <summary>正在下载 / 解压中的半成品：出现在桌面上也先别当成新图标</summary>
    private static readonly string[] TempExts = { ".crdownload", ".part", ".partial", ".download", ".opdownload", ".!ut" };

    /// <summary>
    /// 只看名字判断要不要忽略。文件已经删掉、属性读不到时也能用（桌面监听的 Deleted 事件就是这种情况）。
    /// 返回 true = 这是系统占位文件 / 临时文件，不该进面板。
    /// </summary>
    public static bool IsJunkName(string path)
    {
        try
        {
            var name = Path.GetFileName(path).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(name)) return true;
            foreach (var junk in JunkNames)
            {
                if (name == junk || name.EndsWith(junk, StringComparison.Ordinal)) return true;
            }
            if (name.StartsWith("~$")) return true;                 // Office 正在编辑留下的锁文件
            if (name.EndsWith(".lnk", StringComparison.Ordinal) && name.Contains(" - 快捷方式")) return true;
            foreach (var ext in TempExts)
            {
                if (name.EndsWith(ext, StringComparison.Ordinal)) return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>桌面上的隐藏/系统文件、Office 临时文件、系统占位文件不进面板</summary>
    private static bool IsJunkPath(string path)
    {
        if (IsJunkName(path)) return true;
        try
        {
            if (Directory.Exists(path)) return false;               // 文件夹不看隐藏属性（用户可能故意隐藏桌面图标）
            var attr = File.GetAttributes(path);
            if ((attr & FileAttributes.System) != 0) return true;
            if ((attr & FileAttributes.Hidden) != 0) return true;
            return false;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>能不能从桌面/资源管理器拖进来：文件夹、任意文档都行，只挡系统垃圾文件</summary>
    public static bool IsDraggableFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            return !IsJunkPath(path);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>把一个桌面项（快捷方式 / 任意文件 / 文件夹）变成面板条目，来源记成 desktop</summary>
    public static AppEntry FromFile(string path)
    {
        var isDir = Directory.Exists(path);
        var ext = isDir ? "" : Path.GetExtension(path).ToLowerInvariant();
        var fullName = Path.GetFileName(path);

        AppEntry entry;
        if (ext == ".lnk")
        {
            var stem = Path.GetFileNameWithoutExtension(path);
            entry = ResolveShortcut(path, stem);
            // .lnk 解析不出目标时 ResolveShortcut 会退回 lnk 本身，照样能打开
        }
        else if (ext == ".url")
        {
            entry = new AppEntry
            {
                Name = Path.GetFileNameWithoutExtension(path),
                Path = path,
                LaunchTarget = path,
                Arguments = ""
            };
        }
        else if (AppExts.Contains(ext))
        {
            entry = new AppEntry
            {
                Name = Path.GetFileNameWithoutExtension(path),
                Path = path,
                LaunchTarget = path,
                Arguments = ""
            };
        }
        else
        {
            // 文档 / 图片 / 压缩包 / 文件夹：保留完整名字，扩展名本身也是信息
            entry = new AppEntry { Name = fullName, Path = path, LaunchTarget = path, Arguments = "" };
        }
        entry.Source = "desktop";
        entry.Group = GroupDesktop;
        entry.SourcePath = path;      // 留一份桌面原件路径：桌面删了它，面板和底栏里这条要跟着删
        return entry;
    }

    /// <summary>只扫桌面两个目录（桌面层新建/删除/改名后重扫用）</summary>
    internal static int ScanDesktopInto(List<AppEntry> list, HashSet<string> seen) => ScanDesktop(list, seen);

    private static int ScanDesktop(List<AppEntry> list, HashSet<string> seen)
    {
        var added = 0;
        foreach (var dir in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                 })
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> items;
            try { items = Directory.EnumerateFileSystemEntries(dir); } catch { continue; }

            foreach (var item in items)
            {
                if (IsJunkPath(item)) continue;

                var isDir = Directory.Exists(item);
                var ext = isDir ? "" : Path.GetExtension(item).ToLowerInvariant();
                var fullName = Path.GetFileName(item);
                var stem = Path.GetFileNameWithoutExtension(item);
                if (string.IsNullOrWhiteSpace(stem)) stem = fullName;      // .gitignore 这类点文件
                if (string.IsNullOrWhiteSpace(fullName)) continue;
                if (!Directory.Exists(item) && ext == ".lnk" && LooksLikeJunk(stem)) continue;

                // 同名不同扩展名的文件算两个东西，按完整路径去重；快捷方式另外按名字去重，避免和开始菜单重复
                if (!seen.Add(item)) continue;

                AppEntry entry;
                if (ext == ".lnk")
                {
                    if (!seen.Add(stem)) continue;
                    entry = ResolveShortcut(item, stem);
                }
                else if (ext == ".url" || AppExts.Contains(ext))
                {
                    entry = new AppEntry
                    {
                        Name = Path.GetFileNameWithoutExtension(item),
                        Path = item,
                        LaunchTarget = item
                    };
                }
                else
                {
                    entry = new AppEntry { Name = fullName, Path = item, LaunchTarget = item };
                }

                entry.Group = GroupDesktop;
                entry.Source = "desktop";
                entry.SourcePath = item;
                list.Add(entry);
                added++;
            }
        }
        return added;
    }

    // ---------------- 系统工具 ----------------

    private static readonly (string Name, string Target, string Args)[] SystemToolDefs =
    {
        ("任务管理器", @"C:\Windows\System32\Taskmgr.exe", ""),
        ("文件资源管理器", @"C:\Windows\explorer.exe", ""),
        ("设置", "ms-settings:", ""),
        ("控制面板", @"C:\Windows\System32\control.exe", ""),
        ("注册表编辑器", @"C:\Windows\regedit.exe", ""),
        ("命令提示符", @"C:\Windows\System32\cmd.exe", ""),
        ("Windows PowerShell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", ""),
        ("Windows 终端", @"C:\Windows\System32\wt.exe", ""),
        ("磁盘管理", @"C:\Windows\System32\diskmgmt.msc", ""),
        ("设备管理器", @"C:\Windows\System32\devmgmt.msc", ""),
        ("服务", @"C:\Windows\System32\services.msc", ""),
        ("事件查看器", @"C:\Windows\System32\eventvwr.msc", ""),
        ("系统配置", @"C:\Windows\System32\msconfig.exe", ""),
        ("系统信息", @"C:\Windows\System32\msinfo32.exe", ""),
        ("资源监视器", @"C:\Windows\System32\resmon.exe", ""),
        ("性能监视器", @"C:\Windows\System32\perfmon.msc", ""),
        ("计算机管理", @"C:\Windows\System32\compmgmt.msc", ""),
        ("任务计划程序", @"C:\Windows\System32\taskschd.msc", ""),
        ("磁盘清理", @"C:\Windows\System32\cleanmgr.exe", ""),
        ("碎片整理", @"C:\Windows\System32\dfrgui.exe", ""),
        ("系统还原", @"C:\Windows\System32\rstrui.exe", ""),
        ("程序和功能", @"C:\Windows\System32\appwiz.cpl", ""),
        ("网络连接", @"C:\Windows\System32\ncpa.cpl", ""),
        ("电源选项", @"C:\Windows\System32\powercfg.cpl", ""),
        ("系统属性", @"C:\Windows\System32\sysdm.cpl", ""),
        ("日期和时间", @"C:\Windows\System32\timedate.cpl", ""),
        ("Windows 安全中心", "windowsdefender:", ""),
        ("计算器", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", ""),
        ("画图", "Microsoft.Paint_8wekyb3d8bbwe!App", ""),
        ("截图工具", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App", ""),
        ("记事本", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", ""),
        ("Windows 更新", "ms-settings:windowsupdate", ""),
    };

    private static int ScanSystemTools(List<AppEntry> list, HashSet<string> seen)
    {
        var added = 0;
        foreach (var def in SystemToolDefs)
        {
            if (!seen.Add(def.Name)) continue;

            var isProtocol = def.Target.EndsWith(":") || def.Target.StartsWith("ms-settings");
            var isUwp = def.Target.Contains('!');

            if (!isProtocol && !isUwp && !File.Exists(def.Target)) continue;

            list.Add(new AppEntry
            {
                Name = def.Name,
                Path = isProtocol ? def.Target : isUwp ? "shell:AppsFolder\\" + def.Target : def.Target,
                LaunchTarget = def.Target,
                Arguments = def.Args,
                Aumid = isUwp ? def.Target : "",
                Group = GroupSystem,
                Source = "system"
            });
            added++;
        }
        return added;
    }

    // ---------------- 开始菜单 ----------------

    private static void ScanStartMenu(List<AppEntry> list, HashSet<string> seen)
    {
        foreach (var dir in ShortcutDirs())
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories); }
            catch { continue; }

            foreach (var lnk in files)
            {
                var name = Path.GetFileNameWithoutExtension(lnk);
                if (string.IsNullOrWhiteSpace(name) || LooksLikeJunk(name)) continue;
                if (!seen.Add(name)) continue;

                var entry = ResolveShortcut(lnk, name);
                if (entry != null) list.Add(entry);
            }
        }
    }

    private static IEnumerable<string> ShortcutDirs()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) + @"\Programs";
        yield return Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) + @"\Programs";
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs");
    }

    private static bool LooksLikeJunk(string name)
    {
        var lower = name.ToLowerInvariant();
        return SkipNames.Any(k => lower.Contains(k));
    }

    private static AppEntry ResolveShortcut(string lnkPath, string name)
    {
        string target = null, args = "";
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType != null)
            {
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic sc = shell.CreateShortcut(lnkPath);
                target = sc.TargetPath as string;
                args = sc.Arguments as string ?? "";
            }
        }
        catch (Exception ex)
        {
            ConfigStore.Log($"解析快捷方式失败 {name}: {ex.Message}");
        }

        // 一些商店/协议类快捷方式 TargetPath 为空，则退回用 lnk 本身
        return new AppEntry
        {
            Name = name,
            Path = File.Exists(target) ? target : lnkPath,
            LaunchTarget = File.Exists(target) ? target : lnkPath,
            Arguments = args,
            Group = "未分组",
            Source = "start"
        };
    }

    private static void ScanUwp(List<AppEntry> list, HashSet<string> seen)
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType == null) return;

        dynamic shell = Activator.CreateInstance(shellType);
        dynamic folder = shell.NameSpace("shell:AppsFolder");
        if (folder == null) return;

        foreach (dynamic item in folder.Items())
        {
            try
            {
                string name = item.Name as string;
                string aumid = item.Path as string;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(aumid)) continue;
                if (!aumid.Contains('!')) continue;              // 只要 UWP
                if (!seen.Add(name)) continue;
                if (LooksLikeJunk(name)) continue;

                list.Add(new AppEntry
                {
                    Name = name,
                    Path = "shell:AppsFolder\\" + aumid,
                    LaunchTarget = aumid,
                    Aumid = aumid,
                    Group = "未分组",
                    Source = "uwp"
                });
            }
            catch { /* 单个条目失败不影响整体 */ }
        }
    }
}
