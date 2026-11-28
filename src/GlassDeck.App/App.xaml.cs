using System.IO;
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

        var startupMode = e.Args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));

        _mutex = new Mutex(true, @"Global\GlassDeck.SingleInstance", out var created);
        if (!created)
        {
            ActivateExisting();
            Shutdown();
            return;
        }

        ConfigStore.EnsureFolders();
        Cfg = ConfigStore.Load();
        ConfigStore.Log($"启动 v{Cfg.AppVersion} startup={startupMode}");

        // 全局快捷键独立于窗口：Dock/面板都没开的时候也能用
        try { Hotkeys.Start(Cfg); }
        catch (Exception ex) { ConfigStore.Log("快捷键初始化失败：" + ex.Message); }

        // UI 线程上的异常不要让窗口"悄悄消失"，至少留一条日志
        DispatcherUnhandledException += (_, ex) =>
        {
            ConfigStore.Log("UI 异常：" + ex.Exception);
            ex.Handled = true;
        };

        if (startupMode) StartupGate.LowerPriority();

        _tray = new TrayHost(ToggleDock, RefreshApps, OpenSettings, CheckUpdate, ExitApp);
        ConfigStore.Log("托盘已创建");

        Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (startupMode) await StartupGate.WaitAsync(Cfg.Startup, CancellationToken.None);
                EnsureApps();
                ConfigStore.Log("准备显示 Dock");
                ShowDock();
                ConfigStore.Log("Dock 已显示：" + (_dock != null));
                StartMemoryTrim();

                if (e.Args.Any(a => string.Equals(a, "--panel", StringComparison.OrdinalIgnoreCase)))
                    ShowLauncher();

                if (e.Args.Any(a => string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase)))
                    OpenSettings();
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
        }
        _dock.Show();
        // 不抢焦点：Dock 是常驻挂件，Activate 会把当前前台窗口的焦点拽走
        _tray?.SetDockVisible(true);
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
        _launcher.Show();
        _launcher.Activate();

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

    private void RefreshApps()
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
            () => _dock?.RecenterOnScreen(),           // 设置里的「底部栏居中」
            () => RecenterPanel(),                     // 设置里的「主界面居中」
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

    private void CheckUpdate()
    {
        try
        {
            var source = Cfg.Update.Source;
            var jsonPath = source.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? source
                : Path.Combine(source, "update.json");

            if (!File.Exists(jsonPath))
            {
                GlassDialog.Info(null, "GlassDeck 更新",
                    $"更新源里没有 update.json：\n{jsonPath}");
                return;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var version = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
            if (string.IsNullOrWhiteSpace(version))
            {
                GlassDialog.Info(null, "GlassDeck 更新", "update.json 缺少 version 字段。");
                return;
            }

            var newer = string.CompareOrdinal(version, Cfg.AppVersion) > 0;
            GlassDialog.Info(null, "GlassDeck 更新",
                newer
                    ? $"发现新版本 {version}（当前 {Cfg.AppVersion}）。\n更新器将在下一步交付。"
                    : $"已是最新版本：{Cfg.AppVersion}。");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("检查更新失败：" + ex.Message);
            GlassDialog.Info(null, "GlassDeck 更新", "检查更新失败：" + ex.Message);
        }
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
        _dock?.Close();
        _tray?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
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
