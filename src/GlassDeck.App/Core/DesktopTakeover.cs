using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace GlassDeck.Core;

/// <summary>
/// 桌面接管：只做一件事 —— 把系统桌面图标藏起来，桌面完全交给主界面 + 底部栏。
/// 不额外开窗口、不铺满、不调窗口层级，少一层窗口就少一层崩溃面。
/// 兜底：1) 退出时恢复图标；2) 崩溃标记，下次启动先恢复；3) 连崩 3 次不再自动接管。
/// </summary>
public static class DesktopTakeover
{
    public static bool IsActive { get; private set; }

    /// <summary>桌面目录有变化（新建/删除/改名）——主界面收到后重扫 + 重排</summary>
    public static event Action DesktopChanged;

    private static FileSystemWatcher _watch1, _watch2;
    private static DispatcherTimer _debounce;

    private static string FlagPath => Path.Combine(ConfigStore.RootDir, "desktop-takeover.flag");
    private static string CrashPath => Path.Combine(ConfigStore.RootDir, "desktop-takeover.crash");

    public static bool Toggle()
    {
        if (IsActive) { Exit("用户关闭接管"); return false; }
        return Enter();
    }

    public static bool Enter()
    {
        if (IsActive) return true;

        if (!Hotkeys.SetDesktopIconsVisible(false))
        {
            ConfigStore.Log("接管桌面失败：系统桌面图标没能隐藏（找不到桌面列表窗口）");
            return false;
        }

        IsActive = true;
        App.Cfg.Desktop.Enabled = true;
        ConfigStore.Save(App.Cfg);
        try { File.WriteAllText(FlagPath, DateTime.Now.ToString("s")); } catch { }
        StartWatcher();

        // 图标刚被我们藏掉，主界面这边把桌面内容重扫一遍，避免列表还是旧的
        try { (Application.Current as App)?.RefreshApps(); } catch (Exception ex) { ConfigStore.Log("接管桌面：刷新图标失败 " + ex.Message); }

        ConfigStore.Log("接管桌面：系统桌面图标已隐藏，由主界面 + 底部栏承担");
        return true;
    }

    public static void Exit(string reason)
    {
        // 已经收过尾（比如 ExitApp 之后 OnExit 又来一次）就别重复写日志
        if (!IsActive && !File.Exists(FlagPath)) return;

        StopWatcher();

        IsActive = false;
        Hotkeys.SetDesktopIconsVisible(true);
        try { if (File.Exists(FlagPath)) File.Delete(FlagPath); } catch { }
        try { if (File.Exists(CrashPath)) File.Delete(CrashPath); } catch { }
        try
        {
            App.Cfg.Desktop.Enabled = false;
            // 图标已经还给系统了，别再让下次开机按"上次是藏着的"去藏
            App.Cfg.Desktop.IconsHidden = false;
            ConfigStore.Save(App.Cfg);
        }
        catch { }
        ConfigStore.Log("退出桌面接管：" + reason + "（系统图标已恢复）");
    }

