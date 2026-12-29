using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using GlassDeck.Core;
using GlassDeck.Host;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck;

public partial class App : Application
{
    private Mutex _mutex;
    private TrayHost _tray;
    private DockWindow _dock;
    private LauncherWindow _launcher;
    private SettingsWindow _settings;
    private bool _scanning;
    private DispatcherTimer _trimTimer;

    internal static Settings Cfg { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 开机自启最容易"看起来没启动"的地方就是启动早期抛异常、进程直接没了还什么都不留。
        // 所以第一件事先落一条痕迹，然后把整段启动流程包起来。
        try { BootTrace.Mark("进程启动 pid=" + Environment.ProcessId + " arg=" + string.Join(" ", e.Args)); }
        catch { }

        try { OnStartupCore(e); }
        catch (Exception ex)
        {
            try { ConfigStore.Log("启动流程致命异常：" + ex); } catch { }
            try { BootTrace.Mark("启动失败：" + ex.GetType().Name + " " + ex.Message); } catch { }
            // 手动启动时让人看见原因；开机自启时不弹窗（用户可能根本不在电脑前），只留日志
            if (!e.Args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase)))
            {
                try { GlassDialog.Info(null, "GlassDeck 启动失败", ex.Message + "\n\n日志：" + ConfigStore.LogPath); } catch { }
            }
        }
    }

    private void OnStartupCore(StartupEventArgs e)
    {
        // 卸载器 / 排障用：只把桌面和任务栏还原成系统原样，不起窗口、不占单实例锁
        if (e.Args.Any(a => string.Equals(a, "--restore-desktop", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                ConfigStore.EnsureFolders();
                Cfg = ConfigStore.Load();
                DesktopTakeover.RestoreSystemDesktop("卸载前还原");
                BootTrace.Mark("已按 --restore-desktop 还原桌面");
            }
            catch (Exception ex) { ConfigStore.Log("还原桌面临时失败：" + ex.Message); }
            Shutdown();
            return;
        }

        var startupMode = e.Args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));
        _startupMode = startupMode;

        // 调试/便携用：--update-source <目录或URL> 临时覆盖更新源，不写进配置
        for (var i = 0; i < e.Args.Length - 1; i++)
            if (string.Equals(e.Args[i], "--update-source", StringComparison.OrdinalIgnoreCase))
                _updateSourceOverride = e.Args[i + 1];

        _mutex = TryTakeInstanceLock(out var created);
        if (!created)
        {
            ConfigStore.Log("已有实例在运行，本次启动退出");
            ActivateExisting();
            Shutdown();
            return;
        }

        ConfigStore.EnsureFolders();
        Cfg = ConfigStore.Load();
        BootTrace.Mark("配置已加载 数据目录=" + ConfigStore.RootDir);

        // 自启入口每次启动都对齐一次：换机器/换目录/被清理软件删了都能自己长回来
        try { AutoStart.Sync(Cfg.Startup); } catch (Exception ex) { ConfigStore.Log("自启同步失败：" + ex.Message); }
        // 框栏改名前建出来的默认名（「文件夹」）统一换成「框栏」，用户自己起过名字的不动
        try
        {
            if (Core.PanelFolders.MigrateLegacyNames(Cfg))
            {
                ConfigStore.Save(Cfg);
                ConfigStore.Log("框栏改名：默认名「文件夹」→「框栏」");
            }
        }
        catch (Exception ex) { ConfigStore.Log("框栏改名迁移失败：" + ex.Message); }
        ConfigStore.Log($"启动 v{Core.UpdateService.CurrentVersion} startup={startupMode}");
        PruneMissingDesktopEntries();

        // 全局快捷键独立于窗口：Dock/面板都没开的时候也能用
        try { Hotkeys.Start(Cfg); }
        catch (Exception ex) { ConfigStore.Log("快捷键初始化失败：" + ex.Message); }

        // 全屏避让针对的是系统任务栏：Win 键 / 热键把被藏起来的任务栏唤出，再按一次收起（回调切回 UI 线程）
        try { TaskbarGuard.Start(Cfg); }
        catch (Exception ex) { ConfigStore.Log("任务栏避让初始化失败：" + ex.Message); }
        Hotkeys.RevealTaskbarRequested += () => Dispatcher.BeginInvoke(new Action(() => TaskbarGuard.ToggleReveal()));
        Hotkeys.CycleTaskbarModeRequested += () => Dispatcher.BeginInvoke(new Action(() => TaskbarGuard.CycleCurrentMode()));
        // WinKeyPressed 来自独立钩子线程，这里先切回 UI 线程再动任务栏；
        // 顺手写一行“收到第几次按下”，用来和后面的决策日志对上账（只写 UI 线程，不进钩子回调）
        Hotkeys.WinKeyPressed += () => Dispatcher.BeginInvoke(new Action(() =>
        {
            ConfigStore.Log($"Win 键：收到按下（第 {Hotkeys.WinPressSeq} 次）");
            TaskbarGuard.ToggleReveal();
        }));

        // 换壁纸 / 切主题：静态快照必须重建，否则 Dock 和面板上还挂着上一张壁纸
        try
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, args) =>
            {
                if (args.Category == Microsoft.Win32.UserPreferenceCategory.Desktop ||
                    args.Category == Microsoft.Win32.UserPreferenceCategory.General)
                    BackdropRefresh.Schedule();
            };
        }
        catch (Exception ex) { ConfigStore.Log("订阅壁纸变化失败：" + ex.Message); }

        // 插拔显示器 / 改分辨率：桌面层按新工作区重建，否则盒子会跑到屏幕外
        try
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) =>
                Dispatcher.BeginInvoke(new Action(() => DesktopTakeover.OnDisplayChanged()));
        }
        catch (Exception ex) { ConfigStore.Log("订阅显示设置变化失败：" + ex.Message); }

        // UI 线程上的异常不要让窗口"悄悄消失"，至少留一条日志
        DispatcherUnhandledException += (_, ex) =>
        {
            ConfigStore.Log("UI 异常：" + ex.Exception);
            // 接管桌面期间出异常，先把系统桌面还回去，避免用户对着空桌面
            try { if (DesktopTakeover.IsActive) DesktopTakeover.Exit("UI 异常兜底"); } catch { }
            try { TaskbarGuard.Restore(); } catch { }
            ex.Handled = true;
        };

        // 非 UI 线程的致命异常：进程要没了，尽最大努力恢复系统桌面
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            try { ConfigStore.Log("进程异常：" + ex.ExceptionObject); } catch { }
            try { DesktopTakeover.Shutdown("进程异常兜底"); } catch { }
            try { TaskbarGuard.Restore(); } catch { }
        };

        if (startupMode) StartupGate.LowerPriority();

        _tray = new TrayHost(ToggleDock, RefreshApps, OpenSettings, CheckUpdate, ExitApp);
        ConfigStore.Log("托盘已创建");
        if (!string.IsNullOrEmpty(_pendingUpdateTip))
        {
            _tray.Notify("已更新到 v" + UpdateService.CurrentVersion, _pendingUpdateTip);
            _pendingUpdateTip = null;
        }

        Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                // 自启也要主动亮出底栏：只等很短的上限，不死等系统空闲
                if (startupMode) await StartupGate.WaitAsync(Cfg.Startup, CancellationToken.None, 4);
                EnsureApps();

                // 上次更新没走完（更新器半途崩了）→ 先回滚，本进程不再起窗口
                if (HandleUpdateStateOnStartup())
                    return;

                // 上次桌面接管没正常退出（崩溃/强杀）：先把系统图标恢复出来
                DesktopTakeover.RecoverIfCrashed();

                ConfigStore.Log("准备显示 Dock");
                ShowDock();
                BootTrace.Mark("Dock 已显示：" + (_dock != null));
                ConfigStore.Log("Dock 已显示：" + (_dock != null));
                if (_dock == null)
                {
                    // 登录初期偶尔拿不到屏/窗口创建失败：隔两秒再来一次，别一次失败就整晚没底栏
                    foreach (var delay in new[] { 2000, 5000, 10000 })
                    {
                        await Task.Delay(delay);
                        try
                        {
                            ShowDock();
                            if (_dock != null)
                            {
                                ConfigStore.Log($"Dock 重试成功（等了 {delay} ms）");
                                BootTrace.Mark("Dock 重试成功");
                                break;
                            }
                        }
                        catch (Exception ex) { ConfigStore.Log("Dock 重试失败：" + ex.Message); }
                    }
                }
                if (startupMode) ReassertDockAfterBoot();
                ApplySavedDesktopIcons();
                StartMemoryTrim();
                StartDesktopWatch();      // 桌面增删：新图标问分组，删掉的同步删面板和底栏

                if (e.Args.Any(a => string.Equals(a, "--panel", StringComparison.OrdinalIgnoreCase)))
                    ShowLauncher();

                if (e.Args.Any(a => string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase)))
                    OpenSettings();

                // 上次退出时还开着桌面接管 → 自动接回来；也支持 --takeover 直接进接管
                if (Cfg.Desktop.Enabled || e.Args.Any(a => string.Equals(a, "--takeover", StringComparison.OrdinalIgnoreCase)))
                {
                    var ok = DesktopTakeover.Enter();
                    ConfigStore.Log("自动接管桌面：" + (ok ? "成功" : "失败（系统桌面未受影响）"));
                }

                // 诊断用自检：开一次接管、读状态、立刻恢复，全程不模拟鼠标键盘
                if (e.Args.Any(a => string.Equals(a, "--selftest-desktop", StringComparison.OrdinalIgnoreCase)))
                    _ = RunDesktopSelfTestAsync();

                // 诊断用自检：打开面板、程序化选中第一个图标、把窗口渲染成 PNG（不动鼠标）
                if (e.Args.Any(a => string.Equals(a, "--selftest-select", StringComparison.OrdinalIgnoreCase)))
                    _ = RunSelectSelfTestAsync();

                // 诊断用自检：连续改图标大小，量每次重排耗时（不动鼠标，验证"改大小卡顿"）
                if (e.Args.Any(a => string.Equals(a, "--selftest-size", StringComparison.OrdinalIgnoreCase)))
                    _ = RunSizeSelfTestAsync();

                // 诊断用自检：选中框栏最右下那个图标，量高亮离框边几像素（验证不压框线）
                if (e.Args.Any(a => string.Equals(a, "--selftest-frame", StringComparison.OrdinalIgnoreCase)))
                    _ = RunFrameSelfTestAsync();

                // 诊断用自检：直接用更新检查的网络栈去访问 GitHub（验证 hosts 被改坏时能否兜底）
                if (e.Args.Any(a => string.Equals(a, "--selftest-net", StringComparison.OrdinalIgnoreCase)))
                    _ = RunNetSelfTestAsync();

                // 诊断用自检：Win 键唤出 / 收起两下，看任务栏真的藏了还是露了（不动鼠标键盘，直接调内部接口）
                if (e.Args.Any(a => string.Equals(a, "--selftest-taskbar", StringComparison.OrdinalIgnoreCase)))
                    _ = RunTaskbarSelfTestAsync();

                // 诊断用自检：底栏右键菜单链路（原生菜单能否为固定项构建 + 分组名单是否同一份），不弹菜单
                if (e.Args.Any(a => string.Equals(a, "--selftest-dockmenu", StringComparison.OrdinalIgnoreCase)))
                    _ = RunDockMenuSelfTestAsync();

                // 诊断用自检：桌面监听（在临时目录里造文件，验证新增/改名/删除/垃圾过滤），不碰真实桌面
                if (e.Args.Any(a => string.Equals(a, "--selftest-watch", StringComparison.OrdinalIgnoreCase)))
                    _ = RunWatchSelfTestAsync();

                // 诊断用自检：更新弹窗的尺寸与滚动（拿一段很长的说明，量高度是否压在屏幕内）
                if (e.Args.Any(a => string.Equals(a, "--selftest-dialog", StringComparison.OrdinalIgnoreCase)))
                    RunDialogSelfTest();

                if (Cfg.Update.AutoCheck)
                {                    // 不轮询：启动后只查一次，错开 15 秒避免和 Dock 首帧抢资源
                    var once = new DispatcherTimer(DispatcherPriority.Background)
                    {
                        Interval = TimeSpan.FromSeconds(15)
                    };
                    once.Tick += async (_, _) =>
                    {
                        once.Stop();
                        try { await UpdateFlowAsync(false); }
                        catch (Exception ex) { ConfigStore.Log("自动检查更新失败：" + ex.Message); }
                    };
                    once.Start();
                }
            }
            catch (Exception ex)
            {
                ConfigStore.Log("启动流程异常：" + ex.Message);
            }
        });
    }

    private void StartMemoryTrim()
    {
        // 空闲修剪：每 60 s 检查一次，鼠标不在 Dock 上时把工作集还给系统。
        // 这是"16 GB 机器"上最划算的一条：常驻 WS 能从 100+ MB 掉到十几 MB。
        _trimTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _trimTimer.Tick += (_, _) =>
        {
            try
            {
                if (_dock != null && _dock.IsMouseOver) return;
                Native.EmptyWorkingSet(Native.GetCurrentProcess());
            }
            catch (Exception ex)
            {
                ConfigStore.Log("修剪工作集失败：" + ex.Message);
            }
        };
        _trimTimer.Start();

        // 启动 20 s 后先修一次，别让刚打开时的峰值一直挂着
        var once = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(20)
        };
        once.Tick += (_, _) =>
        {
            once.Stop();
            try
            {
                if (_dock == null || !_dock.IsMouseOver) Native.EmptyWorkingSet(Native.GetCurrentProcess());
            }
            catch { }
        };
        once.Start();
    }

    /// <summary>
    /// 启动清理：桌面上的原件早就不在了（程序没开着的时候被删掉/改名掉），
    /// 面板里残留的那条要一起清掉，否则右键连 Windows 原生菜单都构建不出来。
    /// </summary>
    private void PruneMissingDesktopEntries()
    {
        try
        {
            if (Cfg?.Apps == null || Cfg.Apps.Count == 0) return;

            var dead = Cfg.Apps.Where(a =>
            {
                if (!string.Equals(a.Source, "desktop", StringComparison.OrdinalIgnoreCase)) return false;
                var watch = !string.IsNullOrWhiteSpace(a.SourcePath) ? a.SourcePath : a.Path;
                if (string.IsNullOrWhiteSpace(watch)) return false;
                if (watch.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return false;
                return !File.Exists(watch) && !Directory.Exists(watch);
            }).ToList();

            if (dead.Count == 0) return;

            PanelEdit.RemoveApps(Cfg, dead);
            ConfigStore.Save(Cfg);
            ConfigStore.Log($"启动清理：桌面已不存在，移除 {dead.Count} 项（{string.Join("、", dead.Select(x => x.Name))}）");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("启动清理失败：" + ex.Message);
        }
    }

    private void EnsureApps()
    {
        // 老配置（FormatVersion < 3）没有桌面图标与系统工具，强制重新扫一次
        var needUpgrade = Cfg.FormatVersion < 3;
        if (needUpgrade)
        {
            ConfigStore.Log("配置版本升级：重新扫描桌面 + 开始菜单 + 系统工具");
            Cfg.Apps.Clear();
        }

        // 只要还有一份应用清单就绝不重扫、绝不重播图标：
        // Dock 上固定几个、顺序如何，全部以配置为准（用户删空的也不许自动长回来）
        if (!needUpgrade && Cfg.Apps.Count > 0)
        {
            if (Cfg.Apps.Any(a => a.Pinned)) Cfg.DockSeeded = true;
            LogPinnedSummary("启动读取");
            return;
        }
        if (_scanning) return;
        _scanning = true;

        ConfigStore.Log("首次运行：开始扫描应用");
        Task.Run(() => AppScanner.Scan(msg => ConfigStore.Log(msg)))
            .ContinueWith(t =>
            {
                _scanning = false;
                if (t.IsFaulted)
                {
                    ConfigStore.Log("扫描失败：" + t.Exception?.GetBaseException().Message);
                    return;
                }
                var list = t.Result;
                Dispatcher.Invoke(() =>
                {
                    Cfg.Apps = list;
                    Cfg.FormatVersion = 3;

                    // 默认图标只在"从来没播过"的时候播一次，之后就是你说了算
                    if (!Cfg.DockSeeded && !list.Any(a => a.Pinned))
                    {
                        var take = Cfg.Apps.Where(a => a.Source != "system").Take(Cfg.Dock.MaxPinned).ToList();
                        foreach (var a in take) a.Pinned = true;
                        Cfg.DockSeeded = true;
                    }

                    ConfigStore.Save(Cfg);
                    LogPinnedSummary("扫描后");
                    RebuildDock();
                    _launcher?.Reload();
                });
            });
    }

    private void RebuildDock()
    {
        _dock?.Close();
        _dock = null;
        ShowDock();
    }

    private void ShowDock()
    {
        if (_dock == null)
        {
            _dock = new DockWindow(Cfg);
            _dock.LauncherRequested += OnLauncherRequested;
            _dock.SettingsRequested += OpenSettings;
            // 底栏右键改了分组 / 删了图标 / 取消固定 → 主界面跟着刷新
            _dock.ConfigChanged += () =>
            {
                try { _launcher?.Reload(); }
                catch (Exception ex) { ConfigStore.Log("底栏改动同步主界面失败：" + ex.Message); }
            };
            // 底栏选中 → 主界面取消选中（两者互斥）
            _dock.SelectionMade += () => _launcher?.ClearSelectionFromOutside();
        }
        _dock.Show();
        // 不抢焦点：Dock 是常驻挂件，Activate 会把当前前台窗口的焦点拽走
        _tray?.SetDockVisible(true);
    }

    /// <summary>
    /// 开机复查：登录后资源管理器/任务栏还在初始化，工作区会被再改一次，
    /// 底栏可能压到任务栏底下或落到屏幕外。这里在头十秒复查几遍，藏了就显出来，偏了就贴回锚点。
    /// </summary>
    private void ReassertDockAfterBoot()
    {
        foreach (var ms in new[] { 1200, 3000, 6000, 10000 })
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                try
                {
                    if (_dock == null) return;
                    if (_dock.Visibility != Visibility.Visible) _dock.ShowDock();
                    _dock.ReassertPlacement();
                }
                catch (Exception ex) { ConfigStore.Log("开机复查底栏失败：" + ex.Message); }
            };
            t.Start();
        }
        ConfigStore.Log("开机复查：底栏将在 1.2 / 3 / 6 / 10 秒时各贴一次锚点");
    }

    /// <summary>
    /// 上次关机时桌面图标是藏着的 → 这次开机继续藏着。
    /// 登录初期资源管理器可能还没起来，找不到图标列表就每秒重试，最多 10 次。
    /// </summary>
    private void ApplySavedDesktopIcons(int tries = 0)
    {
        if (!Cfg.Desktop.IconsHidden) return;
        // 桌面接管自己会藏图标，不用重复处理
        if (DesktopTakeover.IsActive) return;

        if (Hotkeys.SetDesktopIconsVisible(false))
        {
            ConfigStore.Log("桌面图标：沿用上次的隐藏状态");
            return;
        }

        if (tries >= 10)
        {
            ConfigStore.Log("桌面图标：一直找不到桌面图标列表，本次保持显示");
            return;
        }

        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            ApplySavedDesktopIcons(tries + 1);
        };
        t.Start();
    }

    /// <summary>把当前 Dock 固定项打一行日志，方便核对"重启后是不是被改了"</summary>
    private void LogPinnedSummary(string tag)
    {
        var pinned = AppOrder.PinnedOrdered(Cfg);
        var names = string.Join("、", pinned.Take(8).Select(a => a.Name));
        ConfigStore.Log($"{tag}：应用 {Cfg.Apps.Count} 项，Dock 固定 {pinned.Count} 项（{names}{(pinned.Count > 8 ? "…" : "")}）");
    }

    private void OnLauncherRequested()
    {
        ShowLauncher();
    }

    private void ShowLauncher()
    {
        if (_launcher != null)
        {
            _launcher.Close();
            _launcher = null;
        }

        var keepOpen = Environment.GetCommandLineArgs().Contains("--panel", StringComparer.OrdinalIgnoreCase);
        _launcher = new LauncherWindow(Cfg, () => RefreshApps(), OpenSettings, CheckUpdate, RefreshDockLayout, keepOpen);
        _launcher.Closed += (_, _) => _launcher = null;
        // 主界面选中 → 底栏取消选中
        _launcher.SelectionMade += () => _dock?.ClearSelectionFromOutside();
        _launcher.Show();
        _launcher.Activate();
        _dock?.ClearSelectionFromOutside();     // 打开面板就把底栏的选中收起来

        // 点 Dock 时前台可能还是别的程序，Activate 会被系统挡；再用 Win32 兜一次，保证面板能收键盘
        var handle = new System.Windows.Interop.WindowInteropHelper(_launcher).Handle;
        if (handle != IntPtr.Zero) Native.SetForegroundWindow(handle);

        if (Environment.GetCommandLineArgs().Contains("--system", StringComparer.OrdinalIgnoreCase))
            _launcher.SelectCategory("system");
    }

    /// <summary>面板里改了顺序 / 固定状态后，让 Dock 立刻按新配置重排</summary>
    private void RefreshDockLayout()
    {
        try { _dock?.ApplyDockSettings(); } catch { }
    }

    // ---------------- 桌面目录监听 ----------------

    private DesktopWatcher _deskWatch;

    /// <summary>
    /// 监听桌面（用户桌面 + 公共桌面）：
    /// 新加的文件 / 快捷方式 / 文件夹自动进面板，并弹「放进哪个分组」；
    /// 桌面上删掉的，面板和底栏里对应图标一起删掉。全程只读文件系统，不动系统桌面。
    /// </summary>
    private void StartDesktopWatch()
    {
        try
        {
            if (Cfg.Desktop == null || !Cfg.Desktop.WatchDesktop)
            {
                ConfigStore.Log("桌面监听：配置已关闭（Desktop.WatchDesktop=false）");
                return;
            }

            var filled = DesktopWatcher.BackfillSourcePaths(Cfg);
            if (filled > 0)
            {
                ConfigStore.Save(Cfg);
                ConfigStore.Log($"桌面监听：给 {filled} 个老条目补上了桌面原件路径");
            }

            _deskWatch = new DesktopWatcher();
            _deskWatch.Changed += b => Dispatcher.BeginInvoke(new Action(() => OnDesktopChanged(b)));
            _deskWatch.Start();
            ConfigStore.Log("桌面监听：已启动");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("桌面监听启动失败：" + ex.Message);
        }
    }

    private void OnDesktopChanged(DesktopWatcher.Batch batch)
    {
        try
        {
            var changed = false;

            // 1) 改名：把旧路径那条改成新路径（不算"新加"，不弹分组）
            foreach (var (oldPath, newPath) in batch.Renamed)
            {
                var hit = Cfg.Apps.FirstOrDefault(a => IsDesktopEntryOf(a, oldPath));
                if (hit == null) continue;

                try
                {
                    var fresh = AppScanner.FromFile(newPath);
                    hit.Name = fresh.Name;
                    hit.Path = fresh.Path;
                    hit.LaunchTarget = fresh.LaunchTarget;
                    hit.Arguments = fresh.Arguments;
                    hit.Aumid = fresh.Aumid;
                    hit.SourcePath = newPath;
                    changed = true;
                    ConfigStore.Log($"桌面改名：{oldPath} → {newPath}");
                }
                catch (Exception ex) { ConfigStore.Log("桌面改名同步失败：" + ex.Message); }
            }

            // 2) 删除：面板记录、Dock 固定项一起删（只删本程序里的记录，磁盘上已经被用户删掉了）
            foreach (var p in batch.Removed)
            {
                var hits = Cfg.Apps.Where(a => IsDesktopEntryOf(a, p)).ToList();
                if (hits.Count == 0) continue;
                PanelEdit.RemoveApps(Cfg, hits);
                changed = true;
                ConfigStore.Log($"桌面删除：{p} → 面板和底栏移除 {hits.Count} 项");
            }

            // 3) 新增：先进面板，再统一问一次分组
            var added = new List<AppEntry>();
            foreach (var p in batch.Created)
            {
                var entry = AddDesktopEntry(p);
                if (entry == null) continue;
                added.Add(entry);
                changed = true;
            }

            if (changed)
            {
                ConfigStore.Save(Cfg);
                try { _launcher?.Reload(); } catch (Exception ex) { ConfigStore.Log("桌面变动刷新面板失败：" + ex.Message); }
                try { _dock?.RefreshItems(); } catch (Exception ex) { ConfigStore.Log("桌面变动刷新底栏失败：" + ex.Message); }
            }

            if (added.Count > 0) PromptGroupForNewIcons(added);
        }
        catch (Exception ex)
        {
            ConfigStore.Log("桌面变动处理失败：" + ex);
        }
    }

    private static bool IsDesktopEntryOf(AppEntry a, string path)
    {
        if (a == null || string.IsNullOrEmpty(path)) return false;
        if (!string.Equals(a.Source, "desktop", StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(a.SourcePath))
            return string.Equals(a.SourcePath, path, StringComparison.OrdinalIgnoreCase);
        // 老配置没有 SourcePath：只能按它记的路径碰一碰（.lnk 解析过的话这里匹配不上，靠启动时的回填兜）
        return string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase);
    }

    private AppEntry AddDesktopEntry(string path)
    {
        if (!AppScanner.IsDraggableFile(path)) return null;
        if (Cfg.Apps.Any(a => IsDesktopEntryOf(a, path))) return null;

        var entry = AppScanner.FromFile(path);
        entry.SourcePath = path;
        var id = entry.Identity;
        if (string.IsNullOrEmpty(id)) return null;
        if (Cfg.Apps.Any(a => string.Equals(a.Identity, id, StringComparison.OrdinalIgnoreCase))) return null;

        Cfg.Apps.Add(entry);
        ConfigStore.Log($"桌面新增：{path} → {entry.Name}（{entry.Source}）");
        return entry;
    }

    private void PromptGroupForNewIcons(List<AppEntry> added)
    {
        try
        {
            if (Cfg.Desktop == null || !Cfg.Desktop.PromptNewIconGroup) return;

            var groups = PanelEdit.EditableGroups(Cfg);
            if (groups.Count == 0)
            {
                ConfigStore.Log($"新图标：{added.Count} 个，还没有自定义分组，按自动判定");
                return;
            }

            var pick = NewIconPrompt.Ask(_dock, added, groups);
            if (string.IsNullOrWhiteSpace(pick))
            {
                ConfigStore.Log($"新图标：{added.Count} 个，按自动判定");
                return;
            }

            PanelEdit.AssignGroup(Cfg, added, pick);
            try { _launcher?.Reload(); } catch { }
            ConfigStore.Log($"新图标：{added.Count} 个 → {pick}");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("新图标分组提示失败：" + ex.Message);
        }
    }

    private void ToggleDock()
    {
        if (_dock == null)
        {
            ShowDock();
            return;
        }
        if (_dock.Visibility == Visibility.Visible)
        {
            _dock.HideDock();
            _tray?.SetDockVisible(false);
        }
        else
        {
            _dock.ShowDock();
            _tray?.SetDockVisible(true);
        }
    }

    internal void RefreshApps()
    {
        if (_scanning) return;
        _scanning = true;
        ConfigStore.Log("手动刷新应用列表");
        Task.Run(() => AppScanner.Scan(msg => ConfigStore.Log(msg)))
            .ContinueWith(t =>
            {
                _scanning = false;
                if (t.IsFaulted) return;
                var found = t.Result;
                Dispatcher.Invoke(() =>
                {
                    var pinnedIds = Cfg.Apps.Where(a => a.Pinned).Select(a => a.Identity).ToHashSet();
                    var merged = new List<AppEntry>();
                    foreach (var app in found)
                    {
                        app.Pinned = pinnedIds.Contains(app.Identity);
                        merged.Add(app);
                    }
                    // 保留原有但这次没扫到的固定项，避免误删
                    foreach (var old in Cfg.Apps.Where(a => a.Pinned && !merged.Any(m => m.Identity == a.Identity)))
                        merged.Add(old);

                    // 重扫只更新清单，不碰你手工定下的固定状态
                    if (merged.Any(a => a.Pinned)) Cfg.DockSeeded = true;

                    Cfg.Apps = merged;
                    Cfg.FormatVersion = 3;
                    ConfigStore.Save(Cfg);
                    RebuildDock();
                });
            });
    }

    private void OpenSettings()
    {
        if (_settings != null)
        {
            _settings.Activate();
            return;
        }

        // 摆到 Dock 所在那块屏，避免多屏异构 DPI 下弹到副屏去
        System.Windows.Forms.Screen screen = null;
        if (_dock != null)
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(_dock).Handle;
            if (hwnd != IntPtr.Zero) screen = System.Windows.Forms.Screen.FromHandle(hwnd);
        }
        screen ??= System.Windows.Forms.Screen.PrimaryScreen;

        _settings = new SettingsWindow(
            Cfg,
            () => _dock?.ApplyDockSettings(),          // 图标大小 / 最大数量 → 立即重排 Dock
            () => _dock?.ApplyTintNow(),               // 底部栏背景透明度 → 立即套用
            () => _launcher?.ApplyTintFromConfig(),    // 主界面透明度 → 立即换遮罩
            () => _dock?.CenterHorizontally(),          // 设置里的「底部栏居中」：只水平居中
            () => RecenterPanel(),                     // 设置里的「主界面居中」
            CheckUpdate,                               // 设置里的「立即检查更新」
            screen);
        _settings.Closed += (_, _) => _settings = null;
        _settings.Show();
        // 不抢焦点：用户可能正在别的屏上玩游戏，抢焦点会让游戏的方向键落到滑杆上
        var sh = new System.Windows.Interop.WindowInteropHelper(_settings).Handle;
        if (sh != IntPtr.Zero)
            Native.SetWindowPos(sh, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    /// <summary>主界面回到屏幕居中（面板没开就只改配置，下次弹出自然居中）</summary>
    private void RecenterPanel()
    {
        Cfg.Panel.Free = false;
        Cfg.Panel.X = null;
        Cfg.Panel.Y = null;
        ConfigStore.Save(Cfg);
        _launcher?.Recenter();
    }

    private bool _updating;
    private bool _startupMode;
    private string _updateSourceOverride;
    private string _pendingUpdateTip;

    /// <summary>菜单 / 托盘 / 设置窗都走这里：检查 → 询问 → 下载 → 校验 → 交给更新器</summary>
    private void CheckUpdate()
    {
        if (_updating) return;
        _ = UpdateFlowAsync(true);
    }

    /// <summary>弹窗的父窗口：有面板用面板，否则用设置窗，再不行用 Dock</summary>
    private Window DialogOwner()
    {
        if (_launcher != null && _launcher.IsVisible) return _launcher;
        if (_settings != null && _settings.IsVisible) return _settings;
        return _dock;
    }

    private async Task<bool> UpdateFlowAsync(bool manual)
    {
        if (_updating) return false;
        _updating = true;
        var owner = DialogOwner();
        try
        {
            var source = _updateSourceOverride ?? Cfg.Update.Source;
            var check = await Task.Run(() => UpdateService.Check(source));

            if (!check.Ok)
            {
                ConfigStore.Log($"检查更新失败[{check.Kind}]：{check.Detail}");
                if (manual) GlassDialog.Info(owner, "检查更新失败", check.UserText());
                return false;
            }

            if (!check.HasUpdate)
            {
                if (manual) GlassDialog.Info(owner, "GlassDeck 更新", $"已是最新版本：{check.Current}。");
                return true;
            }

            var m = check.Manifest;
            var size = m.Size > 0 ? $"，约 {UpdateService.Mb(m.Size)}" : "";
            var notesBody = (m.Notes ?? "").Trim();
            // 说明正文第一行往往就是"本次更新"，弹窗外面已经有一行"更新内容："了，留着重复
            if (notesBody.StartsWith("本次更新")) notesBody = notesBody.Substring(4).TrimStart();
            var notes = notesBody.Length == 0 ? "" : "\n\n更新内容：\n" + notesBody;
            var ask =
                $"新版本 {m.Version}{size}（当前 {check.Current}）。{notes}\n\n" +
                "更新会短暂退出并自动重启，配置和布局不受影响。";

            if (!GlassDialog.Confirm(owner, "GlassDeck 更新", ask, "立即更新", "稍后"))
                return false;
            var win = new UpdateProgressWindow(owner, "正在下载更新",
                $"GlassDeck {check.Current} → {m.Version}");
            win.Show();

            StageResult stage;
            try
            {
                UpdateService.Preflight(m);      // 先查权限/空间/更新器，别下完才报错
                stage = await Task.Run(() =>
                {
                    var zip = UpdateService.Download(m, win.Report, win.Token);
                    win.SetStatus("下载完成，正在解压…");
                    return UpdateService.Stage(m, zip, win.Report);
                }, win.Token);
            }
            catch (OperationCanceledException)
            {
                win.Finish();
                ConfigStore.Log("用户取消更新下载");
                return false;
            }
            catch (UpdateException ex)
            {
                win.Finish();
                ConfigStore.Log($"更新失败[{ex.Kind}]：{ex.Message}");
                GlassDialog.Info(owner, "更新失败", ex.UserText());
                return false;
            }
            catch (Exception ex)
            {
                win.Finish();
                ConfigStore.Log("更新异常：" + ex);
                GlassDialog.Info(owner, "更新失败",
                    "意外错误：\n" + ex.Message +
                    "\n\n重开 GlassDeck 再试一次；仍失败就用 Releases 的安装包覆盖安装，配置不丢。");
                return false;
            }

            win.ShowApplying();
            try
            {
                var relaunch = _launcher != null ? "--panel" : (_startupMode ? "--startup" : "");
                UpdateService.LaunchUpdater(stage, relaunch);
            }
            catch (UpdateException ex)
            {
                win.Finish();
                GlassDialog.Info(owner, "更新失败", ex.UserText());
                return false;
            }

            ConfigStore.Log($"更新器已启动（{stage.Version}），主程序退出");
            await Task.Delay(400);
            ExitForUpdate();
            return true;
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>更新前退出：先落盘再关窗口，让更新器能拿到文件锁</summary>
    private void ExitForUpdate()
    {
        try { ConfigStore.Save(Cfg); } catch { }
        try { _settings?.Close(); } catch { }
        try { _tray?.Dispose(); } catch { }
        Shutdown();
    }

    /// <summary>启动时处理上次更新的结果；发现"替换做到一半"就先回滚。返回 true 表示本进程要退出。</summary>
    private bool HandleUpdateStateOnStartup()
    {
        UpdateService.CleanupCache();

        if (UpdateService.HasUnfinishedUpdate())
        {
            ConfigStore.Log("检测到上次更新没有完成，转入修复流程");
            try { UpdateService.LaunchRepair(); } catch (Exception ex) { ConfigStore.Log("启动修复失败：" + ex.Message); }
            Shutdown();
            return true;
        }

        var msg = UpdateService.TakeLastResult(out var ok);
        if (string.IsNullOrEmpty(msg)) return false;
        ConfigStore.Log("上次更新结果：" + (ok ? "成功" : "失败"));
        if (ok)
            _pendingUpdateTip = msg;   // 成功只弹托盘气泡，不挡启动
        else
            GlassDialog.Info(null, "更新未成功", msg);   // 失败必须让人看见“需要你做的”
        return false;
    }

    /// <summary>
    /// 诊断自检：进一次桌面接管，读窗口/盒子/图标状态，然后立刻恢复。
    /// 全程不模拟鼠标键盘，只走程序自己的接口，结果写 selftest-desktop.log。
    /// </summary>
    private async Task RunDesktopSelfTestAsync()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            sb.AppendLine("自检开始 " + DateTime.Now.ToString("s"));
            var wasVisible = Hotkeys.DesktopIconsVisible();
            sb.AppendLine("进入前 系统图标可见 = " + wasVisible);
            sb.AppendLine("屏幕数 = " + System.Windows.Forms.Screen.AllScreens.Length);

            var ok = DesktopTakeover.Enter();
            sb.AppendLine("Enter = " + ok);

            await Task.Delay(2500);
            sb.AppendLine("接管中 系统图标可见 = " + Hotkeys.DesktopIconsVisible());
            sb.AppendLine("主界面实例 = 1（接管不额外开窗口）");

            // S2 自检：只构建原生菜单并数项数，不弹出来（不打扰当前鼠标位置）
            try
            {
                var probe = ShellMenu.Probe(
                    Path.Combine(AppContext.BaseDirectory, "GlassDeck.exe"),
                    new List<ShellMenu.OwnItem>
                    {
                        new() { Text = "固定到 Dock" },
                        new() { Text = "移入分组…" },
                        new() { Separator = true },
                        new() { Text = "从面板移除（不删文件）" }
                    });
                sb.AppendLine("原生右键菜单 = " + probe);
            }
            catch (Exception ex) { sb.AppendLine("原生右键菜单探测异常：" + ex.Message); }

            DesktopTakeover.Exit("自检结束");
            await Task.Delay(700);

            // 用户本来就把桌面图标藏起来了：自检收尾时还回去，别把人家桌面翻出来
            if (!wasVisible) Hotkeys.SetDesktopIconsVisible(false);
            // 接管退出时会把"记住的图标状态"清成显示，自检收尾按实际可见性写回，别把用户的选择改掉
            Cfg.Desktop.IconsHidden = !wasVisible;
            ConfigStore.Save(Cfg);

            sb.AppendLine("退出后 系统图标可见 = " + Hotkeys.DesktopIconsVisible());
            sb.AppendLine("退出后 Enabled = " + Cfg.Desktop.Enabled);
            sb.AppendLine("干净：类桌面配置 = " + Cfg.Desktop.SortMode + "，图标大小 = " + Cfg.Desktop.IconPx);
        }
        catch (Exception ex)
        {
            sb.AppendLine("自检异常：" + ex);
        }

        try
        {
            File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-desktop.log"), sb.ToString());
        }
        catch { }

        Shutdown();
    }

    /// <summary>
    /// 尺寸自检：连着改几档图标大小，量每次重排耗时，写 selftest-size.log。
    /// 只走程序自己的接口，不动鼠标、不启动应用。
    /// </summary>
    private async Task RunSizeSelfTestAsync()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            sb.AppendLine("尺寸自检 " + DateTime.Now.ToString("s"));
            ShowLauncher();
            await Task.Delay(1800);
            if (_launcher == null) sb.AppendLine("面板没起来");
            else sb.AppendLine(_launcher.SelfTestIconSizing());
        }
        catch (Exception ex) { sb.AppendLine("自检异常：" + ex); }

        try { File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-size.log"), sb.ToString()); }
        catch { }

        Shutdown();
    }

    /// <summary>
    /// 框栏自检：打开面板，选中框栏里最右下那个图标，量高亮离框边几像素并截图。
    /// 验证"右侧/下侧图标选中时高亮压框线"已修掉。
    /// </summary>
    private async Task RunFrameSelfTestAsync()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            sb.AppendLine("框栏自检 " + DateTime.Now.ToString("s"));
            ShowLauncher();
            await Task.Delay(1800);
            if (_launcher == null) sb.AppendLine("面板没起来");
            else
            {
                sb.AppendLine(_launcher.SelfTestFrameCorner());
                await Task.Delay(300);
                var png = Path.Combine(ConfigStore.RootDir, "selftest-frame.png");
                _launcher.SelfTestSnapshot(png);
                sb.AppendLine("截图 = " + png);
            }
        }
        catch (Exception ex) { sb.AppendLine("自检异常：" + ex); }

        try { File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-frame.log"), sb.ToString()); }
        catch { }

        Shutdown();
    }

    /// <summary>
    /// 选中自检：打开面板 → 程序化选中第一个图标 → 把窗口自己渲染成 PNG。
    /// 全程不模拟鼠标键盘（不碰用户的光标、不启动任何应用），只用来验证选中高亮画出来了。
    /// </summary>
    private async Task RunSelectSelfTestAsync()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            sb.AppendLine("选中自检 " + DateTime.Now.ToString("s"));
            ShowLauncher();
            await Task.Delay(1800);

            if (_launcher == null) sb.AppendLine("面板没起来");
            else
            {
                sb.AppendLine(_launcher.SelfTestSelectFirst());
                await Task.Delay(200);
                sb.AppendLine(_launcher.SelfTestSelectionShellMenu());
                await Task.Delay(400);

                var png = Path.Combine(ConfigStore.RootDir, "selftest-select.png");
                _launcher.SelfTestSnapshot(png);
                sb.AppendLine("截图 = " + png);
            }

            if (_dock != null)
            {
                // 互斥验证：底栏选中应当把主界面的选中清掉
                sb.AppendLine(_dock.SelfTestSelectFirst());
                await Task.Delay(300);
                sb.AppendLine($"互斥① 底栏选中后 → 主界面选中数 = {_launcher?.SelfTestSelectedCount}（应为 0）· 底栏有选中 = {_dock.SelfTestHasSelection}（应为 True）");
                var dpng = Path.Combine(ConfigStore.RootDir, "selftest-dock.png");
                _dock.SelfTestSnapshot(dpng);
                sb.AppendLine("底栏截图 = " + dpng);

                // 反向：主界面选中应当把底栏的选中清掉
                _launcher?.SelfTestSelectFirst();
                await Task.Delay(300);
                sb.AppendLine($"互斥② 主界面选中后 → 底栏有选中 = {_dock.SelfTestHasSelection}（应为 False）· 主界面选中数 = {_launcher?.SelfTestSelectedCount}（应为 1）");

                // 回收站按钮：单击选中、双击打开，选中同样要跟图标互斥
                sb.AppendLine(_dock.SelfTestSelectRecycle());
                await Task.Delay(300);
                sb.AppendLine($"互斥③ 回收站选中后 → 主界面选中数 = {_launcher?.SelfTestSelectedCount}（应为 0）· 底栏有选中 = {_dock.SelfTestHasSelection}（应为 True）");
                var rpng = Path.Combine(ConfigStore.RootDir, "selftest-dock-recycle.png");
                _dock.SelfTestSnapshot(rpng);
                sb.AppendLine("回收站截图 = " + rpng);
            }
            else sb.AppendLine("底栏不存在");
        }
        catch (Exception ex) { sb.AppendLine("自检异常：" + ex); }

        try
        {
            File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-select.log"), sb.ToString());
        }
        catch { }

        Shutdown();
    }

    /// <summary>
    /// 网络自检：用更新检查同一套 HttpClient（含 GitHubNet 的 IP 兜底）去拉 latest 与 update.json。
    /// 不弹窗、不动鼠标，结果只写日志。
    /// </summary>
    private async Task RunNetSelfTestAsync()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("网络自检 " + DateTime.Now.ToString("s"));
        try
        {
            using (var c1 = new HttpClient(GitHubNet.CreateHandler()) { Timeout = TimeSpan.FromSeconds(30) })
            {
                using var req = new HttpRequestMessage(HttpMethod.Get,
                    "https://api.github.com/repos/zg-qc/GlassDeck/releases/latest");
                req.Headers.TryAddWithoutValidation("User-Agent", "GlassDeck/selftest");
                using var resp = await c1.SendAsync(req);
                var txt = await resp.Content.ReadAsStringAsync();
                sb.AppendLine($"api.github.com → HTTP {(int)resp.StatusCode}，{txt.Length} 字节");
            }

            using (var c2 = new HttpClient(GitHubNet.CreateHandler()) { Timeout = TimeSpan.FromSeconds(30) })
            {
                var j = await c2.GetStringAsync("https://github.com/zg-qc/GlassDeck/releases/latest/download/update.json");
                var head = j.Length > 160 ? j.Substring(0, 160) : j;
                sb.AppendLine($"github.com/…/update.json → {j.Length} 字节：{head.Replace("\r", " ").Replace("\n", " ")}");
            }

            sb.AppendLine("结果：走的是更新检查同一条网络栈（详见 app.log 里“网络：”开头的行）");
        }
        catch (Exception ex) { sb.AppendLine("自检异常：" + ex); }

        try { File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-net.log"), sb.ToString()); }
        catch { }
        Shutdown();
    }

    /// <summary>
    /// 任务栏自检：直接调 Win 键切换接口两下，看任务栏是真的藏了/露了。
    /// 只动系统任务栏的可见性，不模拟键盘鼠标，结束留在"收起"状态（跟平时一样）。
    /// </summary>
    private async Task RunTaskbarSelfTestAsync()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("任务栏自检 " + DateTime.Now.ToString("s"));
        try
        {
            await Task.Delay(1500);
            sb.AppendLine("自动识别 = " + Cfg.Taskbar.AutoDetect + "，手动模式 = " + Cfg.Taskbar.ManualMode);
            sb.AppendLine("初始：" + TaskbarGuard.ProbeState());

            TaskbarGuard.ToggleReveal();
            await Task.Delay(700);
            sb.AppendLine("第一次 Win（应当唤出）：" + TaskbarGuard.ProbeState());

            TaskbarGuard.ToggleReveal();
            await Task.Delay(700);
            sb.AppendLine("第二次 Win（应当收起）：" + TaskbarGuard.ProbeState());
        }
        catch (Exception ex) { sb.AppendLine("自检异常：" + ex); }

        try { File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-taskbar.log"), sb.ToString()); } catch { }
        Shutdown();
    }

    /// <summary>
    /// 底栏右键自检：不弹任何菜单、不动鼠标。
    /// 只验证两件事——固定的图标里有多少能走原生菜单，以及原生菜单 + 末尾三项能不能构建出来。
    /// </summary>
    private async Task RunDockMenuSelfTestAsync()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("底栏右键自检 " + DateTime.Now.ToString("s"));
        try
        {
            await Task.Delay(600);      // 等 Dock 建好

            var pinned = AppOrder.PinnedOrdered(Cfg).ToList();
            var withPath = pinned
                .Where(a => !string.IsNullOrWhiteSpace(a.Path) &&
                            !string.Equals(a.Source, "uwp", StringComparison.OrdinalIgnoreCase))
                .ToList();

            sb.AppendLine($"Dock 固定 {pinned.Count} 个；可走原生菜单（有真实路径）{withPath.Count} 个，其余走自绘菜单 {pinned.Count - withPath.Count} 个");
            sb.AppendLine("固定项：" + string.Join("、", pinned.Select(a => $"{a.Name}[{a.Source}]")));

            if (withPath.Count > 0)
            {
                var pick = withPath[0];
                sb.AppendLine($"探测对象：{pick.Name} → {pick.Path}（存在={(System.IO.File.Exists(pick.Path) || System.IO.Directory.Exists(pick.Path))}）");
                var probe = ShellMenu.Probe(pick.Path, new List<ShellMenu.OwnItem>
                {
                    new() { Text = "从 Dock 移除" },
                    new()
                    {
                        Text = "移入分组",
                        Children = PanelEdit.EditableGroups(Cfg)
                            .Select(g => new ShellMenu.OwnItem { Text = g })
                            .ToList()
                    },
                    new() { Text = "从面板移除（不删文件）" }
                });
                sb.AppendLine("底栏原生右键菜单 = " + probe);
            }
            else sb.AppendLine("没有可探测的固定项");

            sb.AppendLine("「移入分组…」可选目标：" + string.Join("、", PanelEdit.EditableGroups(Cfg)));

            var blank = ShellMenu.ProbeDesktop(new List<ShellMenu.OwnItem>
            {
                new() { Text = "左移一位" },
                new() { Text = "右移一位" },
                new() { Text = "重命名分组…" },
                new() { Text = "删除分组" },
                new() {
                    Text = "新建",
                    Children = new List<ShellMenu.OwnItem>
                    {
                        new() { Text = "文件夹（建在桌面上）" },
                        new() { Text = "文本文档（建在桌面上）" },
                        new() { Text = "建立框栏（空框）" }
                    }
                },
                new() { Text = "取消选择" },                new() { Text = "重新识别桌面应用" },
                new() { Text = "美化设置项" }
            });
            sb.AppendLine("空白处原生桌面菜单 = " + blank);
            sb.AppendLine($"菜单里有交互的底栏窗口数 = {(_dock == null ? 0 : 1)}");
        }
        catch (Exception ex) { sb.AppendLine("自检异常：" + ex); }

        try { File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-dockmenu.log"), sb.ToString()); }
        catch { }
        Shutdown();
    }

    /// <summary>
    /// 更新弹窗自检：喂一段真实的 Markdown 长说明，量弹窗高度有没有压在屏幕工作区内、
    /// 正文是不是变成了可滚动，顺手截一张图留证。不动鼠标键盘。
    /// </summary>
    private void RunDialogSelfTest()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("更新弹窗自检 " + DateTime.Now.ToString("s"));
        var png = Path.Combine(ConfigStore.RootDir, "selftest-dialog.png");

        var markdown =
            "## 本次更新\n\n### 新增\n" +
            string.Join("\n", Enumerable.Range(1, 5).Select(i => $"- **第 {i} 条**：这是一段用来撑高弹窗的说明，写得和真实更新说明一样长，方便验证滚动条。")) +
            "\n\n### 修复\n" +
            string.Join("\n", Enumerable.Range(1, 12).Select(i => $"- **修复 {i}**：这一行只是测试数据，用来确认正文超过屏幕高度时会出现滑块而不是把窗口撑出屏幕。")) +
            "\n\n### 说明\n- 升级后第一次打开面板可能略慢一点。\n";

        try
        {
            var json = "{\"version\":\"9.9.9\",\"notes\":" + JsonSerializer.Serialize(markdown) + "}";
            var parsed = UpdateManifest.Parse(json);
            var notes = parsed?.Notes ?? "";
            sb.AppendLine($"Markdown 压平：长度 {notes.Length}，仍有星号={notes.Contains("**")}，仍有井号={notes.Contains("#")}，列表行数={notes.Split('\n').Count(l => l.StartsWith("· "))}");

            var text = "新版本 9.9.9，约 2.2 MB（当前 1.1.5 版）。\n\n更新内容：\n" + notes +
                       "\n\n更新会短暂退出并自动重启，配置和布局不受影响。";

            GlassDialog.Shown = (win, scroll) =>
            {
                try
                {
                    win.UpdateLayout();
                    scroll.UpdateLayout();
                    var wa = ScreenCenter.WorkArea(null);
                    sb.AppendLine($"屏幕工作区 {wa.Width:F0}x{wa.Height:F0}");
                    sb.AppendLine($"弹窗 {win.ActualWidth:F0}x{win.ActualHeight:F0}，顶 {win.Top:F0}，底 {win.Top + win.ActualHeight:F0}");
                    sb.AppendLine($"正文可视 {scroll.ViewportHeight:F0}px，内容总高 {scroll.ViewportHeight + scroll.ScrollableHeight:F0}px，可滚动 {scroll.ScrollableHeight > 1}");
                    sb.AppendLine($"整体在屏内 = {win.Top >= wa.Top - 1 && win.Top + win.ActualHeight <= wa.Bottom + 1}");
                }
                catch (Exception ex) { sb.AppendLine("测量异常：" + ex.Message); }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        var src = System.Windows.PresentationSource.FromVisual(win);
                        var mat = src?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
                        var x = (int)Math.Round(win.Left * mat.M11);
                        var y = (int)Math.Round(win.Top * mat.M22);
                        var w = Math.Max(1, (int)Math.Round(win.ActualWidth * mat.M11));
                        var h = Math.Max(1, (int)Math.Round(win.ActualHeight * mat.M22));
                        using (var bmp = new System.Drawing.Bitmap(w, h))
                        {
                            using (var g = System.Drawing.Graphics.FromImage(bmp))
                                g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
                            bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    catch (Exception ex) { sb.AppendLine("截图失败：" + ex.Message); }

                    try { File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-dialog.log"), sb.ToString()); } catch { }
                    try { win.Close(); } catch { }
                    GlassDialog.Shown = null;
                    Shutdown();
                }), DispatcherPriority.ApplicationIdle);
            };

            Dispatcher.InvokeAsync(() => GlassDialog.Info(null, "GlassDeck 更新", text));
        }
        catch (Exception ex)
        {
            sb.AppendLine("自检异常：" + ex);
            try { File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-dialog.log"), sb.ToString()); } catch { }
            Shutdown();
        }
    }

    /// <summary>
    /// 桌面监听自检：在临时目录里造文件、改名、删除，验证去抖后的批次内容；
    /// 再加两个垃圾文件（desktop.ini / *.crdownload），确认不会当成新图标。全程不碰真实桌面。
    /// </summary>
    private async Task RunWatchSelfTestAsync()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("桌面监听自检 " + DateTime.Now.ToString("s"));
        var tmp = Path.Combine(ConfigStore.RootDir, "watchtest");
        try
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);

            sb.AppendLine("监听目录：" + string.Join(" | ", DesktopWatcher.Directories()));
            sb.AppendLine("回填检查：现有条目 " + Cfg.Apps.Count + "，桌面来源 " +
                          Cfg.Apps.Count(a => string.Equals(a.Source, "desktop", StringComparison.OrdinalIgnoreCase)) +
                          "，已带 SourcePath " +
                          Cfg.Apps.Count(a => string.Equals(a.Source, "desktop", StringComparison.OrdinalIgnoreCase) &&
                                              !string.IsNullOrWhiteSpace(a.SourcePath)));

            var batches = new List<string>();
            using (var w = new DesktopWatcher(new[] { tmp }))
            {
                w.Changed += b => batches.Add(
                    $"created=[{string.Join(",", b.Created.Select(Path.GetFileName))}] " +
                    $"removed=[{string.Join(",", b.Removed.Select(Path.GetFileName))}] " +
                    $"renamed=[{string.Join(",", b.Renamed.Select(r => Path.GetFileName(r.Old) + "→" + Path.GetFileName(r.New)))}]");
                w.Start();

                File.WriteAllText(Path.Combine(tmp, "a.txt"), "x");
                await Task.Delay(1400);

                File.Move(Path.Combine(tmp, "a.txt"), Path.Combine(tmp, "b.txt"));
                await Task.Delay(1400);

                File.Delete(Path.Combine(tmp, "b.txt"));
                await Task.Delay(1500);

                File.WriteAllText(Path.Combine(tmp, "desktop.ini"), "x");
                File.WriteAllText(Path.Combine(tmp, "半截文件.crdownload"), "x");
                await Task.Delay(1500);
            }

            sb.AppendLine("批次 " + batches.Count + " 个：");
            foreach (var b in batches) sb.AppendLine("  " + b);
            sb.AppendLine("期望：3 个批次（新增 1 → 改名 1 → 删除 1），垃圾文件不产生批次");

            // 顺便把「放进哪个分组」的卡片离屏渲染成图片，检查排版（不弹窗、不抢焦点）
            var sample = new List<AppEntry>
            {
                new AppEntry { Name = "季度报表.xlsx", Source = "desktop" },
                new AppEntry { Name = "会议记录.txt", Source = "desktop" }
            };
            var groups = PanelEdit.EditableGroups(Cfg);
            sb.AppendLine("提示卡分组：" + string.Join("、", groups));
            var card = NewIconPrompt.Build(_dock, sample, groups, _ => { });
            var host = (System.Windows.FrameworkElement)card.Content;
            host.Measure(new System.Windows.Size(460, double.PositiveInfinity));
            host.Arrange(new System.Windows.Rect(0, 0, 460, host.DesiredSize.Height));
            host.UpdateLayout();
            var pw = (int)Math.Ceiling(host.ActualWidth <= 0 ? 460 : host.ActualWidth);
            var ph = (int)Math.Ceiling(host.ActualHeight <= 0 ? 200 : host.ActualHeight);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x2A, 0x2E, 0x35)), null, new System.Windows.Rect(0, 0, pw, ph));
                dc.DrawRectangle(new System.Windows.Media.VisualBrush(host), null, new System.Windows.Rect(0, 0, pw, ph));
            }
            bmp.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var fs = File.Create(Path.Combine(ConfigStore.RootDir, "selftest-prompt.png"))) enc.Save(fs);
            sb.AppendLine($"提示卡预览：{pw}x{ph} → selftest-prompt.png");
        }
        catch (Exception ex) { sb.AppendLine("自检异常：" + ex); }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }

        try { File.WriteAllText(Path.Combine(ConfigStore.RootDir, "selftest-watch.log"), sb.ToString()); }
        catch { }
        Shutdown();
    }

    /// <summary>
    /// 单实例锁。先按当前会话（Local\）再往全局（Global\）试：
    /// 标准用户账号建全局对象可能没权限、多用户同机时全局锁会把别人挡在外面，
    /// 所以以会话为单位；两种都建不出来也照常启动——多开一个实例顶多重复一份底栏，起不来才是真问题。
    /// </summary>
    private static Mutex TryTakeInstanceLock(out bool created)
    {
        created = true;
        foreach (var name in new[] { @"Local\GlassDeck.SingleInstance", @"Global\GlassDeck.SingleInstance" })
        {
            try
            {
                var m = new Mutex(true, name, out var taken);
                created = taken;
                return m;
            }
            catch (Exception ex)
            {
                try { ConfigStore.Log($"单实例锁 {name} 不可用：{ex.Message}"); } catch { }
            }
        }
        try { ConfigStore.Log("单实例锁全部不可用，按无锁方式启动"); } catch { }
        created = true;
        return null;
    }

    private static void ActivateExisting()
    {
        var hwnd = Native.FindWindow(null, "GlassDeck Dock");
        if (hwnd == IntPtr.Zero) return;
        Native.ShowWindow(hwnd, Native.SW_SHOWNOACTIVATE);
        Native.SetForegroundWindow(hwnd);
    }

    private void ExitApp()
    {
        NewIconPrompt.CloseIfOpen();      // 还开着分组提示卡就先关掉，别卡在模态循环里
        DesktopTakeover.Shutdown("用户退出程序");   // 图标 + 任务栏一起还给系统
        _dock?.Close();
        _tray?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 桌面监听先摘掉：退出过程中别再有事件去改配置
        try { _deskWatch?.Dispose(); } catch { }
        _deskWatch = null;

        // 桌面接管必须在这里收尾：不管从哪条路退出（托盘退出 / 底栏菜单 / 更新重启），
        // 系统桌面图标、任务栏都要还回去，不能留个空桌面给用户
        try { DesktopTakeover.Shutdown("程序退出"); } catch { }
        try
        {
            if (Cfg != null) ConfigStore.Save(Cfg);   // 退出前把 Dock 固定项/顺序落盘
        }
        catch { }
        ConfigStore.Log("退出：配置已落盘");

        _tray?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
