using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck.Core;

public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "GlassDeck";
    private const string ShortcutName = "GlassDeck.lnk";

    public static string ExePath =>
        Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";

    private static string RunCommand => $"\"{ExePath}\" --startup";

    /// <summary>开始菜单「启动」文件夹里的兜底快捷方式</summary>
    private static string ShortcutPath
    {
        get
        {
            var dir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, ShortcutName);
        }
    }

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                var v = key?.GetValue(ValueName) as string;
                return !string.IsNullOrEmpty(v);
            }
            catch { return false; }
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (key != null)
            {
                if (enabled) key.SetValue(ValueName, RunCommand);
                else key.DeleteValue(ValueName, false);
            }
        }
        catch (Exception ex)
        {
            ConfigStore.Log("写入自启失败：" + ex.Message);
        }

        SyncShortcut(enabled);
        ConfigStore.Log("自启：" + Describe());
    }

    /// <summary>
    /// 每次启动都照配置把自启入口对齐：注册表 Run 项 + 启动文件夹快捷方式。
    /// 换机器/换安装目录/被清理软件删掉之后，跑一次就自己长回来。
    /// 用户从没动过这个开关时，只维护"本来就存在"的入口，不擅自给他加。
    /// </summary>
    public static void Sync(StartupSettings cfg)
    {
        if (cfg == null) return;
        var exe = ExePath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;

        var want = cfg.UserSet ? cfg.Enabled : RunExists();

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            var cur = key?.GetValue(ValueName) as string;
            if (want)
            {
                if (!string.Equals(cur, RunCommand, StringComparison.OrdinalIgnoreCase))
                {
                    key?.SetValue(ValueName, RunCommand);
                    if (!string.IsNullOrEmpty(cur)) ConfigStore.Log("自启：注册表项已按当前路径修正（旧值 " + cur + "）");
                }
            }
            else if (!string.IsNullOrEmpty(cur))
            {
                key?.DeleteValue(ValueName, false);
                ConfigStore.Log("自启：配置里是关的，注册表项已移除");
            }
        }
        catch (Exception ex)
        {
            ConfigStore.Log("自启：注册表同步失败：" + ex.Message);
        }

        SyncShortcut(want && cfg.UseShortcut);
        ConfigStore.Log("自启状态：" + Describe());
    }

    private static bool RunExists()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return !string.IsNullOrEmpty(key?.GetValue(ValueName) as string);
        }
        catch { return false; }
    }

    /// <summary>建/删启动文件夹快捷方式（注册表被系统启动管理器跳过时，还能从这条进来）</summary>
    private static void SyncShortcut(bool enabled)
    {
        var path = ShortcutPath;
        if (path == null) return;
        try
        {
            if (!enabled)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }

            var exe = ExePath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;

            // 已经指向当前 exe 就不动它（避免每次都写盘）
            if (File.Exists(path))
            {
                var target = TryReadShortcutTarget(path);
                if (string.Equals(target, exe, StringComparison.OrdinalIgnoreCase)) return;
            }

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic lnk = shell.CreateShortcut(path);
            lnk.TargetPath = exe;
            lnk.Arguments = "--startup";
            lnk.WorkingDirectory = Path.GetDirectoryName(exe) ?? "";
            lnk.IconLocation = exe + ",0";
            lnk.Description = "GlassDeck";
            lnk.Save();
            ConfigStore.Log("自启：已在启动文件夹建好兜底快捷方式");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("自启：启动文件夹快捷方式处理失败：" + ex.Message);
        }
    }

    private static string TryReadShortcutTarget(string lnkPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return null;
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic lnk = shell.CreateShortcut(lnkPath);   // 已存在的快捷方式用同一个方法打开
            return (string)lnk.TargetPath;
        }
        catch { return null; }
    }

    /// <summary>一行说清现在的自启状态（写进日志，别的电脑出问题时能直接看）</summary>
    public static string Describe()
    {
        var run = "无";
        var approved = "未标记";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            run = key?.GetValue(ValueName) as string ?? "无";
        }
        catch { run = "读不到"; }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            if (key?.GetValue(ValueName) is byte[] b && b.Length > 0)
                approved = (b[0] & 1) == 1 ? "启用" : "被系统启动管理禁用";
        }
        catch { }
        var lnk = ShortcutPath != null && File.Exists(ShortcutPath) ? "有" : "无";
        return $"Run={run} · 启动文件夹={lnk} · 系统开关={approved}";
    }
}

/// <summary>
/// 自启延迟门：先等固定秒数，再等系统空闲（CPU 忙率连续低于阈值）才创建 Dock。
/// maxSeconds &gt; 0 时是硬上限：到点无论系统忙不忙都先起 Dock，
/// 否则开机忙的时候底栏能被拖到二三十秒后才出现，用户会以为它没起来。
/// </summary>
public static class StartupGate
{
    public static async Task WaitAsync(StartupSettings cfg, CancellationToken ct, int maxSeconds = 0)
    {
        try
        {
            var budget = maxSeconds > 0 ? TimeSpan.FromSeconds(maxSeconds) : TimeSpan.MaxValue;
            var sw = Stopwatch.StartNew();

            if (cfg.DelaySeconds > 0)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(cfg.DelaySeconds, 300));
                if (delay > budget) delay = budget;
                await Task.Delay(delay, ct);
            }

            if (!cfg.WaitForIdle) return;

            var calm = 0;
            for (var i = 0; i < 40; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (sw.Elapsed >= budget)
                {
                    ConfigStore.Log($"自启：等空闲已到 {maxSeconds} 秒上限，先显示 Dock");
                    return;
                }
                var busy = Native.CpuBusyRatio(out _, out _);
                calm = busy < 0.45 ? calm + 1 : 0;
                if (calm >= 2)
                {
                    ConfigStore.Log($"自启：系统已空闲（忙率 {busy:P0}），开始加载 Dock");
                    return;
                }
                await Task.Delay(2000, ct);
            }
            ConfigStore.Log("自启：等待空闲超时，仍按低优先级启动");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ConfigStore.Log("自启等待异常：" + ex.Message);
        }
    }

    public static void LowerPriority()
    {
        try { Native.SetPriorityClass(Native.GetCurrentProcess(), Native.BELOW_NORMAL_PRIORITY_CLASS); }
        catch { /* 权限不足时忽略 */ }
    }
}