    /// <summary>
    /// 启动时调用：上次被强杀/崩溃留下的标记，先把系统图标恢复出来。
    /// 连续崩到 3 次就不再自动接管，免得每次开机桌面都没图标。
    /// </summary>
    public static bool RecoverIfCrashed()
    {
        try
        {
            if (!File.Exists(FlagPath)) return true;

            Hotkeys.SetDesktopIconsVisible(true);
            File.Delete(FlagPath);

            var crashes = 0;
            try { if (File.Exists(CrashPath)) int.TryParse(File.ReadAllText(CrashPath).Trim(), out crashes); } catch { }
            crashes++;
            try { File.WriteAllText(CrashPath, crashes.ToString()); } catch { }

            if (crashes >= 3)
            {
                App.Cfg.Desktop.Enabled = false;
                ConfigStore.Save(App.Cfg);
                ConfigStore.Log($"检测到上次接管未正常退出（连续 {crashes} 次），已恢复系统桌面图标并停止自动接管");
                return false;
            }

            ConfigStore.Log("检测到上次接管未正常退出，已恢复系统桌面图标（本次不自动重进）");
            return false;
        }
        catch (Exception ex)
        {
            ConfigStore.Log("恢复系统桌面图标失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 进程退出/异常时统一收尾：只有我们真的隐藏过图标才去恢复。
    /// 没接管的时候不要碰桌面 —— 用户自己用 Ctrl+Alt+D 藏起来的图标，不该被程序顺手翻出来。
    /// </summary>
    public static void Shutdown(string reason)
    {
        try { RestoreSystemDesktop(reason); } catch { }
    }

    /// <summary>
    /// 退出 / 卸载时把系统桌面还原成接管前的样子：
    /// 1) 我们藏过的系统桌面图标放回来（接管状态、崩溃标记、快捷键藏的三种都算）；
    /// 2) 清掉接管标记和崩溃计数，别让下次启动又按"上次是藏着的"重来；
    /// 3) 把任务栏区域强制恢复（被强杀时内部状态是空的，靠枚举重来一遍）。
    /// 用户自己用系统方式藏的图标（我们没记录过）保持不动。
    /// </summary>
    public static bool RestoreSystemDesktop(string reason)
    {
        var changed = false;

        bool hiddenByUs;
        try
        {
            hiddenByUs = IsActive
                         || File.Exists(FlagPath)
                         || (App.Cfg?.Desktop != null && App.Cfg.Desktop.IconsHidden);
        }
        catch { hiddenByUs = IsActive; }

        try { StopWatcher(); } catch { }

        if (hiddenByUs)
        {
            try { if (Hotkeys.SetDesktopIconsVisible(true)) changed = true; }
            catch (Exception ex) { ConfigStore.Log("还原系统桌面图标失败：" + ex.Message); }
        }

        IsActive = false;
        try { if (File.Exists(FlagPath)) File.Delete(FlagPath); } catch { }
        try { if (File.Exists(CrashPath)) File.Delete(CrashPath); } catch { }

        try
        {
            if (App.Cfg?.Desktop != null)
            {
                App.Cfg.Desktop.Enabled = false;
                App.Cfg.Desktop.IconsHidden = false;
                ConfigStore.Save(App.Cfg);
            }
        }
        catch { }

        try { TaskbarGuard.RestoreAllForce(); } catch { }

        ConfigStore.Log("还原桌面：" + reason + (changed ? "（系统图标已放回）" : "（图标本来就是显示的）"));
        return changed;
    }

    /// <summary>显示器增减/分辨率变化：现在没有需要重建的窗口，主界面自己会跟着 DpiChanged 适配</summary>
    public static void OnDisplayChanged()
    {
        if (!IsActive) return;
        ConfigStore.Log("显示器变化：桌面接管无需重建（图标保持隐藏）");
    }

    // ---------------- 桌面目录监视 ----------------

    private static void StartWatcher()
    {
        StopWatcher();
        try
        {
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _debounce.Tick += (_, _) =>
            {
                _debounce.Stop();
                try { DesktopChanged?.Invoke(); } catch (Exception ex) { ConfigStore.Log("桌面刷新失败：" + ex.Message); }
            };

            foreach (var dir in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                         Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                     })
            {
                if (!Directory.Exists(dir)) continue;
                var w = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                                   NotifyFilters.LastWrite | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler h = (_, _) => ScheduleRefresh();
                w.Created += h;
                w.Deleted += h;
                w.Changed += h;
                w.Renamed += (_, _) => ScheduleRefresh();

                if (_watch1 == null) _watch1 = w; else _watch2 = w;
            }
        }
        catch (Exception ex) { ConfigStore.Log("桌面接管：监视桌面失败 " + ex.Message); }
    }

    private static void ScheduleRefresh()
    {
        var d = Application.Current?.Dispatcher;
        if (d == null) return;
        d.BeginInvoke(new Action(() =>
        {
            try { _debounce?.Stop(); _debounce?.Start(); } catch { }
        }));
    }

    private static void StopWatcher()
    {
        try { _watch1?.Dispose(); } catch { }
        try { _watch2?.Dispose(); } catch { }
        _watch1 = _watch2 = null;
        try { _debounce?.Stop(); } catch { }
        _debounce = null;
    }
}
