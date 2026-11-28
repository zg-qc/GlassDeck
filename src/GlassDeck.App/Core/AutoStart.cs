using System.Diagnostics;
using Microsoft.Win32;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck.Core;

public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GlassDeck";

    public static string ExePath =>
        Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";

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
            if (key == null) return;
            if (enabled) key.SetValue(ValueName, $"\"{ExePath}\" --startup");
            else key.DeleteValue(ValueName, false);
        }
        catch (Exception ex)
        {
            ConfigStore.Log("写入自启失败：" + ex.Message);
        }
    }
}

/// <summary>
/// 自启延迟门：先等固定秒数，再等系统真的空闲（CPU 忙率连续低于阈值）才创建 Dock。
/// 目标：开机后的头几十秒完全不参与争抢，用户不会感觉到卡。
/// </summary>
public static class StartupGate
{
    public static async Task WaitAsync(StartupSettings cfg, CancellationToken ct)
    {
        try
        {
            if (cfg.DelaySeconds > 0)
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(cfg.DelaySeconds, 300)), ct);

            if (!cfg.WaitForIdle) return;

            var calm = 0;
            for (var i = 0; i < 40; i++)
            {
                ct.ThrowIfCancellationRequested();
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
