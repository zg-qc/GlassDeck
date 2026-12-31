using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GlassDeck.Core;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck.Host;

/// <summary>
/// 设置窗：按「主界面 / 底部栏」两栏分组，拖动即时生效。
/// 不用 MessageBox，避免弹窗打断 Dock 的置顶层级。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly Settings _cfg;
    private readonly Action _onDockChanged;
    private readonly Action _onDockTint;
    private readonly Action _onPanelChanged;
    private readonly Action _onCenterDock;
    private readonly Action _onCenterPanel;
    private readonly Action _onCheckUpdate;
    private readonly DispatcherTimer _apply;
    private readonly System.Windows.Forms.Screen _screen;
    private bool _init;
    private bool _placed;
    private bool _hotkeyTab;

    public SettingsWindow(Settings cfg, Action onDockChanged, Action onDockTint, Action onPanelChanged,
        Action onCenterDock, Action onCenterPanel, Action onCheckUpdate, System.Windows.Forms.Screen screen)
    {
        InitializeComponent();
        _cfg = cfg;
        _onDockChanged = onDockChanged;
        _onDockTint = onDockTint;
        _onPanelChanged = onPanelChanged;
        _onCenterDock = onCenterDock;
        _onCenterPanel = onCenterPanel;
        _onCheckUpdate = onCheckUpdate;
        _screen = screen;

        _apply = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
        _apply.Tick += (_, _) =>
        {
            _apply.Stop();
            ConfigStore.Save(_cfg);
        };

        // 快捷键输入后等手停 320ms 再注册，免得一边敲一边报"注册失败"
        _init = true;
        SizeSlider.Value = Math.Clamp(cfg.Dock.IconSize, 26, 96);
        CountSlider.Value = Math.Clamp(cfg.Dock.MaxPinned, 8, 30);
        DockTintSlider.Value = 100 - Math.Clamp((int)cfg.Dock.OpacityPercent, 0, 100);
        TintSlider.Value = Math.Clamp(cfg.Panel.OpacityPercent, 10, 90);
        PaintHotkeyText(HotkeyDesktopText, cfg.Hotkeys.HideDesktopIcons);
        PaintHotkeyText(HotkeyTaskbarText, cfg.Hotkeys.HideTaskbar);
        PaintHotkeyText(HotkeyRevealText, cfg.Hotkeys.RevealTaskbar);
        PaintHotkeyText(CycleModeText, cfg.Hotkeys.CycleTaskbarMode);
        AutoDetectCheckBox.IsChecked = cfg.Taskbar.AutoDetect;
        PaintTaskbarModes();
        RefreshTaskbarControlState();
        RefreshLabels();
        RefreshLocks();
        ShowTab(false);
        _init = false;

        SizeSlider.ValueChanged += (_, _) => OnSize();
        CountSlider.ValueChanged += (_, _) => OnCount();
        DockTintSlider.ValueChanged += (_, _) => OnDockTint();
        TintSlider.ValueChanged += (_, _) => OnTint();

        LockDockBtn.MouseLeftButtonDown += (_, e) => { e.Handled = true; ToggleDockLock(); };
        LockPanelBtn.MouseLeftButtonDown += (_, e) => { e.Handled = true; TogglePanelLock(); };

        DragBar.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        // 分页切换
        TabAppearance.MouseLeftButtonDown += (_, e) => { e.Handled = true; ShowTab(false); };
        TabHotkey.MouseLeftButtonDown += (_, e) => { e.Handled = true; ShowTab(true); };

        // 快捷键捕获：点一下框 → 整窗接管键盘 → 直接按组合键即保存
        HotkeyDesktopShell.MouseLeftButtonDown += (_, e) => { e.Handled = true; StartCapture("desktop"); };
        HotkeyTaskbarShell.MouseLeftButtonDown += (_, e) => { e.Handled = true; StartCapture("taskbar"); };
        HotkeyRevealShell.MouseLeftButtonDown += (_, e) => { e.Handled = true; StartCapture("reveal"); };
        CycleModeShell.MouseLeftButtonDown += (_, e) => { e.Handled = true; StartCapture("cycle"); };
        HotkeyClearBtn.Click += (_, _) => ClearHotkey(null);      // null = 全部清除
        HotkeyDesktopClear.Click += (_, _) => ClearHotkey("desktop");
        HotkeyTaskbarClear.Click += (_, _) => ClearHotkey("taskbar");
        HotkeyRevealClear.Click += (_, _) => ClearHotkey("reveal");
        CycleModeClear.Click += (_, _) => ClearHotkey("cycle");

        AutoDetectCheckBox.Click += (_, _) =>
        {
            _cfg.Taskbar.AutoDetect = AutoDetectCheckBox.IsChecked == true;
            RefreshTaskbarControlState();
            ConfigStore.Save(_cfg);
            ConfigStore.Log("设置：任务栏" + (_cfg.Taskbar.AutoDetect ? "自动识别全屏" : "快捷键手动控制"));
        };

        FsModePinned.Click += (_, _) => SetTaskbarMode(true, 0);
        FsModeWin.Click += (_, _) => SetTaskbarMode(true, 1);
        FsModeHover.Click += (_, _) => SetTaskbarMode(true, 2);
        NsModePinned.Click += (_, _) => SetTaskbarMode(false, 0);
        NsModeWin.Click += (_, _) => SetTaskbarMode(false, 1);
        NsModeHover.Click += (_, _) => SetTaskbarMode(false, 2);

        CloseBtn.Click += (_, _) => Close();
        DoneBtn.Click += (_, _) => Close();
        ResetBtn.Click += (_, _) => ResetDefaults();
        CenterDockBtn.Click += (_, _) => { ConfigStore.Log("设置：底部栏居中"); _onCenterDock?.Invoke(); };
        CenterPanelBtn.Click += (_, _) => { ConfigStore.Log("设置：主界面居中"); _onCenterPanel?.Invoke(); };

        // 更新：源地址手动改，失焦即落盘；自动检查开关即时保存
        SourceBox.Text = cfg.Update.Source ?? "";
        AutoCheckBox.IsChecked = cfg.Update.AutoCheck;
        SourceBox.LostFocus += (_, _) =>
        {
            var v = (SourceBox.Text ?? "").Trim();
            if (string.Equals(v, cfg.Update.Source ?? "", StringComparison.OrdinalIgnoreCase)) return;
            cfg.Update.Source = v;
            ConfigStore.Save(cfg);
            ConfigStore.Log("设置：更新源改为 " + v);
        };
        AutoCheckBox.Click += (_, _) =>
        {
            cfg.Update.AutoCheck = AutoCheckBox.IsChecked == true;
            ConfigStore.Save(cfg);
        };
        CheckBtn.Click += (_, _) => _onCheckUpdate?.Invoke();
        PreviewKeyDown += OnWindowKey;

        Loaded += (_, _) => PlaceOnScreen();
        Closed += (_, _) => ConfigStore.Log("设置窗关闭");

        FitToScreen();
        Grip.DragDelta += (_, e) =>
        {
            Width = Math.Clamp(Width + e.HorizontalChange, MinWidth, MaxWidth);
            Height = Math.Clamp(Height + e.VerticalChange, MinHeight, MaxHeight);
        };

        // 首帧就落在 Dock 那块屏上：WindowStartupLocation=CenterScreen 会跟着鼠标
        // 跑到副屏去，这里先按目标屏工作区给初值（主屏 100% 缩放时即像素值）
        if (_screen != null)
        {
            var wa = Core.ShellWorkArea.For(_screen);
            Left = wa.X + (wa.Width - Width) / 2;
            Top = wa.Y + (wa.Height - Height) / 2;
            ConfigStore.Log($"设置窗初值 {Left},{Top} {Width}x{Height}");
        }
    }

    /// <summary>
    /// 按目标屏的工作区定初始尺寸：1080p 用 460×820，小屏（1366×768、720p）等比收小，
    /// 大屏略放大；上限不超过工作区的 90%，下限保证内容还能看清（超出的部分由内容区滚动）。
    /// </summary>
    private void FitToScreen()
    {
        var px = _screen is { } target
                 ? Core.ShellWorkArea.For(target)
                 : Core.ShellWorkArea.For(System.Windows.Forms.Screen.PrimaryScreen!);

        // 物理像素 → DIP：用主屏的 DIP/像素比换算（异构 DPI 下这是最稳的近似）
        var primaryPx = Core.ShellWorkArea.For(System.Windows.Forms.Screen.PrimaryScreen!).Height;
        var dipPerPx = primaryPx > 0 ? SystemParameters.WorkArea.Height / primaryPx : 1.0;
        if (dipPerPx <= 0) dipPerPx = 1.0;

        var waW = px.Width * dipPerPx;
        var waH = px.Height * dipPerPx;

        // 以 1080p 为基准，0.80～1.15 之间浮动
        var scale = Math.Clamp(waH / 1080.0, 0.80, 1.15);

        MinWidth = 400;
        MinHeight = 470;
        MaxWidth = Math.Max(MinWidth, waW * 0.95);
        MaxHeight = Math.Max(MinHeight, waH * 0.95);

        Width = Math.Clamp(460 * scale, MinWidth, Math.Min(MaxWidth, waW * 0.90));
        Height = Math.Clamp(820 * scale, MinHeight, Math.Min(MaxHeight, waH * 0.90));

        ConfigStore.Log($"设置窗自适应：屏 {px.Width}x{px.Height} 像素，缩放系数 {scale:0.00}，窗口 {Width:0}x{Height:0} DIP");
    }

    /// <summary>
    /// 摆到 Dock 所在那块屏幕的中间。不能靠 WindowStartupLocation=CenterScreen——
    /// 多屏 + 异构 DPI 下它会被算到副屏上去。
    /// </summary>
    private void PlaceOnScreen()
    {
        if (_placed) return;
        _placed = true;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var wa = _screen?.WorkingArea;
        var r = default(Native.RECT);
        Native.GetWindowRect(hwnd, out r);
        var w = r.Right - r.Left;
        var h = r.Bottom - r.Top;
        if (wa == null || w <= 0 || h <= 0) return;

        var x = wa.Value.X + (wa.Value.Width - w) / 2;
        var y = wa.Value.Y + (wa.Value.Height - h) / 2 - 40;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        ConfigStore.Log($"设置窗定位 {x},{y} {w}x{h}");
    }

    /// <summary>两块内容只能看到一块，页签跟着高亮</summary>
    private void ShowTab(bool hotkey)
    {
        _hotkeyTab = hotkey;
        AppearancePanel.Visibility = hotkey ? Visibility.Collapsed : Visibility.Visible;
        HotkeyPanel.Visibility = hotkey ? Visibility.Visible : Visibility.Collapsed;
        Hint.Visibility = hotkey ? Visibility.Collapsed : Visibility.Visible;
        PaintTab(TabAppearance, TabAppearanceText, !hotkey);
        PaintTab(TabHotkey, TabHotkeyText, hotkey);
        if (hotkey) HotkeyStatus.Text = Hotkeys.Apply(_cfg);
    }

    private static void PaintTab(Border host, TextBlock text, bool on)
    {
        host.Background = new SolidColorBrush(on
            ? Color.FromArgb(46, 124, 196, 255)
            : Color.FromArgb(20, 255, 255, 255));
        host.BorderBrush = new SolidColorBrush(on
            ? Color.FromArgb(255, 143, 227, 255)
            : Color.FromArgb(46, 255, 255, 255));
        text.Foreground = new SolidColorBrush(on
            ? Color.FromArgb(255, 255, 255, 255)
            : Color.FromArgb(190, 255, 255, 255));
    }

    /// <summary>正在等用户按组合键：desktop / taskbar / null</summary>
    private string _capture;

    private void StartCapture(string target)
    {
        _capture = target;
        if (target == "desktop") HotkeyDesktopText.Text = "按下组合键…";
        else if (target == "taskbar") HotkeyTaskbarText.Text = "按下组合键…";
        else if (target == "reveal") HotkeyRevealText.Text = "按下组合键…";
        else CycleModeText.Text = "按下组合键…";

        HotkeyDesktopShell.BorderBrush = new SolidColorBrush(Color.FromArgb(
            (byte)(target == "desktop" ? 255 : 46), (byte)143, (byte)227, (byte)255));
        HotkeyTaskbarShell.BorderBrush = new SolidColorBrush(Color.FromArgb(
            (byte)(target == "taskbar" ? 255 : 46), (byte)143, (byte)227, (byte)255));
        HotkeyRevealShell.BorderBrush = new SolidColorBrush(Color.FromArgb(
            (byte)(target == "reveal" ? 255 : 46), (byte)143, (byte)227, (byte)255));
        CycleModeShell.BorderBrush = new SolidColorBrush(Color.FromArgb(
            (byte)(target == "cycle" ? 255 : 46), (byte)143, (byte)227, (byte)255));

        Keyboard.Focus(this);
        Activate();
    }

    /// <summary>捕获中：Esc 取消，只按修饰键先等着，按下主键即保存</summary>
    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (_capture == null)
        {
            if (e.Key == Key.Escape) Close();
            return;
        }

        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            _capture = null;
            PaintHotkeyText(HotkeyDesktopText, _cfg.Hotkeys.HideDesktopIcons);
            PaintHotkeyText(HotkeyTaskbarText, _cfg.Hotkeys.HideTaskbar);
            PaintHotkeyText(HotkeyRevealText, _cfg.Hotkeys.RevealTaskbar);
            PaintHotkeyText(CycleModeText, _cfg.Hotkeys.CycleTaskbarMode);
            StartCaptureDone();
            return;
        }

        // 捕获状态下按 Delete / Backspace = 只清掉这一个
        if ((e.Key == Key.Delete || e.Key == Key.Back) && Keyboard.Modifiers == ModifierKeys.None)
        {
            var t = _capture;
            _capture = null;
            StartCaptureDone();
            ClearHotkey(t);
            return;
        }

        var text = Hotkeys.Format(e);
        if (text == null) return;          // 还在按修饰键

        if (_capture == "desktop")
        {
            _cfg.Hotkeys.HideDesktopIcons = text;
            PaintHotkeyText(HotkeyDesktopText, text);
        }
        else if (_capture == "taskbar")
        {
            _cfg.Hotkeys.HideTaskbar = text;
            PaintHotkeyText(HotkeyTaskbarText, text);
        }
        else if (_capture == "reveal")
        {
            _cfg.Hotkeys.RevealTaskbar = text;
            PaintHotkeyText(HotkeyRevealText, text);
        }
        else
        {
            _cfg.Hotkeys.CycleTaskbarMode = text;
            PaintHotkeyText(CycleModeText, text);
        }
        _capture = null;
        StartCaptureDone();
        ApplyHotkeys();
    }

    /// <summary>清除快捷键：target = desktop / taskbar，传 null 则两个一起清</summary>
    private void ClearHotkey(string target)
    {
        var desktop = target == null || target == "desktop";
        var taskbar = target == null || target == "taskbar";
        var reveal = target == null || target == "reveal";
        var cycle = target == null || target == "cycle";

        if (desktop) _cfg.Hotkeys.HideDesktopIcons = "";
        if (taskbar) _cfg.Hotkeys.HideTaskbar = "";
        if (reveal) _cfg.Hotkeys.RevealTaskbar = "";
        if (cycle) _cfg.Hotkeys.CycleTaskbarMode = "";

        PaintHotkeyText(HotkeyDesktopText, _cfg.Hotkeys.HideDesktopIcons);
        PaintHotkeyText(HotkeyTaskbarText, _cfg.Hotkeys.HideTaskbar);
        PaintHotkeyText(HotkeyRevealText, _cfg.Hotkeys.RevealTaskbar);
        PaintHotkeyText(CycleModeText, _cfg.Hotkeys.CycleTaskbarMode);

        _capture = null;
        StartCaptureDone();
        ApplyHotkeys();
        ConfigStore.Log(target == null ? "快捷键：三个都清除" : $"快捷键：清除 {target}（其余保留）");
    }

    private void StartCaptureDone()
    {
        HotkeyDesktopShell.BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
        HotkeyTaskbarShell.BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
        HotkeyRevealShell.BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
        CycleModeShell.BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
    }

    private static void PaintHotkeyText(TextBlock text, string value)
    {
        var v = (value ?? "").Trim();
        text.Text = v.Length == 0 ? "未设置" : v;
        text.Foreground = new SolidColorBrush(v.Length == 0
            ? Color.FromArgb(120, 255, 255, 255)
            : Color.FromArgb(230, 255, 255, 255));
    }

    private void ApplyHotkeys()
    {
        ConfigStore.Save(_cfg);
        _init = true;
        HotkeyStatus.Text = Hotkeys.Apply(_cfg);
        _init = false;
    }

    private void RefreshLabels()
    {
        SizeVal.Text = $"{(int)SizeSlider.Value} px";
        CountVal.Text = $"{(int)CountSlider.Value} 个";
        DockTintVal.Text = $"{(int)DockTintSlider.Value}%";        TintVal.Text = $"{(int)TintSlider.Value}%";
    }

    /// <summary>两个「位置固定」开关的当前状态改成对应配色</summary>
    private void RefreshLocks()
    {
        PaintLock(LockDockBtn, LockDockText, _cfg.Placement.DockLocked);
        PaintLock(LockPanelBtn, LockPanelText, _cfg.Panel.Locked);
    }

    private static void PaintLock(Border host, TextBlock text, bool locked)
    {
        if (locked)
        {
            text.Text = "已固定";
            text.Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
            host.Background = new SolidColorBrush(Color.FromArgb(46, 124, 196, 255));
            host.BorderBrush = new SolidColorBrush(Color.FromArgb(90, 143, 227, 255));
        }
        else
        {
            text.Text = "未固定";
            text.Foreground = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255));
            host.Background = new SolidColorBrush(Color.FromArgb(31, 255, 255, 255));
            host.BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
        }
    }

    private void ToggleDockLock()
    {
        _cfg.Placement.DockLocked = !_cfg.Placement.DockLocked;
        ConfigStore.Log("设置：底部栏位置固定 " + (_cfg.Placement.DockLocked ? "开" : "关"));
        RefreshLocks();
        ConfigStore.Save(_cfg);
    }

    private void TogglePanelLock()
    {
        _cfg.Panel.Locked = !_cfg.Panel.Locked;
        ConfigStore.Log("设置：主界面位置固定 " + (_cfg.Panel.Locked ? "开" : "关"));
        RefreshLocks();
        ConfigStore.Save(_cfg);
    }

    private void OnSize()
    {
        RefreshLabels();
        if (_init) return;
        ConfigStore.Log("设置：图标大小 " + (int)SizeSlider.Value);
        _cfg.Dock.IconSize = (int)SizeSlider.Value;
        _onDockChanged?.Invoke();
        _apply.Stop();
        _apply.Start();
    }

    private void OnCount()
    {
        RefreshLabels();
        if (_init) return;
        ConfigStore.Log("设置：最大数量 " + (int)CountSlider.Value);
        _cfg.Dock.MaxPinned = (int)CountSlider.Value;
        _onDockChanged?.Invoke();
        _apply.Stop();
        _apply.Start();
    }

    private void OnDockTint()
    {
        RefreshLabels();
        if (_init) return;
        var transparency = (int)DockTintSlider.Value;
        ConfigStore.Log("设置：底部栏背景透明度 " + transparency);
        // 配置里存"背景可见度"：透明度 100% = 完全看不见背景（只剩图标）
        _cfg.Dock.OpacityPercent = 100 - transparency;
        _onDockTint?.Invoke();
        _apply.Stop();
        _apply.Start();
    }

    private void OnTint()
    {
        RefreshLabels();
        if (_init) return;
        ConfigStore.Log("设置：主界面透明度 " + (int)TintSlider.Value);
        _cfg.Panel.OpacityPercent = (int)TintSlider.Value;
        _onPanelChanged?.Invoke();
        _apply.Stop();
        _apply.Start();
    }

    private void PaintTaskbarModes()
    {
        PaintMode(FsModePinned, FsModeWin, FsModeHover, Math.Clamp(_cfg.Taskbar.FullscreenMode, 0, 2));
        PaintMode(NsModePinned, NsModeWin, NsModeHover, Math.Clamp(_cfg.Taskbar.NormalMode, 0, 2));
    }

    /// <summary>自动识别开启：显示/隐藏与循环快捷键停用，全屏/普通模式按钮可用；关闭后反之</summary>
    private void RefreshTaskbarControlState()
    {
        var auto = AutoDetectCheckBox.IsChecked == true;

        HotkeyTaskbarShell.IsEnabled = !auto;
        HotkeyTaskbarClear.IsEnabled = !auto;
        CycleModeShell.IsEnabled = !auto;
        CycleModeClear.IsEnabled = !auto;

        FsModePinned.IsEnabled = auto;
        FsModeWin.IsEnabled = auto;
        FsModeHover.IsEnabled = auto;
        NsModePinned.IsEnabled = auto;
        NsModeWin.IsEnabled = auto;
        NsModeHover.IsEnabled = auto;
    }

    private static void PaintMode(Button first, Button second, Button third, int selected)
    {
        var buttons = new[] { first, second, third };
        for (var i = 0; i < buttons.Length; i++)
        {
            var sel = i == selected;
            buttons[i].Background = new SolidColorBrush(Color.FromArgb(
                (byte)(sel ? 46 : 31), (byte)124, (byte)196, (byte)255));
            buttons[i].BorderBrush = new SolidColorBrush(Color.FromArgb(
                (byte)(sel ? 143 : 46), (byte)227, (byte)255, (byte)255));
            buttons[i].Foreground = new SolidColorBrush(Colors.White);
        }
    }

    private void SetTaskbarMode(bool fullscreen, int mode)
    {
        if (_init) return;
        if (fullscreen) _cfg.Taskbar.FullscreenMode = mode;
        else _cfg.Taskbar.NormalMode = mode;
        PaintTaskbarModes();
        _apply.Stop();
        _apply.Start();
        ConfigStore.Log($"设置：{(fullscreen ? "全屏占用" : "普通桌面")}时任务栏行为 = {mode}");
    }

    private void ResetDefaults()
    {
        _init = true;
        SizeSlider.Value = 52;
        CountSlider.Value = 20;
        DockTintSlider.Value = 0;
        TintSlider.Value = 42;
        RefreshLabels();
        _init = false;

        _cfg.Dock.IconSize = 52;
        _cfg.Dock.MaxPinned = 20;
        _cfg.Dock.OpacityPercent = 100;
        _cfg.Panel.OpacityPercent = 42;

        _cfg.Hotkeys.HideDesktopIcons = "Ctrl+Alt+D";
        _cfg.Hotkeys.HideTaskbar = "Ctrl+Alt+T";
        _cfg.Hotkeys.RevealTaskbar = "Ctrl+Alt+G";
        _cfg.Hotkeys.CycleTaskbarMode = "Ctrl+Alt+N";
        _cfg.Taskbar.FullscreenMode = 1;
        _cfg.Taskbar.NormalMode = 0;
        _cfg.Taskbar.ManualMode = 0;
        _cfg.Taskbar.AutoDetect = true;
        AutoDetectCheckBox.IsChecked = true;
        RefreshTaskbarControlState();
        PaintHotkeyText(HotkeyDesktopText, _cfg.Hotkeys.HideDesktopIcons);
        PaintHotkeyText(HotkeyTaskbarText, _cfg.Hotkeys.HideTaskbar);
        PaintHotkeyText(HotkeyRevealText, _cfg.Hotkeys.RevealTaskbar);
        PaintHotkeyText(CycleModeText, _cfg.Hotkeys.CycleTaskbarMode);
        PaintTaskbarModes();
        ApplyHotkeys();

        ConfigStore.Save(_cfg);
        _onDockChanged?.Invoke();
        _onDockTint?.Invoke();
        _onPanelChanged?.Invoke();
    }
}
