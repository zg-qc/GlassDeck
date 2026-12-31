using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GlassDeck.Core;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck.Host;

/// <summary>
/// 启动面板：点 Dock 最左侧九宫格弹出。
/// 分类只有「全部」和「系统工具」两个：全部 = 桌面图标 + 开始菜单 + 商店应用（不含系统工具）。
/// </summary>
public partial class LauncherWindow : Window
{
    private const string CatAll = "all";
    private const string CatSystem = "system";

    private readonly Settings _cfg;
    private readonly Action _onRefresh;
    private readonly Action _onSettings;
    private readonly Action _onCheckUpdate;
    private readonly Action _onDockChanged;
    private bool _dragged;
    private bool _dragActive;
    private Point _dragStart;

    /// <summary>框选状态：固定主界面位置后，左键在空白区拖出选框</summary>
    private bool _marqueeOn;
    private bool _marqueeMoved;
    private Point _marqueeFrom;
    /// <summary>当前框选中/右键多选的图标</summary>
    private readonly HashSet<AppEntry> _selected = new();
    /// <summary>最近一次框选盖住的格子形状（列数），建文件夹时按这个形状排</summary>
    private int _selCols;
    /// <summary>磁贴 → 应用，框选判定和选中高亮都要用</summary>
    private readonly Dictionary<AppEntry, Border> _tileFor = new();
    /// <summary>所有可点选的磁贴（顶层图标 + 文件夹里的图标）→ 边框；选中高亮与快捷键都走这里</summary>
    private readonly Dictionary<AppEntry, Border> _tileView = new();
    /// <summary>Shift 连选的锚点：上一次不带修饰键单击的那个图标</summary>
    private AppEntry _anchor;
    /// <summary>键盘操作的目标：F2 / Delete / Enter 都作用于它（或整个选区）</summary>
    private AppEntry _focusEntry;
    /// <summary>当前被单击选中的文件夹方块（跟图标选区互斥）</summary>
    private Border _selBlock;
    private readonly DispatcherTimer _toastTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(2.2)
    };
    /// <summary>图标大小滑块：拖动时把连续刻度合并成一次重排（最多约 7 次/秒），
    /// 不然每动一格都全表重建 + 每个刻度写一次 layout.json，卡成幻灯片。</summary>
    private readonly DispatcherTimer _iconSizeTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(260)
    };
    /// <summary>拖滑块时的临时预览：整块缩放，松手才按真实尺寸重排（纯 GPU 变换，不重建控件）</summary>
    private readonly ScaleTransform _sizePreview = new(1, 1);
    /// <summary>当前这套磁贴是按多少像素画出来的，预览缩放要拿它当基准</summary>
    private int _iconBasePx = 48;
    /// <summary>磁贴图标统一按这个像素解码：尺寸滑块变化时不再重复抽图，只是缩小显示</summary>
    private const int TileIconPx = 192;

    /// <summary>本屏画出来的文件夹框：右键要区分"点在框上"（弹框菜单）和"点在空白"（弹面板菜单）</summary>
    private readonly HashSet<FrameworkElement> _folderBlocks = new();

    /// <summary>分组胶囊 → 它自己的右键菜单（右键落在胶囊上时由窗口层直接弹，避免被"空白处"抢走）</summary>
    private readonly Dictionary<FrameworkElement, ContextMenu> _chipMenus = new();

    private List<AppEntry> _allApps = new();
    private List<AppEntry> _systemApps = new();
    private List<AppEntry> _filtered = new();
    /// <summary>这一屏实际要画的东西：AppEntry = 普通图标，AppFolder = 安卓风格文件夹方块</summary>
    private List<object> _items = new();
    /// <summary>正在展开的文件夹 Id；null = 正常分组视图</summary>
    /// <summary>每个应用实际生效的分组（算一次，供胶囊计数与筛选）</summary>
    private readonly Dictionary<AppEntry, string> _groupOf = new();
    private int _renderToken;
    private string _category = CatAll;
    private int _tileW = 92;
    private int _tileH = 82;
    private bool _ready;
    private bool _closing;
    private bool _menuOpen;
    /// <summary>正在弹确认框/输入框，别让失焦自动收起</summary>
    private bool _dialogOpen;
    private bool _keepOpen;
    /// <summary>构造期间滑块会自己触发 ValueChanged，用这个开关挡住，避免把默认值又写回配置</summary>
    private bool _init = true;
    /// <summary>是否已经显形。位置、尺寸、DPI 全部落定之后才置 true，避免"先在旧位置闪一下再跳过去"</summary>
    private bool _revealed;
    /// <summary>上一次生效的 DPI，用来过滤重复的 DpiChanged</summary>
    private DpiScale _lastDpi;
    /// <summary>本屏分辨率对应的 UI 缩放系数（0.8～1.6），面板尺寸与图标像素都按它换算</summary>
    private double _uiScale = 1.0;
    /// <summary>用户亲手拖过面板：关窗时才把位置写回配置，没拖过就继续跟着 Dock 走</summary>
    private bool _movedByUser;

    // ---------------- 分辨率自适应 ----------------

    private double MaxPanelWidth => Math.Max(820, ScreenWidthDip * 0.92);
    private double MaxPanelHeight => Math.Max(520, ScreenHeightDip * 0.88);

    /// <summary>面板所在那块屏的宽高，换算成 WPF 的 DIP（多屏分辨率不同时以目标屏为准）</summary>
    private double ScreenWidthDip => ToDip(PickScreen() is { } s ? Core.ShellWorkArea.For(s).Width : null, 1920);
    private double ScreenHeightDip => ToDip(PickScreen() is { } s ? Core.ShellWorkArea.For(s).Height : null, 1080);

    private static double ToDip(int? physical, int fallbackPhysical)
    {
        var sysDipW = SystemParameters.WorkArea.Width;
        var sysPhysW = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea.Width ?? 1920;
        var dipPerPx = sysPhysW > 0 ? sysDipW / sysPhysW : 1.0;
        return (physical ?? fallbackPhysical) * (dipPerPx <= 0 ? 1.0 : dipPerPx);
    }

    private static double Clamp(double v, double min, double max) => Math.Min(Math.Max(v, min), max);

    /// <summary>面板实际落在（或将要落在）的那块屏：尺寸系数按它算</summary>
    private System.Windows.Forms.Screen ScreenOfPanel()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var r = default(Native.RECT);
        if (hwnd != IntPtr.Zero && Native.GetWindowRect(hwnd, out r) && r.Right > r.Left && r.Bottom > r.Top)
            return System.Windows.Forms.Screen.FromRectangle(
                       new System.Drawing.Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top))
                   ?? PickScreen();
        return PickScreen();
    }

    /// <summary>按面板所在屏重算分辨率系数（系数本身要按 DIP 算，见 UiMetrics.ScaleFor）</summary>
    private void RefreshUiScale()
    {
        var s = ScreenOfPanel();
        _uiScale = UiMetrics.ScaleFor(s, UiMetrics.DpiScaleOf(s));
    }

    /// <summary>自动尺寸：默认 1240×700 按分辨率系数放大/缩小，再夹到当前工作区的 92% / 88%</summary>
    private void ApplyAdaptiveSize()
    {
        var baselineW = 1240.0;
        var baselineH = 700.0;
        var w = _cfg.Panel.AutoSize ? baselineW * _uiScale : _cfg.Panel.Width;
        var h = _cfg.Panel.AutoSize ? baselineH * _uiScale : _cfg.Panel.Height;
        Width = Clamp(w, 820, MaxPanelWidth);
        Height = Clamp(h, 520, MaxPanelHeight);
    }

    /// <summary>滑块 40～72 是"基准值"，真实像素再按分辨率放大，避免 4K 屏上图标显小</summary>
    private int UiIconPx => UiMetrics.Px(_cfg.Panel.IconPx, _uiScale, 28, 128);

    /// <summary>恢复"跟随屏幕"的窗口尺寸（缩放手柄双击、或换屏后调用）</summary>
    public void ResetPanelSizeAdaptive()
    {
        _uiScale = UiMetrics.ScaleFor(PickScreen(), UiMetrics.DpiScaleOf(PickScreen()));
        _cfg.Panel.AutoSize = true;
        ApplyAdaptiveSize();
        ConfigStore.Save(_cfg);
        SnapToCenter();
        ComputePageSize();
        RenderPage();
    }

    // ---------------- 右下角手动缩放 ----------------

    private bool _resizing;
    private int _resizeFromX, _resizeFromY;
    private double _resizeBaseW, _resizeBaseH;

    private void OnGripDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            ResetPanelSizeAdaptive();
            e.Handled = true;
            return;
        }
        if (!Native.GetCursorPos(out var p)) return;
        _resizeFromX = p.X;
        _resizeFromY = p.Y;
        _resizeBaseW = Width;
        _resizeBaseH = Height;
        _resizing = true;
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void OnGripMove(object sender, MouseEventArgs e)
    {
        if (!_resizing) return;
        if (!Native.GetCursorPos(out var p)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = _resizeBaseW + (p.X - _resizeFromX) / (dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX);
        var h = _resizeBaseH + (p.Y - _resizeFromY) / (dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY);
        var max = MaxSizeFromCurrentPosition(dpi);
        Width = Clamp(w, 820, max.W);
        Height = Clamp(h, 520, max.H);
        e.Handled = true;
    }

    /// <summary>按窗口当前位置算还能长多大：右下角不能钻到任务栏/屏幕外面</summary>
    private (double W, double H) MaxSizeFromCurrentPosition(DpiScale dpi)
    {
        var screen = PickScreen();
        var maxW = MaxPanelWidth;
        var maxH = MaxPanelHeight;
        if (screen != null)
        {
            var topLeft = PointToScreen(new Point(0, 0));
            var wa = Core.ShellWorkArea.For(screen);   // 任务栏藏起来时工作区被扩满，仍按原工作区夹，面板不会往下挪
            maxW = Math.Min(maxW, (wa.Right - topLeft.X - 8) / (dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX));
            maxH = Math.Min(maxH, (wa.Bottom - topLeft.Y - 8) / (dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY));
        }
        return (Math.Max(820, maxW), Math.Max(520, maxH));
    }

    private void OnGripUp(object sender, MouseButtonEventArgs e)
    {
        if (!_resizing) return;
        _resizing = false;
        ((UIElement)sender).ReleaseMouseCapture();

        // 手动调过就记住，下次打开按这个尺寸（AutoSize=false）
        _cfg.Panel.AutoSize = false;
        _cfg.Panel.Width = (int)Math.Round(Width);
        _cfg.Panel.Height = (int)Math.Round(Height);
        ConfigStore.Save(_cfg);
        e.Handled = true;
    }

    public LauncherWindow(Settings cfg, Action onRefresh, Action onSettings, Action onCheckUpdate, Action onDockChanged, bool keepOpen = false)
    {
        _cfg = cfg;
        _onRefresh = onRefresh;
        _onSettings = onSettings;
        _onCheckUpdate = onCheckUpdate;
        _onDockChanged = onDockChanged;
        _keepOpen = keepOpen;

        InitializeComponent();
        // 压在最底层：自己在前台时正常显示，别的程序切到前台就立刻沉底，不再盖住别人
        BottomLayer.KeepWhenInactive(this);
        // 面板不置顶：点别的程序时它就该被盖住（以前一直 Topmost，挡住别人窗口）
        Topmost = false;

        // 按屏幕分辨率自适应：4K 屏放大、1366 屏收小；用户拖过右下角后以保存的尺寸为准
        _uiScale = UiMetrics.ScaleFor(PickScreen(), UiMetrics.DpiScaleOf(PickScreen()));
        ApplyAdaptiveSize();
        _iconBasePx = UiIconPx;
        ItemsHost.RenderTransform = _sizePreview;
        ItemsHost.RenderTransformOrigin = new Point(0, 0);

        IconSlider.Value = cfg.Panel.IconPx;
        OpacitySlider.Value = cfg.Panel.OpacityPercent;
        IconSizeText.Text = $"{cfg.Panel.IconPx} px";
        OpacityText.Text = $"{cfg.Panel.OpacityPercent}%";
        ApplyTint();
        _init = false;
        UpdatePinButton();

        SplitApps();

        Loaded += OnLoaded;
        _lastDpi = VisualTreeHelper.GetDpi(this);
        // 跨屏（两块屏 DPI 不同）时窗口会被重新缩放，位置再校一次才能真正贴住 Dock。
        // 注意：有些环境下同屏也会连续抛 DpiChanged，不去重会变成 SetWindowPos ↔ DpiChanged 的死循环。
        DpiChanged += (_, e) =>
        {
            var nd = e.NewDpi.DpiScaleX;
            if (Math.Abs(nd - _lastDpi.DpiScaleX) < 0.01 && Math.Abs(e.NewDpi.DpiScaleY - _lastDpi.DpiScaleY) < 0.01)
                return;
            _lastDpi = e.NewDpi;
            ConfigStore.Log($"DPI 变化：{nd:0.##} 屏{e.NewDpi.PixelsPerInchX:0}");
            if (_ready && !_cfg.Panel.Locked && !_dragging)
                Dispatcher.BeginInvoke(new Action(SnapToCenter), DispatcherPriority.Background);
        };
        SizeChanged += (_, _) => { if (_ready) { ComputePageSize(); RenderPage(); } };
        // 关窗前把拖出来的位置落盘（Closing 时窗口句柄还在，GetWindowRect 才拿得到真实位置）
        Closing += (_, _) => { if (_movedByUser) SavePanelPosition(); };
        PreviewMouseLeftButtonDown += OnWindowMouseDown;
        PreviewMouseRightButtonDown += OnWindowRightDown;
        MouseMove += OnWindowMouseMove;
        MouseLeftButtonUp += OnWindowMouseUp;
        PreviewKeyDown += OnPreviewKeyDown;

        // 滚轮在面板任何位置都能上下浏览图标，不用特意把鼠标放在图标区
        PreviewMouseWheel += (_, e) =>
        {
            var target = Math.Max(0, Math.Min(Scroller.ScrollableHeight,
                Scroller.VerticalOffset - e.Delta * 0.7));
            Scroller.ScrollToVerticalOffset(target);
            e.Handled = true;
        };

        // 拖到面板空白处：Dock 图标拖下来 = 取消固定；面板内图标拖过去 = 排到最后；
        // 从桌面/资源管理器拖文件进来 = 直接加进面板，落在当前分组下
        AllowDrop = true;
        _dropHintTimer.Tick += (_, _) => { _dropHintTimer.Stop(); HideDropHint(); };
        _iconSizeTimer.Tick += (_, _) => { _iconSizeTimer.Stop(); ApplyIconSize(); };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); if (Toast != null) Toast.Visibility = Visibility.Collapsed; };
        DragEnter += (_, e) =>
        {
            // DragEnter 也要定 Effects：只靠 DragOver 的话，鼠标刚进窗口那一下会先显示禁止
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var ok = HasDraggable(e.Data);
                e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
                ShowDropHint(ok, e.Data);
                e.Handled = true;
                return;
            }
            if (DragBus.Group != null) { e.Effects = DragDropEffects.Move; e.Handled = true; return; }
            if (DragBus.All.Count == 0 && DragBus.Folder == null) return;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
        DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                _dropHintTimer.Stop();
                var ok = HasDraggable(e.Data);
                e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
                if (ok && DropHint.Visibility != Visibility.Visible) ShowDropHint(true, e.Data);
                e.Handled = true;
                return;
            }

            // 拖动分组胶囊：整个面板里都能看清会插到哪一格（拖到胶囊行以外的空白处 = 放最后）
            if (DragBus.Group != null)
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
                var inPanel = e.GetPosition(ChipPanel);
                if (inPanel.Y < -8 || inPanel.Y > ChipPanel.ActualHeight + 8) { HideGroupDropLine(); return; }
                var (chip, leftHalf) = ResolveDropAnchor(inPanel);
                if (chip == null) HideGroupDropLine();
                else if (ChipGroupOf(chip.Tag as string) == null) ShowGroupDropLineAtEnd();
                else ShowGroupDropLine(chip, !leftHalf);
                return;
            }

            if (DragBus.All.Count == 0 && DragBus.Folder == null) return;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
        DragLeave += (_, _) => { HideGroupDropLine(); HideDropHintSoon(); };
        Drop += (_, e) =>
        {
            HideDropHint();
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Handled = true;
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                ImportFiles(files, TargetGroupForCurrentView());
                return;
            }

            // 拖的是分组胶囊：按落点算插入位置（最后那格右边、或胶囊行以下的空白都算末尾）
            if (DragBus.Group != null)
            {
                e.Handled = true;
                DropDraggingGroup(e.GetPosition(ChipPanel));
                return;
            }

            // 整块文件夹拖到空白处 = 挪到最后
            if (DragBus.Folder != null)
            {
                e.Handled = true;
                MoveFolderBefore(DragBus.Folder, null);
                return;
            }

            // 从框里拖出来松手 = 移出这个文件夹，图标还留在原分组
            if (DragBus.FromFolder != null)
            {
                e.Handled = true;
                var source = PanelFolders.Find(_cfg, DragBus.FromFolder);
                if (source?.Members != null)
                {
                    foreach (var dragged in DragBus.All)
                        source.Members.RemoveAll(m => string.Equals(m, dragged.Identity, StringComparison.OrdinalIgnoreCase));
                    ConfigStore.Save(_cfg);
                    ConfigStore.Log($"移出文件夹：{DragBus.All.Count} 个 ← {source.Name}（剩 {source.Members.Count} 个）");
                }
                _selected.Clear();
                SplitApps();
                ApplyFilter();
                return;
            }

            var many = DragBus.All;
            if (many.Count == 0) return;
            e.Handled = true;
            var fromDock = string.Equals(DragBus.Source, "dock", StringComparison.OrdinalIgnoreCase);
            if (fromDock)
            {
                foreach (var dragged in many) dragged.Pinned = false;
                AppOrder.SyncDockOrder(_cfg);
            }
            else
            {
                // 面板内图标拖到空白处 = 直接排到最后（不是"排到最后一个前面"）
                var current = _filtered.Select(x => x.Identity).ToList();
                foreach (var dragged in many)
                    AppOrder.MoveInPanel(_cfg, dragged.Identity, null, current);
                ConfigStore.Log($"面板排序：{many.Count} 个 → 末尾");
            }
            ConfigStore.Save(_cfg);
            _selected.Clear();
            ApplySelectionVisuals();

            if (fromDock)
            {
                _onDockChanged();
                Reload();
            }
            else
            {
                SplitApps();
                ApplyFilter();     // 只重排面板：不去重建 Dock，底栏不会闪
            }
        };

        // 面板不再因"点到外面"而收起：只有 ✕ / Esc / 启动应用会关掉它。
        // （旧行为是 Deactivated 后延迟 180ms 自动收起，这里整段撤掉。）

        ConfigStore.Log($"启动面板：全部 {_allApps.Count} / 系统工具 {_systemApps.Count}{(_keepOpen ? "（常驻）" : "")}");
    }

    /// <summary>失焦后延迟收起（已停用：面板现在只在 ✕ / Esc / 启动应用时关闭）</summary>
    private void DeferredMaybeClose(int tries)
    {
        // 保留空实现：调用点已全部撤掉，留着是为了以后想恢复"点外面收起"时不用重写
        _ = tries;
    }

    // ---------------- 从桌面/资源管理器拖文件进来 ----------------

    private const int VK_LBUTTON = 0x01;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private readonly DispatcherTimer _dropHintTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(170)
    };

    private static bool HasDraggable(IDataObject data)
    {
        if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return false;
        var files = data.GetData(DataFormats.FileDrop) as string[];
        return files != null && files.Any(AppScanner.IsDraggableFile);
    }

    /// <summary>拖动文件悬在面板上时，整块面板亮一下并告诉你松手会发生什么</summary>
    private void ShowDropHint(bool ok, IDataObject data)
    {
        try
        {
            if (!ok) { HideDropHint(); return; }

            var files = data?.GetData(DataFormats.FileDrop) as string[];
            var n = files?.Count(AppScanner.IsDraggableFile) ?? 0;
            DropHintSub.Text = n switch
            {
                <= 0 => "文件 / 文件夹 / 快捷方式",
                1 => "1 个项目",
                _ => $"{n} 个项目"
            };
            DropHint.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void HideDropHint()
    {
        if (DropHint != null) DropHint.Visibility = Visibility.Collapsed;
    }

    /// <summary>拖过子元素时窗口会收到 DragLeave，延迟一点再收提示，免得闪</summary>
    private void HideDropHintSoon()
    {
        _dropHintTimer.Stop();
        _dropHintTimer.Start();
    }

    /// <summary>拖到面板空白处时落到"当前正在看的"那个分组；「全部」「系统工具」走自动判定</summary>
    private string TargetGroupForCurrentView()
    {
        if (_category.StartsWith("g:", StringComparison.Ordinal))
        {
            var g = _category.Substring(2);
            if (string.IsNullOrWhiteSpace(g)) return null;
            return g;      // 包括「未分组」——用户点着未分组拖进来就该留在未分组
        }
        return null;       // 「全部」/「系统工具」→ 自动判定
    }

    /// <summary>把拖进来的桌面图标 / 任意文件 / 文件夹加进配置；group 非空则一并归类</summary>
    private void ImportFiles(string[] files, string group)
    {
        if (files == null || files.Length == 0) return;

        var added = 0;
        var existed = 0;
        var skipped = 0;
        foreach (var file in files)
        {
            if (!AppScanner.IsDraggableFile(file)) { skipped++; continue; }

            var entry = AppScanner.FromFile(file);
            var id = entry.Identity;
            if (string.IsNullOrEmpty(id)) { skipped++; continue; }

            var dup = _cfg.Apps.FirstOrDefault(a => string.Equals(a.Identity, id, StringComparison.OrdinalIgnoreCase));
            if (dup != null)
            {
                existed++;
                if (group != null) AppGrouper.SetGroup(_cfg, dup, group);
                continue;
            }

            _cfg.Apps.Add(entry);
            if (group != null) AppGrouper.SetGroup(_cfg, entry, group);
            AppOrder.MoveInPanel(_cfg, id, null, _filtered.Select(x => x.Identity));
            added++;
        }

        ConfigStore.Log($"拖入图标：新增 {added}，面板已有 {existed}，跳过 {skipped}（目标：{group ?? "自动判定"}）");

        if (added == 0 && existed == 0)
        {
            _dialogOpen = true;
            GlassDialog.Info(this, "这个拖不进来",
                "支持文件、文件夹、快捷方式。系统占位文件（desktop.ini 等）会被忽略。");
            _dialogOpen = false;
            return;
        }

        ConfigStore.Save(_cfg);
        if (added > 0 && string.Equals(_category, CatSystem, StringComparison.OrdinalIgnoreCase))
            _category = CatAll;      // 新图标不属于系统工具，切回「全部」才看得见

        SplitApps();
        ApplyFilter();

        // 拖放是从别的程序发起的，面板这会儿可能不是活动窗口：抢回焦点，免得刚加完就收起
        try { Activate(); SearchBox.Focus(); } catch { }
    }

    // ---------------- 数据 ----------------

    /// <summary>扫描完成/配置变化后重新载入，不重建窗口</summary>
    public void Reload()
    {
        SplitApps();
        ApplyFilter();
    }

    private void SplitApps()
    {
        // 文件夹成员可能因为换组/删图标而失效，先清一遍（不足两个成员的文件夹自动解散）
        PanelFolders.Prune(_cfg);

        // 「系统工具」= 桌面上没有图标的那些（内置系统工具 / 开始菜单 / 商店应用）。
        // 这样「全部」只剩用户自己摆在桌面上的图标，其余都收进系统工具那一栏。
        var system = _cfg.Apps
            .Where(a => !string.Equals(a.Source, "desktop", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a.Group, AppScanner.GroupSystem, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.Name, StringComparer.CurrentCulture)
            .ToList();

        var all = _cfg.Apps
            .Where(a => !system.Contains(a))
            .OrderBy(a => string.Equals(a.Source, "desktop", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(a => a.Name, StringComparer.CurrentCulture)
            .ToList();

        // 顺序表补齐：不补的话，没进过顺序表的图标在"拖到谁后面"时会掉到表末尾
        AppOrder.EnsureOrder(_cfg, system.Concat(all).Select(a => a.Identity));

        _systemApps = AppOrder.SortForPanel(_cfg, system);
        _allApps = AppOrder.SortForPanel(_cfg, all);

        // 每个应用的实际分组（手工归类 > 词库），一次算好，后面切分类不用重算
        _groupOf.Clear();
        foreach (var a in _allApps) _groupOf[a] = AppGrouper.GroupOf(_cfg, a);
        // 系统工具也要有分组归属：它们被拖进某个分组后要在那个分组里露脸，
        // 同时「系统工具」这个分类始终保留它们（不因为归类而消失）
        foreach (var a in _systemApps) _groupOf[a] = AppGrouper.GroupOf(_cfg, a);
        AppGrouper.SyncGroups(_cfg);
        // 「系统工具」参与排序：它必须出现在分组顺序表里，默认紧跟「全部」
        AppGrouper.EnsureSystemChip(_cfg);

        var stat = _groupOf.Values.GroupBy(x => x).Select(g => $"{g.Key}={g.Count()}");
        ConfigStore.Log("分组统计：" + string.Join(" ", stat));

        BuildChips();
    }

    /// <summary>分类胶囊：全部 / 系统工具 / 各分组（分组名单来自配置，空组也留着方便拖进去）</summary>
    private void BuildChips()
    {
        ChipPanel.Children.Clear();
        _chipMenus.Clear();

        AddChip(CatAll, "全部", _allApps.Count, "\uE8FD");

        // 分组顺序完全按 cfg.Groups 走，其中也包含「系统工具」——它同样能拖动换位置
        var custom = (_cfg.Groups ?? new List<string>())
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Where(g => !string.Equals(g, AppGrouper.Ungrouped, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var g in custom)
        {
            if (string.Equals(g, AppScanner.GroupSystem, StringComparison.OrdinalIgnoreCase))
            {
                AddChip(CatSystem, AppScanner.GroupSystem, _systemApps.Count, "\uE7B8");
                continue;
            }
            var count = CountVisibleInGroup(g);
            AddChip("g:" + g, g, count, "\uE8B7");
        }

        var ungrouped = CountVisibleInGroup(AppGrouper.Ungrouped);
        if (ungrouped > 0) AddChip("g:" + AppGrouper.Ungrouped, AppGrouper.Ungrouped, ungrouped, "\uE8EC");
    }

    /// <summary>
    /// 某个分组视图里"点进去实际能看到几块"：成框的多个图标算一块，空框也算一块。
    /// 胶囊上的数字必须走这里，才能和点进去数出来的一致（以前用的是原始成员数，比看到的偏大）。
    /// </summary>
    private int CountVisibleInGroup(string group)
    {
        var members = _allApps.Concat(_systemApps)
            .Where(a => _groupOf.TryGetValue(a, out var gg) &&
                        string.Equals(gg, group, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var n = 0;
        foreach (var app in members)
        {
            var folder = PanelFolders.FolderOf(_cfg, app);
            if (folder != null && FolderHasEnoughMembers(folder) &&
                string.Equals(folder.Group, group, StringComparison.OrdinalIgnoreCase))
            {
                if (!placed.Add(folder.Id)) continue;   // 同一个框只算一块
                n++;
                continue;
            }
            n++;
        }

        // 手工建的空框在它自己的分组视图里也占一块
        foreach (var f in _cfg.Folders ?? new List<AppFolder>())
        {
            if (!f.Manual || placed.Contains(f.Id)) continue;
            if (f.Members != null && f.Members.Count >= 2) continue;
            if (string.Equals(f.Group, group, StringComparison.OrdinalIgnoreCase)) n++;
        }
        return n;
    }

    private void AddChip(string key, string label, int count, string glyph)
    {
        var active = string.Equals(_category, key, StringComparison.OrdinalIgnoreCase);
        var text = new StackPanel { Orientation = Orientation.Horizontal };
        text.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        text.Children.Add(new TextBlock { Text = $"{label} {count}", FontSize = 13 });

        var isGroup = key.StartsWith("g:", StringComparison.Ordinal);
        var isSystem = string.Equals(key, CatSystem, StringComparison.OrdinalIgnoreCase);
        var isUngrouped = isGroup && string.Equals(key.Substring(2), AppGrouper.Ungrouped, StringComparison.OrdinalIgnoreCase);

        var chip = new Button
        {
            Content = text,
            Style = (Style)FindResource(active ? "ChipButtonActive" : "ChipButton"),
            Margin = new Thickness(0, 0, 8, 6),
            Tag = key,
            ToolTip = isSystem
                ? "系统工具（可拖动排序）"
                : isGroup && !isUngrouped
                    ? "拖动图标到这里归类"
                    : null
        };
        chip.Click += OnChipClick;

        // 拖到分组胶囊上 = 归入该组；拖到"全部"上 = 恢复自动分组；拖到"系统工具"上 = 只当排序锚点
        {
            chip.AllowDrop = true;
            chip.DragOver += (_, e) =>
            {
                // 从桌面拖文件进来：落到哪个分组胶囊就归哪个组（系统工具里放不了用户文件）
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    e.Effects = isSystem || !HasDraggable(e.Data) ? DragDropEffects.None : DragDropEffects.Copy;
                    e.Handled = true;
                    return;
                }
                var movingGroup = DragBus.Group != null;
                var movingApps = DragBus.All.Count > 0;
                if (!movingGroup && !movingApps) return;
                // 图标不能拖进「系统工具」（那里的归属由扫描来源决定），只让胶囊拖动落到这儿
                if (isSystem && !movingGroup) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
                e.Effects = DragDropEffects.Move;
                e.Handled = true;

                // 拖动分组时给一条插入位置竖线：左半边=插到它前面，右半边=插到它后面
                if (movingGroup)
                {
                    if (ChipGroupOf(key) == null) ShowGroupDropLineAtEnd();
                    else
                    {
                        var leftHalf = e.GetPosition(chip).X < chip.ActualWidth / 2;
                        ShowGroupDropLine(chip, !leftHalf);
                    }
                }
            };
            chip.DragLeave += (_, _) => HideGroupDropLine();
            chip.Drop += (_, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    if (isSystem) return;
                    e.Handled = true;
                    ImportFiles((string[])e.Data.GetData(DataFormats.FileDrop),
                        isGroup ? key.Substring(2) : null);     // 「全部」= 自动判定
                    return;
                }

                if (isSystem && DragBus.Group == null && DragBus.Folder == null) return;   // 图标拖到系统工具上：不做任何事
                e.Handled = true;

                // 文件夹只在它自己那个分组里生效：拖整块文件夹压到别的分组胶囊上，什么也不做
                if (DragBus.Folder != null) return;

                // 案例一：拖的是另一个分组胶囊 → 调顺序（位置按胶囊左/右半边算，落空处算末尾）
                if (DragBus.Group != null)
                {
                    DropDraggingGroup(e.GetPosition(ChipPanel));
                    return;
                }

                // 案例二：拖的是应用磁贴（可能是一整批框选结果）→ 归类
                var many = DragBus.All;
                if (many.Count == 0) return;

                var fromDock = string.Equals(DragBus.Source, "dock", StringComparison.OrdinalIgnoreCase);
                foreach (var dragged in many)
                {
                    if (key == CatAll) AppGrouper.SetGroup(_cfg, dragged, null);        // 回到自动判定
                    else AppGrouper.SetGroup(_cfg, dragged, key.Substring(2));          // g:<组名>

                    if (fromDock) dragged.Pinned = true;   // 只是归类，别顺手把它从 Dock 上摘掉
                }

                if (many.Count > 1) ConfigStore.Log($"拖动归类：{many.Count} 个应用 → {key}");
                ConfigStore.Save(_cfg);
                _selected.Clear();
                ApplySelectionVisuals();
                SplitApps();
                ApplyFilter();
            };
        }

        // 分组胶囊的右键菜单：左移 / 右移 / 重命名 / 删除（「系统工具」只能挪位置、不能删）
        // 「未分组」不是真分组，但也必须有自己的一份菜单，否则右键会落到底下的面板菜单上。
        if (isGroup || isSystem)
        {
            var name = isSystem ? AppScanner.GroupSystem : key.Substring(2);
            var menu = new ContextMenu();
            if (!isUngrouped)
            {
                var miLeft = new MenuItem { Header = "左移一位" };
                miLeft.Click += (_, _) => NudgeGroup(name, -1);
                var miRight = new MenuItem { Header = "右移一位" };
                miRight.Click += (_, _) => NudgeGroup(name, +1);
                menu.Items.Add(miLeft);
                menu.Items.Add(miRight);
                menu.Items.Add(Sep());
            }
            var miNewGroup = new MenuItem { Header = "新建分组" };
            miNewGroup.Click += (_, _) => CreateNewGroup();
            menu.Items.Add(miNewGroup);
            if (!isSystem && !isUngrouped)
            {
                var miRename = new MenuItem { Header = "重命名分组" };
                miRename.Click += (_, _) => RenameGroup(name);
                menu.Items.Add(miRename);
                var miDelete = new MenuItem { Header = "删除分组" };
                miDelete.Click += (_, _) => DeleteGroup(name);
                menu.Items.Add(Sep());
                menu.Items.Add(miDelete);
            }
            GuardMenu(menu);
            _chipMenus[chip] = menu;      // 交给窗口层统一弹，别用 WPF 自带的 ContextMenu（会被空白右键抢）

            // 按住拖动可以换位置（「未分组」是虚空分组，没有位置可换，不给拖）
            if (!isUngrouped)
            {
            var downOnChip = false;
            Point start = default;
            chip.PreviewMouseLeftButtonDown += (_, e) =>
            {
                downOnChip = true;
                start = e.GetPosition(this);
            };
            chip.PreviewMouseLeftButtonUp += (_, _) => downOnChip = false;
            chip.PreviewMouseMove += (_, e) =>
            {
                if (!downOnChip || e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(this);
                if (Math.Abs(p.X - start.X) < 8 && Math.Abs(p.Y - start.Y) < 8) return;

                downOnChip = false;
                DragBus.BeginGroup(name);
                try
                {
                    DragDrop.DoDragDrop(chip, DragBus.BuildGroup(name), DragDropEffects.Move | DragDropEffects.Copy);
                }
                finally
                {
                    DragBus.End();
                }
            };
            }
        }

        ChipPanel.Children.Add(chip);
    }

    private void NudgeGroup(string name, int delta)
    {
        var list = _cfg.Groups ?? new List<string>();
        var idx = list.FindIndex(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;
        var target = idx + delta;
        if (target < 0 || target >= list.Count) return;

        var item = list[idx];
        list.RemoveAt(idx);
        list.Insert(target, item);

        ConfigStore.Save(_cfg);
        BuildChips();
        ApplyFilter();
    }

    // ---------------- 分组胶囊拖动排序 ----------------

    /// <summary>界面上分组胶囊的顺序（= cfg.Groups 去掉「未分组」），和 BuildChips 保持一致</summary>
    private List<string> GroupOrderNames() =>
        (_cfg.Groups ?? new List<string>())
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Where(g => !string.Equals(g, AppGrouper.Ungrouped, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>胶囊的 key 换成组名；「全部」「未分组」返回 null（它们不做排序锚点）</summary>
    private static string ChipGroupOf(string key)
    {
        if (string.IsNullOrEmpty(key) || key == CatAll) return null;
        if (string.Equals(key, CatSystem, StringComparison.OrdinalIgnoreCase)) return AppScanner.GroupSystem;
        if (!key.StartsWith("g:", StringComparison.Ordinal)) return null;
        var name = key.Substring(2);
        return string.Equals(name, AppGrouper.Ungrouped, StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    /// <summary>
    /// 拖动分组时，落在某个胶囊上要插到谁前面。
    /// leftHalf=false（右半边）= 插到它的下一个位置，最后一格的右半边 → null（放到最后）。
    /// </summary>
    private string BeforeGroupFor(string chipKey, bool leftHalf)
    {
        var target = ChipGroupOf(chipKey);
        if (target == null) return null;                 // 「全部」「未分组」→ 一律放到最后

        var names = GroupOrderNames();
        var idx = names.FindIndex(x => string.Equals(x, target, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return null;
        if (leftHalf) return target;

        for (var i = idx + 1; i < names.Count; i++)
        {
            if (string.Equals(names[i], DragBus.Group, StringComparison.OrdinalIgnoreCase)) continue;
            return names[i];
        }
        return null;                                     // 后面没有别的组 → 末尾
    }

    /// <summary>按鼠标位置找插入锚点：返回要插在它前面的那个胶囊 + 是否落在左半边</summary>
    private (FrameworkElement Chip, bool LeftHalf) ResolveDropAnchor(Point pInPanel)
    {
        FrameworkElement last = null;
        foreach (var child in ChipPanel.Children.OfType<FrameworkElement>())
        {
            var tl = child.TranslatePoint(new Point(0, 0), ChipPanel);
            var w = child.ActualWidth;
            var h = child.ActualHeight;
            last = child;

            if (pInPanel.Y < tl.Y) return (child, true);          // 在这一行上方 → 插到它前面
            if (pInPanel.Y > tl.Y + h) continue;                  // 在这一行下方 → 看下一行

            // 同一行：左半边插它前面，右半边看下一格（最后一格的右半边 → 末尾）
            if (pInPanel.X < tl.X + w / 2) return (child, true);
            if (pInPanel.X <= tl.X + w) return (child, false);
        }
        return (last, false);                                     // 全在左边/下面 → 放到最后
    }

    private void ShowGroupDropLine(FrameworkElement chip, bool rightSide)
    {
        try
        {
            var p = chip.TranslatePoint(new Point(rightSide ? chip.ActualWidth : 0, 0), this);
            Canvas.SetLeft(GroupDropLine, p.X + (rightSide ? 5 : -5));
            Canvas.SetTop(GroupDropLine, p.Y + 2);
            GroupDropLine.Height = Math.Max(14, chip.ActualHeight - 4);
            GroupDropLine.Visibility = Visibility.Visible;
        }
        catch
        {
            GroupDropLine.Visibility = Visibility.Collapsed;
        }
    }

    private void HideGroupDropLine() => GroupDropLine.Visibility = Visibility.Collapsed;

    /// <summary>插入位置在最后一个胶囊之后（拖到空白区 / 「全部」上时用）</summary>
    private void ShowGroupDropLineAtEnd()
    {
        var last = ChipPanel.Children.OfType<FrameworkElement>().LastOrDefault();
        if (last != null) ShowGroupDropLine(last, true);
        else HideGroupDropLine();
    }

    /// <summary>按鼠标位置把正在拖的分组落位；返回 true 表示确实处理了这次拖放</summary>
    private bool DropDraggingGroup(Point pInPanel)
    {
        HideGroupDropLine();
        var moving = DragBus.Group;
        if (string.IsNullOrWhiteSpace(moving)) return false;

        var (chip, leftHalf) = ResolveDropAnchor(pInPanel);
        string before = null;
        if (chip?.Tag is string key) before = BeforeGroupFor(key, leftHalf);

        // 落在自己身上：顺序不动
        if (before != null && string.Equals(before, moving, StringComparison.OrdinalIgnoreCase)) return true;

        var oldIndex = GroupOrderNames().FindIndex(x => string.Equals(x, moving, StringComparison.OrdinalIgnoreCase));
        AppGrouper.MoveGroup(_cfg, moving, before);
        var newIndex = GroupOrderNames().FindIndex(x => string.Equals(x, moving, StringComparison.OrdinalIgnoreCase));
        ConfigStore.Save(_cfg);
        ConfigStore.Log($"分组排序：「{moving}」{oldIndex} → {newIndex}（插到「{before ?? "末尾"}」前面）");
        BuildChips();
        ApplyFilter();
        return true;
    }

    /// <summary>顶栏「固定主界面」按钮的外观跟着 Panel.Locked 走</summary>
    private void UpdatePinButton()
    {
        if (PinButton == null) return;
        var on = _cfg.Panel.Locked;
        PinButton.Style = (Style)FindResource(on ? "TopPillActive" : "TopPill");
        if (PinGlyph != null)
            PinGlyph.Foreground = new SolidColorBrush(on
                ? Color.FromArgb(0xFF, 0xE8, 0xF8, 0xFF)
                : Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
        PinButton.ToolTip = on ? "已固定（点一下解除）" : "固定主界面";
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _cfg.Panel.Locked = !_cfg.Panel.Locked;

        // 固定的一刻把当前位置记下来，之后开面板就回到这里（而不是每次都回 Dock 上方）
        if (_cfg.Panel.Locked)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var r = default(Native.RECT);
            if (hwnd != IntPtr.Zero && Native.GetWindowRect(hwnd, out r))
            {
                _cfg.Panel.Free = true;
                _cfg.Panel.X = r.Left;
                _cfg.Panel.Y = r.Top;
            }
        }

        ConfigStore.Save(_cfg);
        ConfigStore.Log($"面板固定：{(_cfg.Panel.Locked ? "已固定" : "已解除")} Free={_cfg.Panel.Free} 位置={_cfg.Panel.X},{_cfg.Panel.Y}");
        UpdatePinButton();
        RenderPage();
    }

    /// <summary>新建一个空分组并切过去（右键分组胶囊 / 「⋯」菜单都走这里）</summary>
    private void CreateNewGroup()
    {
        _dialogOpen = true;
        var name = TextPrompt.Ask(this, "新建分组", "名字：");
        _dialogOpen = false;
        if (string.IsNullOrWhiteSpace(name)) return;

        name = name.Trim();
        if (string.Equals(name, AppScanner.GroupSystem, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, AppGrouper.Ungrouped, StringComparison.OrdinalIgnoreCase))
        {
            _dialogOpen = true;
            GlassDialog.Info(this, "这个名字不能用", "「系统工具」「未分组」是内置分组。");
            _dialogOpen = false;
            return;
        }
        if ((_cfg.Groups ?? new List<string>()).Any(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase)))
        {
            _dialogOpen = true;
            GlassDialog.Info(this, "已有同名分组", "换个名字。");
            _dialogOpen = false;
            return;
        }

        AppGrouper.EnsureGroup(_cfg, name);     // 排在分组顺序表末尾
        ConfigStore.Save(_cfg);
        ConfigStore.Log($"新建分组：「{name}」");

        _category = "g:" + name;
        SplitApps();
        ApplyFilter();
    }

    private void DeleteGroup(string name)
    {
        var count = _groupOf.Values.Count(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        _dialogOpen = true;
        var answer = GlassDialog.Confirm(this,
            $"删除分组「{name}」？",
            $"{count} 个图标会移到「未分组」。",
            "确定", "取消");
        _dialogOpen = false;
        if (!answer) return;

        AppGrouper.RemoveGroup(_cfg, name);
        ConfigStore.Save(_cfg);

        if (_category.StartsWith("g:", StringComparison.Ordinal) &&
            string.Equals(_category.Substring(2), name, StringComparison.OrdinalIgnoreCase))
            _category = CatAll;

        SplitApps();
        ApplyFilter();
    }

    /// <summary>重命名分组：顺序表原位替换 + 所有 override 跟着改 + 当前视图跟着改</summary>
    private void RenameGroup(string oldName)
    {
        _dialogOpen = true;
        var input = TextPrompt.Ask(this, "重命名分组", "新名字：", oldName);
        _dialogOpen = false;
        if (input == null) return;

        var newName = input.Trim();
        if (newName.Length == 0 || string.Equals(newName, oldName, StringComparison.OrdinalIgnoreCase)) return;

        if (string.Equals(newName, AppScanner.GroupSystem, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(newName, AppGrouper.Ungrouped, StringComparison.OrdinalIgnoreCase))
        {
            _dialogOpen = true;
            GlassDialog.Info(this, "这个名字不能用", "「系统工具」「未分组」是内置分组。");
            _dialogOpen = false;
            return;
        }

        var list = _cfg.Groups ??= new List<string>();
        if (list.Any(g => string.Equals(g, newName, StringComparison.OrdinalIgnoreCase)))
        {
            _dialogOpen = true;
            GlassDialog.Info(this, "已有同名分组", "换个名字。");
            _dialogOpen = false;
            return;
        }

        var idx = list.FindIndex(x => string.Equals(x, oldName, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) list[idx] = newName; else list.Add(newName);   // 原位替换，顺序不动

        _cfg.GroupOverrides ??= new Dictionary<string, string>();
        foreach (var key in _cfg.GroupOverrides.Keys.ToList())
        {
            if (string.Equals(_cfg.GroupOverrides[key], oldName, StringComparison.OrdinalIgnoreCase))
                _cfg.GroupOverrides[key] = newName;
        }

        if (_category.StartsWith("g:", StringComparison.Ordinal) &&
            string.Equals(_category.Substring(2), oldName, StringComparison.OrdinalIgnoreCase))
            _category = "g:" + newName;

        PanelFolders.RenameGroup(_cfg, oldName, newName);   // 文件夹跟着走，不然会掉到不存在的组里

        _cfg.RemovedGroups ??= new List<string>();
        _cfg.RemovedGroups.RemoveAll(x => string.Equals(x, newName, StringComparison.OrdinalIgnoreCase));

        ConfigStore.Save(_cfg);
        ConfigStore.Log($"分组重命名：「{oldName}」→「{newName}」");

        SplitApps();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = SearchBox.Text?.Trim() ?? "";
        SearchHint.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;

        List<AppEntry> baseList;
        if (_category == CatSystem) baseList = _systemApps;
        else if (_category.StartsWith("g:", StringComparison.Ordinal))
        {
            var g = _category.Substring(2);
            // 与胶囊上的数字口径保持一致：桌面图标 + 系统工具里被归到这一组的都算本组成员，
            // 否则胶囊显示的数字会比点进去看到的图标多（系统工具里被归类的那些之前不显示）
            baseList = _allApps.Concat(_systemApps)
                .Where(a => _groupOf.TryGetValue(a, out var gg) &&
                            string.Equals(gg, g, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        else baseList = _allApps;

        _filtered = string.IsNullOrEmpty(q)
            ? baseList
            : baseList.Where(a => a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();

        BuildItems(q);
        RenderPage();
        UpdateEmptyHint(q);
    }

    /// <summary>列表空了就说一句人话：搜索没命中 / 这个分组还是空的</summary>
    private void UpdateEmptyHint(string q)
    {
        var empty = _items == null || _items.Count == 0;
        EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty) return;

        if (!string.IsNullOrEmpty(q))
        {
            EmptyHintTitle.Text = "没有匹配的图标";
            EmptyHintSub.Text = "换关键词，或按 Esc 清空";
        }
        else
        {
            EmptyHintTitle.Text = "这里还没有图标";
            EmptyHintSub.Text = "拖文件进来\n右键可新建分组";
        }
    }

    /// <summary>把 _filtered 折成"要画的东西"：成文件夹的图标收进一个框里，其余照常</summary>
    private void BuildItems(string q)
    {
        _items = new List<object>();

        // 搜索时把图标原样铺开（要能直接搜到文件夹里的东西）
        if (!string.IsNullOrEmpty(q))
        {
            _items.AddRange(_filtered);
            return;
        }

        // 框是"分组自己的东西"：只在它所属分组的视图里折成一块，
        // 「全部」「系统工具」一律平铺（全部里该看到每个图标的正常排序，而不是某个分组的框）
        var viewGroup = TargetGroupForCurrentView();

        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in _filtered)
        {
            var folder = string.IsNullOrEmpty(viewGroup) ? null : PanelFolders.FolderOf(_cfg, app);
            if (folder == null || !FolderHasEnoughMembers(folder) ||
                !string.Equals(folder.Group, viewGroup, StringComparison.OrdinalIgnoreCase))
            {
                _items.Add(app);      // 成员不足两个的框不画 / 不在本视图里的框，图标都回到普通磁贴
                continue;
            }
            if (!placed.Add(folder.Id)) continue;   // 一个文件夹只出现一次，位置跟首个成员走
            _items.Add(folder);
        }

        // 手工建的空框没有成员，不会经由成员冒出来：只在它自己那个分组视图里补一块占位
        // （「全部」「系统工具」不显示，免得一个分组里的框跑到别的视图里）。
        // 放在最前面，刚建完一定在视野里，不用滚。
        var empties = new List<object>();
        if (!string.IsNullOrEmpty(viewGroup))
        {
            foreach (var f in _cfg.Folders ?? new List<AppFolder>())
            {
                if (!f.Manual || placed.Contains(f.Id)) continue;
                if (f.Members != null && f.Members.Count >= 2) continue;
                if (string.Equals(f.Group, viewGroup, StringComparison.OrdinalIgnoreCase)) empties.Add(f);
            }
        }
        if (empties.Count > 0) _items.InsertRange(0, empties);
    }

    /// <summary>这个框至少要有两个能在配置里解析到的成员（手工建的框例外，它可以先空着）</summary>
    private bool FolderHasEnoughMembers(AppFolder folder)
    {
        if (folder?.Manual == true) return true;
        if (folder?.Members == null) return false;
        var count = 0;
        foreach (var id in folder.Members)
        {
            if (_cfg.Apps.Any(a => string.Equals(a.Identity, id, StringComparison.OrdinalIgnoreCase)) && ++count >= 2)
                return true;
        }
        return false;
    }

    // ---------------- 布局 ----------------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 先让窗口"空着"出现（Opacity 还是 0），位置算准了才显形。
        // Dock 有时比面板晚一帧才 Visible，那时算位置会退化成"屏幕居中"，随后再校正就看得见跳一下；
        // 所以这里先等 Dock 最多 ~200ms，位置算好了才真正显形。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            WaitDockThenLayout(0);
        }), System.Windows.Threading.DispatcherPriority.Loaded);

        // 兜底：万一定位链路中途出了岔子，1.2 秒后也必须显形，不能让面板一直隐形
        var guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        guard.Tick += (_, _) => { guard.Stop(); RevealPanel(); };
        guard.Start();
    }

    private void WaitDockThenLayout(int tries)
    {

        var dock = Native.FindWindow(null, "GlassDeck Dock");
        var dockReady = dock != IntPtr.Zero && Native.IsWindowVisible(dock);
        if (!dockReady && tries < 5)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                WaitDockThenLayout(tries + 1);
            };
            t.Start();
            return;
        }

        SnapToScreenCenter();
        // 位置落定后才知道面板最终在哪块屏：按那块屏重算尺寸系数，
        // 否则主屏算出来的图标尺寸套到副屏上，图标和高亮就会一大一小
        RefreshUiScale();
        ComputePageSize();
        ApplyFilter();
        SkinScrollBars(Scroller);
        RefreshGlass();
        _ready = true;
        SearchBox.Focus();

        // 窗口尺寸这一拍才真正落定：不管固定与否都再摆一次。
        // 第一次摆位时 DPI 可能还是另一块屏的，尺寸/位置会偏，落定后不重摆就会停在那个位置——
        // 用户看到的"打开后位置异常"。这里摆完、且 DPI 切换消息也处理完，才让它显形
        Dispatcher.BeginInvoke(new Action(SettleAndReveal), System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    /// <summary>
    /// 尺寸和 DPI 都落定后再摆一次位置，然后才显形：显形时位置已经是最终位置，
    /// 不会再出现"先在旧位置出现、再闪到正确位置"的跳变
    /// </summary>
    private void SettleAndReveal()
    {
        SnapToScreenCenter();
        // 跨屏时 DPI 切换消息要晚一拍才处理完，等它处理完再定一次位
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            SnapToScreenCenter();
            RevealPanel();
        };
        t.Start();
    }

    /// <summary>位置定稿，面板显形</summary>
    private void RevealPanel()
    {
        if (_revealed) return;
        _revealed = true;
        if (Opacity < 1) Opacity = 1;
        ConfigStore.Log("面板显示：位置已定稿");
    }

    /// <summary>ScrollViewer 模板里的滚动条吃不到隐式样式，这里显式套上细滚动条样式</summary>
    private void SkinScrollBars(DependencyObject root)
    {
        if (root == null) return;
        var style = Application.Current?.TryFindResource("ThinScrollBar") as Style;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollBar sb && style != null)
            {
                sb.Style = style;
                ConfigStore.Log($"滚动条：{sb.Orientation} 显式样式，宽 {sb.ActualWidth:0.#} → 目标 2");
            }
            SkinScrollBars(child);
        }
    }

    private void SnapToScreenCenter()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // 记住上次摆的位置就回到那里（不再要求"固定"：拖到哪就记住哪）；
        // 没记住过、或点过「主界面居中」才回到 Dock 上方
        if (_cfg.Panel.Free && _cfg.Panel.X is { } px && _cfg.Panel.Y is { } py)
        {
            // 上次可能摆在副屏：按"记下的点落在哪块屏"取工作区和 DPI。
            // 拿主屏去夹会把副屏上的位置整体推到主屏里，看起来就是"没记住"
            var target = System.Windows.Forms.Screen.FromPoint(
                             new System.Drawing.Point(px + 4, py + 4))
                         ?? PickScreen();
            if (target == null) { SnapToCenter(); return; }

            var sz = PanelPixelSize(target);
            if (sz.W > 0)
            {
                var w = sz.W;
                var h = sz.H;
                var wa = target.WorkingArea;
                var x = Math.Clamp(px, wa.X + 8, Math.Max(wa.X + 8, wa.Right - w - 8));
                var y = Math.Clamp(py, wa.Y + 8, Math.Max(wa.Y + 8, wa.Bottom - h - 8));
                Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                ConfigStore.Log($"面板定位：按上次位置 {x},{y} {w}x{h} 屏{target.DeviceName.Trim()}");
                return;
            }
        }

        SnapToCenter();
    }

    /// <summary>面板跟随 Dock 所在的显示器，不跟着鼠标乱跳（避免弹到正在用的副屏上）</summary>
    private System.Windows.Forms.Screen PickScreen()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Length == 0) return null;

        var idx = _cfg.Placement.MonitorIndex;
        if (idx == -1) return screens.FirstOrDefault(s => s.Primary) ?? screens[0];
        if (idx == -2) return screens.FirstOrDefault(s => !s.Primary) ?? screens[0];
        if (idx >= 0 && idx < screens.Length) return screens[idx];
        return screens.FirstOrDefault(s => s.Primary) ?? screens[0];
    }

    // ---------------- 拖动定位 ----------------

    private Native.POINT _dragFrom;
    private int _dragBaseX, _dragBaseY;
    private bool _dragging, _dragMoved;

    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1) return;

        if (IsInteractive(e.OriginalSource as DependencyObject)) return;

        // 位置固定时：左键改用来框选（多选后右键批量操作），不再拖动窗口
        if (_cfg.Panel.Locked)
        {
            _marqueeOn = true;
            _marqueeMoved = false;
            _marqueeFrom = e.GetPosition(this);
            MarqueeBox.Visibility = Visibility.Collapsed;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        // 空白处按下 = 取消选中，然后才是拖窗口
        ClearSelection();

        var hwnd = new WindowInteropHelper(this).Handle;
        var r = default(Native.RECT);
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out r)) return;
        if (!Native.GetCursorPos(out _dragFrom)) return;

        _dragBaseX = r.Left;
        _dragBaseY = r.Top;
        _dragging = true;
        _dragMoved = false;
        SuspendGlass();          // 快照位图会跟着窗口走，拖动期间先换成纯色
        CaptureMouse();
        e.Handled = true;
    }

    private void OnWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (_marqueeOn)
        {
            var to = e.GetPosition(this);
            if (!_marqueeMoved && Math.Abs(to.X - _marqueeFrom.X) + Math.Abs(to.Y - _marqueeFrom.Y) < 5) return;
            _marqueeMoved = true;
            DrawMarquee(_marqueeFrom, to);
            return;
        }

        if (!_dragging) return;
        if (!Native.GetCursorPos(out var p)) return;

        var dx = p.X - _dragFrom.X;
        var dy = p.Y - _dragFrom.Y;
        if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) < 4) return;   // 手抖不过门槛
        _dragMoved = true;

        var hwnd = new WindowInteropHelper(this).Handle;
        Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST, _dragBaseX + dx, _dragBaseY + dy, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    private void OnWindowMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_marqueeOn)
        {
            _marqueeOn = false;
            ReleaseMouseCapture();
            MarqueeBox.Visibility = Visibility.Collapsed;
            if (_marqueeMoved) SelectInMarquee(_marqueeFrom, e.GetPosition(this));
            else ClearSelection();      // 空白处单击 = 取消选择
            return;
        }

        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        if (_dragMoved)
        {
            _movedByUser = true;
            SavePanelPosition();
        }
    }

    /// <summary>开始拖动：实时透明模式下没有快照底图需要暂停或换纯色，留空保持调用链兼容</summary>
    private void SuspendGlass() { }

    // ---------------- 框选多选 ----------------

    private void DrawMarquee(Point a, Point b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        var w = Math.Abs(a.X - b.X);
        var h = Math.Abs(a.Y - b.Y);
        Canvas.SetLeft(MarqueeBox, x);
        Canvas.SetTop(MarqueeBox, y);
        MarqueeBox.Width = w;
        MarqueeBox.Height = h;
        MarqueeBox.Visibility = Visibility.Visible;
    }

    private void SelectInMarquee(Point a, Point b)
    {
        var rect = new Rect(a, b);
        _selected.Clear();

        var hostOrigin = ItemsHost.TransformToAncestor(this).Transform(new Point(0, 0));
        var colsHit = new HashSet<int>();     // 选区实际盖到的列（按图标落在哪列算，不看框的边缘）

        foreach (var kv in _tileFor)
        {
            var tile = kv.Value;
            if (!tile.IsVisible) continue;
            try
            {
                var origin = tile.TransformToAncestor(this).Transform(new Point(0, 0));
                var box = new Rect(origin, new Size(tile.ActualWidth, tile.ActualHeight));
                if (!rect.IntersectsWith(box)) continue;

                _selected.Add(kv.Key);

                // 记下被选中的图标各占哪一列：框出 2×2 就是 2 列，形状跟框选一致
                var col = (int)Math.Round((origin.X - hostOrigin.X) / Math.Max(1, _tileW));
                colsHit.Add(col);
            }
            catch { }
        }

        // 列数 = 选中图标真正跨了几列。以前把选框自身的左右边缘也并进来，
        // 框稍微多压一点就会多算一列，2×2 的选区变成 3×2。
        _selCols = _selected.Count == 0 ? 0 : Math.Max(1, Math.Min(6, colsHit.Count));

        ApplySelectionVisuals();
        ConfigStore.Log($"面板框选：{_selected.Count} 个（选区块 {_selCols} 列）");
    }

    private void ClearSelection()
    {
        var had = _selBlock != null || _selected.Count > 0;
        if (!had) return;

        if (_selBlock != null)
        {
            _selBlock.BorderBrush = BlockIdleBorder;
            _selBlock = null;
        }

        _selected.Clear();
        _anchor = null;
        _focusEntry = null;
        ApplySelectionVisuals();
    }

    private static readonly Brush SelectedBrush = new SolidColorBrush(Color.FromArgb(48, 143, 227, 255));
    private static readonly Brush SelectedFocusedBrush = new SolidColorBrush(Color.FromArgb(78, 143, 227, 255));
    private static readonly Brush BlockIdleBorder = new SolidColorBrush(Color.FromArgb(58, 255, 255, 255));

    private void ApplySelectionVisuals()
    {
        foreach (var kv in _tileView)
        {
            var on = _selected.Contains(kv.Key);
            var focused = ReferenceEquals(kv.Key, _focusEntry);
            kv.Value.Background = on ? (focused ? SelectedFocusedBrush : SelectedBrush) : Brushes.Transparent;
            kv.Value.BorderBrush = on
                ? new SolidColorBrush(Color.FromArgb((byte)(focused ? 235 : 170), 143, 227, 255))
                : Brushes.Transparent;
        }

        // 文件夹方块的高亮：被单击就是它，换个选区就还回原来的边框
        if (_selBlock != null)
            _selBlock.BorderBrush = new SolidColorBrush(Color.FromArgb(190, 143, 227, 255));

        // 主界面选上了东西 → 通知外部（底栏把自己的选中清掉）
        if (_selected.Count > 0) SelectionMade?.Invoke();
    }

    /// <summary>主界面出现选中时触发，给底栏做互斥</summary>
    public event Action SelectionMade;

    /// <summary>外部（底栏选中）要求取消主界面的选中</summary>
    public void ClearSelectionFromOutside() => ClearSelection();

    /// <summary>单击文件夹方块：只高亮这一块，图标选区一并清掉</summary>
    private void SelectBlock(Border block)
    {
        if (_selected.Count > 0 || _focusEntry != null)
        {
            _selected.Clear();
            _focusEntry = null;
            _anchor = null;
            ApplySelectionVisuals();
        }

        if (_selBlock != null && !ReferenceEquals(_selBlock, block))
            _selBlock.BorderBrush = BlockIdleBorder;
        _selBlock = block;
        block.BorderBrush = new SolidColorBrush(Color.FromArgb(190, 143, 227, 255));
        SelectionMade?.Invoke();
        FocusForKeys();
    }

    /// <summary>按钮/输入框/滑杆/图标磁贴这些要留给它们自己，不能当成拖动手柄</summary>
    private static bool IsInteractive(DependencyObject src)
    {
        var node = src;
        var guard = 0;
        while (node != null && guard++ < 40)
        {
            if (node is Button || node is TextBoxBase || node is Slider || node is Thumb) return true;
            if (node is FrameworkElement fe && string.Equals(fe.Tag as string, "nodrag", StringComparison.Ordinal)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void SavePanelPosition()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var r = default(Native.RECT);
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out r)) return;

        _cfg.Panel.Free = true;
        _cfg.Panel.X = r.Left;
        _cfg.Panel.Y = r.Top;
        ConfigStore.Save(_cfg);
    }

    /// <summary>清掉记忆的位置，回到该屏居中</summary>
    /// <summary>回到屏幕居中（设置里的「主界面居中」直接调它）</summary>
    public void Recenter() => ResetPanelPosition();

    private void ResetPanelPosition()
    {
        _cfg.Panel.Free = false;
        _cfg.Panel.X = null;
        _cfg.Panel.Y = null;
        ConfigStore.Save(_cfg);
        SnapToCenter();
        RefreshGlass();
    }

    /// <summary>
    /// 面板的物理像素尺寸：按 Width/Height + DPI 算，别用 GetWindowRect（布局没跑完时是旧值）。
    /// 传了 target 就按那块屏的 DPI 换算 —— 面板刚创建时窗口还在另一块屏上，
    /// 用窗口自己的 DPI 会把尺寸算大一圈（125% 屏算成 1783 宽），位置跟着偏上。
    /// </summary>
    private (int W, int H) PanelPixelSize(System.Windows.Forms.Screen target = null)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var sx = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
        var sy = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;

        if (target != null)
        {
            var ts = UiMetrics.DpiScaleOf(target);
            if (ts > 0) { sx = ts; sy = ts; }
        }

        var w = double.IsNaN(Width) ? 0 : Width * sx;
        var h = double.IsNaN(Height) ? 0 : Height * sy;
        if (w > 0 && h > 0) return ((int)Math.Round(w), (int)Math.Round(h));

        var hwnd = new WindowInteropHelper(this).Handle;
        var r = default(Native.RECT);
        if (hwnd != IntPtr.Zero && Native.GetWindowRect(hwnd, out r))
            return (r.Right - r.Left, r.Bottom - r.Top);
        return (0, 0);
    }

    private void SnapToCenter()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var screen = PickScreen();
        if (hwnd == IntPtr.Zero || screen == null) return;

        // 默认贴着 Dock 出现：水平对齐 Dock 中心、底边落在 Dock 上方一点点
        var dock = Native.FindWindow(null, "GlassDeck Dock");
        if (dock != IntPtr.Zero && Native.IsWindowVisible(dock))
        {
            var dr = default(Native.RECT);
            if (Native.GetWindowRect(dock, out dr))
            {
                // 按 Dock 实际所在的屏来算边界——Dock 在副屏时不能拿主屏工作区去夹，
                // 否则面板会被挤到主屏的边上（"卡在边角"）
                var dockScreen = System.Windows.Forms.Screen.FromRectangle(
                    new System.Drawing.Rectangle(dr.Left, dr.Top, Math.Max(1, dr.Right - dr.Left),
                                                 Math.Max(1, dr.Bottom - dr.Top)));
                var targetScreen = dockScreen ?? screen;
                var wa0 = Core.ShellWorkArea.For(targetScreen);
                // 尺寸按目标屏的 DPI 算：窗口此刻可能还在另一块 DPI 不同的屏上
                var szd = PanelPixelSize(targetScreen);
                if (szd.W <= 0) return;
                var wd = szd.W;
                var hd = szd.H;

                var dx = dr.Left + (dr.Right - dr.Left - wd) / 2;
                var dy = dr.Top - hd - 12;
                dx = Math.Clamp(dx, wa0.X + 8, Math.Max(wa0.X + 8, wa0.Right - wd - 8));
                dy = Math.Clamp(dy, wa0.Y + 8, Math.Max(wa0.Y + 8, wa0.Bottom - hd - 8));
                Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST, dx, dy, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                ConfigStore.Log($"面板定位：贴 Dock 上方 屏{targetScreen.DeviceName.Trim()} {dx},{dy} {wd}x{hd} dock={dr.Left},{dr.Top}");
                return;
            }
        }

        var sz = PanelPixelSize(screen);
        if (sz.W <= 0) return;
        var w = sz.W;
        var h = sz.H;
        var wa = Core.ShellWorkArea.For(screen);
        var x = wa.X + (wa.Width - w) / 2;
        var y = wa.Y + Math.Max(0, (wa.Height - h) / 2 - 20);
        Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        ConfigStore.Log($"面板定位：屏幕居中 屏{screen.DeviceName.Trim()} {x},{y} {w}x{h}");
    }

    private void ComputePageSize()
    {
        var availW = ItemsHost.ActualWidth > 0 ? ItemsHost.ActualWidth : Math.Max(200, Width - 60);
        var availH = ItemsHost.ActualHeight > 0 ? ItemsHost.ActualHeight : Math.Max(200, Height - 170);

        var px = UiIconPx;
        _tileW = Math.Max(76, (int)Math.Round(px * 1.85)) + 8;
        _tileH = px + 46;
        _iconBasePx = px;
        ConfigStore.Log($"面板尺寸：图标 {px} · 格子 {_tileW}x{_tileH} · 系数 {_uiScale:0.##} · 缩放 {UiMetrics.DpiScaleOf(PickScreen()):0.##}");

        ItemsHost.CellWidth = _tileW;      // 图标区按网格列堆叠，框占 3 列、N 行
        ItemsHost.CellHeight = _tileH;

        _ = availW; _ = availH;   // 连续滚动不需要分页，宽高只为磁贴尺寸服务
    }

    private void RenderPage()
    {
        _renderToken++;
        var token = _renderToken;

        ItemsHost.Children.Clear();
        _tileFor.Clear();
        _tileView.Clear();
        _folderBlocks.Clear();
        _selected.Clear();
        _anchor = null;
        _focusEntry = null;
        _selBlock = null;

        CountText.Text = _cfg.Panel.Locked
            ? $"{_items.Count} 项 ｜ 单击选中 · 双击打开 · 可框选"
            : $"{_items.Count} 项";
        Scroller.ScrollToTop();

        if (_items.Count == 0)
        {
            ItemsHost.Children.Add(MakeEmptyHint());
            return;
        }

        // 图标按需解码，一次全建会把开面板卡住；先铺一屏，剩下的空闲批一点一点补
        var i = 0;
        void AppendChunk()
        {
            if (token != _renderToken) return;
            var end = Math.Min(_items.Count, i + 60);
            for (; i < end; i++)
            {
                var item = _items[i];
                ItemsHost.Children.Add(item is AppFolder folder
                    ? MakeFolderBlock(folder)
                    : MakeTile((AppEntry)item));
            }
            if (i < _items.Count)
                Dispatcher.BeginInvoke(new Action(AppendChunk), System.Windows.Threading.DispatcherPriority.Background);
        }
        AppendChunk();
    }

    private FrameworkElement MakeEmptyHint()
    {
        var tb = new TextBlock
        {
            Text = "没有匹配的应用",
            Foreground = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)),
            FontSize = 13,
            Margin = new Thickness(12)
        };
        return tb;
    }

    private FrameworkElement MakeTile(AppEntry app)
    {
        var px = UiIconPx;

        var image = new Image
        {
            Width = px,
            Height = px,
            Stretch = Stretch.Uniform,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        // 固定按 192 解码：改图标大小时只换显示尺寸，不再重新抽图（原来按显示尺寸取，滑块一动就是 98 次抽图）
        var bmp = IconService.Get(IconKey(app), TileIconPx);
        FrameworkElement visual;
        if (bmp != null)
        {
            image.Source = bmp;
            visual = image;
        }
        else
        {
            visual = new Border
            {
                Width = px - 2,
                Height = px - 2,
                CornerRadius = new CornerRadius(px * 0.22),
                Background = new SolidColorBrush(LetterColor(app.Name)),
                Child = new TextBlock
                {
                    Text = FirstLetter(app.Name),
                    FontSize = px * 0.46,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new Grid { Width = px, Height = px, Children = { visual } });
        stack.Children.Add(new TextBlock
        {
            Text = app.Name,
            Foreground = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)),
            FontSize = 11.5,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = _tileW - 10,
            Margin = new Thickness(0, 7, 0, 0)
        });

        var tile = new Border
        {
            Width = _tileW - 8,
            Height = _tileH - 8,
            CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 8, 6, 6),
            Margin = new Thickness(4),
            Child = stack,
            ToolTip = app.Name,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Top,   // 同一行里有高 3 行的文件夹框时，别被居中挤下去
            Tag = "nodrag"
        };
        _tileFor[app] = tile;
        _tileView[app] = tile;

        tile.MouseEnter += (_, _) =>
        {
            if (_selected.Contains(app)) return;
            tile.Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
        };
        tile.MouseLeave += (_, _) => tile.Background = _selected.Contains(app) ? SelectedBrush : Brushes.Transparent;

        // ---- 单击 = 选中（Ctrl 增减、Shift 连选），双击 = 启动，跟 Windows 桌面一致 ----
        // ---- 拖动：面板内排序 / 拖到 Dock 固定 / 把 Dock 图标拖下来取消固定 ----
        tile.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                _dragged = true;          // 双击的第二下别再变成拖动
                _dragActive = false;
                LaunchFromPanel(app);
                return;
            }

            SelectTile(app);
            _dragStart = e.GetPosition(this);
            _dragged = false;
            // 不设 e.Handled，窗口的拖动逻辑会自己判断 Tag=nodrag 跳过
        };
        tile.MouseMove += (_, e) =>
        {
            if (_dragged) return;          // 已经拖过一轮 / 双击启动中，别再起一次
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _dragStart.X) < 12 && Math.Abs(p.Y - _dragStart.Y) < 12) return;

            _dragged = true;
            _dragActive = true;
            // 框选过就整批拖走：把选区一起丢到分组胶囊上
            var many = _selected.Count > 1 && _selected.Contains(app)
                ? _selected.ToList()
                : new List<AppEntry> { app };
            DragBus.BeginMany(many, "panel");
            var oldOpacity = tile.Opacity;
            tile.Opacity = 0.45;           // 拖谁谁是半透明的，一眼看出"正在搬这个"
            try
            {
                DragDrop.DoDragDrop(tile, DragBus.Build(), DragDropEffects.Move | DragDropEffects.Copy);
            }
            finally
            {
                _dragActive = false;
                DragBus.End();
                tile.Background = _selected.Contains(app) ? SelectedBrush : Brushes.Transparent;
                tile.Opacity = oldOpacity;
            }
        };

        tile.AllowDrop = true;
        tile.DragEnter += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                // 磁贴自己带 AllowDrop，外部文件进来时这里若不定 Effects，
                // 光标会一直是"禁止"——必须在这里也给 Copy
                e.Effects = HasDraggable(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
                if (e.Effects == DragDropEffects.Copy)
                    tile.Background = new SolidColorBrush(Color.FromArgb(46, 143, 227, 255));
                e.Handled = true;
                return;
            }
            if (DragBus.App == null && DragBus.Folder == null) return;
            e.Effects = DragDropEffects.Move;
            tile.Background = new SolidColorBrush(Color.FromArgb(46, 143, 227, 255));
            e.Handled = true;
        };
        tile.DragLeave += (_, _) => tile.Background = Brushes.Transparent;
        tile.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = HasDraggable(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                return;
            }
            if (DragBus.App == null && DragBus.Folder == null) return;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
        tile.Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Handled = true;
                tile.Background = Brushes.Transparent;
                // 落在哪个图标上，就归到那个图标所属的分组
                var group = _groupOf.TryGetValue(app, out var g) ? g : TargetGroupForCurrentView();
                ImportFiles((string[])e.Data.GetData(DataFormats.FileDrop), group);
                return;
            }

            e.Handled = true;
            tile.Background = Brushes.Transparent;

            // 整块文件夹落到某个图标上 → 按"往下拖排后面 / 往上拖排前面"，落点是最后一个就排到末尾
            if (DragBus.Folder != null)
            {
                MoveFolderNear(DragBus.Folder, app.Identity, FolderMovingForward(DragBus.Folder, app.Identity));
                return;
            }

            // 从框里拖出来，落在别的图标上 → 先移出文件夹再排位
            if (DragBus.FromFolder != null)
            {
                var source = PanelFolders.Find(_cfg, DragBus.FromFolder);
                if (source?.Members != null)
                {
                    foreach (var draggedApp in DragBus.All)
                        source.Members.RemoveAll(m => string.Equals(m, draggedApp.Identity, StringComparison.OrdinalIgnoreCase));
                    ConfigStore.Save(_cfg);
                    ConfigStore.Log($"移出文件夹：{DragBus.All.Count} 个 ← {source.Name}（剩 {source.Members.Count} 个）");
                }
            }
            var dragged = DragBus.App;
            if (dragged == null || dragged == app) return;
            // 一次拖一批时不按"排到谁前面"处理，交给分组胶囊那条路
            if (DragBus.All.Count > 1) return;

            var fromDock = string.Equals(DragBus.Source, "dock", StringComparison.OrdinalIgnoreCase);
            if (fromDock)
            {
                // 从 Dock 拖到面板 = 不要这个图标了
                dragged.Pinned = false;
                AppOrder.SyncDockOrder(_cfg);
                ConfigStore.Save(_cfg);
                _onDockChanged();
                Reload();
                return;
            }

            // 面板内排序：往下拖排到落点后面，往上拖排到落点前面
            MoveBeforeOrAfter(dragged, app);
            ConfigStore.Save(_cfg);
            SplitApps();
            ApplyFilter();     // 只重排面板，不重建 Dock：底栏不会跟着闪
        };

        var menu = BuildAppMenu(app);
        GuardMenu(menu);

        // 右键自己接管：磁贴上的鼠标事件在多屏/高 DPI 下偶发收不到，这里按坐标命中判定
        tile.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var at = e.GetPosition(this);
            if (_selected.Count > 1 && _selected.Contains(app))
                ShowMenuAt(at, BuildSelectionMenu());
            else
                ShowMenuAt(at, menu);
        };

        return tile;
    }

    // ---------------- 文件夹（在图标区里框出一块区域） ----------------

    /// <summary>展开态：在图标区框出一块固定 3 列 × 至少 3 行的区域，标题在框顶，右上角收起箭头</summary>
    private FrameworkElement MakeFolderBlock(AppFolder folder)
    {
        var cols = Math.Max(1, Math.Min(6, folder.Cols <= 0 ? 3 : folder.Cols));   // 列数跟着当初框选的形状走
        var members = (folder.Members ?? new List<string>())
            .Select(id => _cfg.Apps.FirstOrDefault(a => string.Equals(a.Identity, id, StringComparison.OrdinalIgnoreCase)))
            .Where(a => a != null)
            .ToList();

        // 高度：手工设过 Rows 就按它（至少得装得下成员），没设就按成员数算；空框永远是 1 行起
        var needRows = members.Count == 0 ? 1 : (members.Count + cols - 1) / cols;
        var rows = Math.Max(needRows, Math.Max(0, Math.Min(6, folder.Rows)));
        if (rows < 1) rows = 1;

        // 框内格子要比全局格子收一圈：边框(1)+内衬(1) 吃掉 4px，框本身又比格子总和窄 6px，
        // 再留 2px 余量，格子才不会向右下溢出、最右/最下那格的选中框压在框线上。
        var cellW = Math.Max(1, (_tileW * cols - 12) / cols);
        var cellH = Math.Max(1, (_tileH * rows - 12) / rows);

        var grid = new Grid { Width = cols * cellW, HorizontalAlignment = HorizontalAlignment.Left };
        for (var c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cellW) });
        for (var r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(cellH) });

        if (members.Count == 0)
        {
            var hint = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4)
            };
            hint.Children.Add(new TextBlock
            {
                Text = "＋",
                FontSize = 22,
                Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            hint.Children.Add(new TextBlock
            {
                Text = "拖图标进框栏",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromArgb(130, 255, 255, 255)),
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            });
            grid.Children.Add(hint);
            ConfigStore.Log($"空框栏占位：{folder.Name}（{folder.Group}）");
        }

        for (var i = 0; i < members.Count; i++)
        {
            var cell = MakeFolderMemberTile(members[i], folder, cellW, cellH);
            Grid.SetRow(cell, i / cols);
            Grid.SetColumn(cell, i % cols);
            grid.Children.Add(cell);
        }

        var block = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(58, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(1),
            // 每块四周留 3px：两块相邻的框不会糊在一起，鼠标也不会误判点到隔壁框
            Margin = new Thickness(3),
            Width = cols * _tileW - 6,
            Height = rows * _tileH - 6,
            ClipToBounds = true,
            Child = grid,
            Cursor = Cursors.Hand,
            Tag = "nodrag",
            ToolTip = members.Count == 0
                ? "空框栏 · 拖图标进来"
                : $"{members.Count} 个图标"
        };
        MasonryPanel.SetCols(block, cols);
        MasonryPanel.SetSlots(block, rows);
        block.ContextMenu = BuildFolderMenu(folder);
        _folderBlocks.Add(block);

        // 右键框（包括空白格）也能解散/重命名
        block.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenuAt(e.GetPosition(this), BuildFolderMenu(folder));
        };

        // 按住框顶拖 = 把整块挪到别的图标前面
        var downAt = default(Point);
        var down = false;
        block.MouseLeftButtonDown += (_, e) =>
        {
            down = true;
            downAt = e.GetPosition(this);
        };
        block.MouseLeftButtonUp += (_, _) => down = false;
        block.MouseMove += (_, e) =>
        {
            if (!down || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - downAt.X) < 10 && Math.Abs(p.Y - downAt.Y) < 10) return;
            down = false;
            _dragActive = true;
            DragBus.BeginFolder(folder.Id);
            try
            {
                DragDrop.DoDragDrop(block, DragBus.BuildFolder(folder.Id), DragDropEffects.Move | DragDropEffects.Copy);
            }
            finally
            {
                _dragActive = false;
                DragBus.End();
            }
        };

        // 框本身也是拖放目标：拖进来的图标落到框里
        block.AllowDrop = true;
        block.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = HasDraggable(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                return;
            }
            if (DragBus.All.Count == 0 && DragBus.Folder == null) return;
            e.Effects = DragDropEffects.Move;
            block.BorderBrush = new SolidColorBrush(Color.FromArgb(120, 143, 227, 255));
            e.Handled = true;
        };
        block.DragLeave += (_, _) => block.BorderBrush = new SolidColorBrush(Color.FromArgb(58, 255, 255, 255));
        block.Drop += (_, e) =>
        {
            e.Handled = true;
            block.BorderBrush = new SolidColorBrush(Color.FromArgb(58, 255, 255, 255));

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                ImportFiles((string[])e.Data.GetData(DataFormats.FileDrop), folder.Group);
                return;
            }

            if (DragBus.Folder != null && !string.Equals(DragBus.Folder, folder.Id, StringComparison.OrdinalIgnoreCase))
            {
                // 整块压到另一块上：按"往下拖排后面 / 往上拖排前面"（压最后一块的下面就排到末尾）
                var anchorId = folder.Members?.FirstOrDefault();
                if (anchorId != null)
                    MoveFolderNear(DragBus.Folder, anchorId, FolderMovingForward(DragBus.Folder, anchorId));
                return;
            }

            // 框外的图标压到框上 = 收进这个框（不管是同组还是从别处拖来的，拖进来就是要放进去）
            if (DragBus.Folder == null)
            {
                var draggedApp = DragBus.App;
                if (draggedApp != null && InFolder(draggedApp, folder)) return;   // 本来就在这个框里
            }

            DropIntoFolder(folder, null);
        };

        return block;
    }

    /// <summary>这个图标是不是已经在这个框里了（成员表里有它，或者拖起来的来源就是它）</summary>
    private bool InFolder(AppEntry app, AppFolder folder)
    {
        if (folder?.Id == null) return false;
        if (string.Equals(DragBus.FromFolder, folder.Id, StringComparison.OrdinalIgnoreCase)) return true;
        return folder.Members != null && folder.Members.Any(m => SameId(m, app.Identity));
    }

    /// <summary>框内换顺序：改的是框里的成员顺序（框按这个顺序铺格子），不动面板全局顺序</summary>
    private void ReorderInFolder(AppFolder folder, AppEntry dragged, AppEntry target)
    {
        var members = folder.Members ??= new List<string>();
        var from = members.FindIndex(m => SameId(m, dragged.Identity));
        var to = members.FindIndex(m => SameId(m, target.Identity));
        if (from < 0 || to < 0 || from == to) return;

        var forward = from < to;                     // 往下拖 = 排到落点后面
        members.RemoveAt(from);
        var at = members.FindIndex(m => SameId(m, target.Identity));
        if (at < 0) at = members.Count;
        members.Insert(forward ? Math.Min(members.Count, at + 1) : at, dragged.Identity);

        ConfigStore.Save(_cfg);
        ConfigStore.Log($"框内排序：{dragged.Name} → {target.Name} 的{(forward ? "后面" : "前面")}（{folder.Name} 共 {members.Count} 个）");
        SplitApps();
        ApplyFilter();
    }

    /// <summary>当前面板上看到的一串"位置锚"：普通图标是它自己，文件夹框用它实际排在最先的那个成员</summary>
    private List<string> ViewAnchors()
    {
        var list = new List<string>();
        foreach (var item in _items)
        {
            if (item is AppEntry a) list.Add(a.Identity);
            else if (item is AppFolder f && f.Members != null && f.Members.Count > 0) list.Add(FolderAnchor(f));
        }
        return list;
    }

    /// <summary>
    /// 框在面板上的位置由"整组里排在最前的那个成员"决定（渲染时第一个被扫到的成员就成块），
    /// 所以锚必须按 PanelOrder 取最早的那个，不能死认 Members[0]（框内换过顺序后两者会不一致）。
    /// </summary>
    private string FolderAnchor(AppFolder f)
    {
        if (f?.Members == null || f.Members.Count == 0) return null;
        var order = _cfg.PanelOrder ?? new List<string>();
        var best = f.Members[0];
        var bestIdx = int.MaxValue;
        foreach (var m in f.Members)
        {
            var i = order.FindIndex(x => SameId(x, m));
            if (i >= 0 && i < bestIdx) { bestIdx = i; best = m; }
        }
        return best;
    }

    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>这个图标在面板上占的位置由谁代表：在框里就是那个框的锚（整组里排最前的成员）</summary>
    private string AnchorOf(AppEntry app)
    {
        var folder = PanelFolders.FolderOf(_cfg, app);
        if (folder?.Members != null && folder.Members.Count > 0) return FolderAnchor(folder);
        return app.Identity;
    }

    /// <summary>拖动的图标原本是不是在落点之前（往下拖）</summary>
    private bool IsMovingForward(AppEntry dragged, AppEntry target)
    {
        var anchors = ViewAnchors();     // 按"界面上实际看到的顺序"比，跳过框里被折叠的那些成员
        var a = anchors.FindIndex(x => SameId(x, AnchorOf(dragged)));
        var b = anchors.FindIndex(x => SameId(x, AnchorOf(target)));
        return a >= 0 && b >= 0 && a < b;
    }

    /// <summary>往下拖时"排到落点后面"用的锚点：界面上落点的下一个位置；没有下一个就 null（= 排到末尾）</summary>
    private string AfterAnchor(AppEntry target)
    {
        var anchors = ViewAnchors();
        var idx = anchors.FindIndex(x => SameId(x, AnchorOf(target)));
        if (idx < 0) return target.Identity;
        return idx + 1 < anchors.Count ? anchors[idx + 1] : null;
    }

    /// <summary>把图标按"落点前面/后面"插进面板顺序：往下拖排到落点后面，往上拖排到落点前面</summary>
    private void MoveBeforeOrAfter(AppEntry dragged, AppEntry target)
    {
        var forward = IsMovingForward(dragged, target);
        var anchor = forward ? AfterAnchor(target) : AnchorOf(target);
        AppOrder.MoveInPanel(_cfg, dragged.Identity, anchor, _filtered.Select(x => x.Identity));
        ConfigStore.Log($"面板排序：{dragged.Name} → 落点 {target.Name} 的{(forward ? "后面" : "前面")}（锚 {(anchor == null ? "末尾" : anchor)}）");
    }

    /// <summary>把一个图标拖进文件夹；beforeId 非空就插在它前面，否则排到最后</summary>
    private void DropIntoFolder(AppFolder folder, string beforeId)
    {
        var many = DragBus.All;
        ConfigStore.Log($"框内落点：{many.Count} 个（来源 {DragBus.FromFolder ?? "无"}）→ {folder.Name} 前于 {beforeId ?? "末尾"}");
        if (many.Count == 0) return;

        folder.Members ??= new List<string>();
        var moved = 0;
        foreach (var a in many)
        {
            if (string.IsNullOrEmpty(a.Identity)) continue;
            var already = folder.Members.Any(m => string.Equals(m, a.Identity, StringComparison.OrdinalIgnoreCase));
            if (!already) AppGrouper.SetGroup(_cfg, a, folder.Group);   // 先归到文件夹所在分组，才能进框
            DropRemoveFromOldFolder(folder.Id, a.Identity);
            folder.Members.RemoveAll(m => string.Equals(m, a.Identity, StringComparison.OrdinalIgnoreCase));

            var at = beforeId == null
                ? folder.Members.Count
                : folder.Members.FindIndex(m => string.Equals(m, beforeId, StringComparison.OrdinalIgnoreCase));
            if (at < 0) at = folder.Members.Count;
            folder.Members.Insert(at, a.Identity);
            moved++;
        }

        if (moved == 0) return;
        ConfigStore.Save(_cfg);
        ConfigStore.Log($"文件夹收纳：{moved} 个 → {folder.Name}（共 {folder.Members.Count} 个）");
        _selected.Clear();
        SplitApps();
        ApplyFilter();
    }

    /// <summary>从别的文件夹里摘掉（拖进另一个框时不能两边都挂着）</summary>
    private void DropRemoveFromOldFolder(string keepId, string identity)
    {
        foreach (var f in _cfg.Folders ?? new List<AppFolder>())
        {
            if (string.Equals(f.Id, keepId, StringComparison.OrdinalIgnoreCase)) continue;
            f.Members?.RemoveAll(m => string.Equals(m, identity, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// 把整块文件夹挪到落点前面（beforeIdentity 为空 = 挪到最后）。
    /// 必须整组成员一起搬：只搬成员[0]的话，块在面板上的位置由"最靠前的那个成员"决定，
    /// 于是块看着根本没动、永远到不了末尾（跟当初图标拖不到最后是同一个坑）。
    /// </summary>
    private void MoveFolderBefore(string folderId, string beforeIdentity)
    {
        var folder = PanelFolders.Find(_cfg, folderId);
        if (folder?.Members == null || folder.Members.Count == 0) return;

        // 落点就在这块自己身上 → 不用动
        if (!string.IsNullOrEmpty(beforeIdentity) &&
            folder.Members.Any(m => SameId(m, beforeIdentity))) return;

        var order = _filtered.Select(x => x.Identity).ToList();
        foreach (var m in folder.Members)
            AppOrder.MoveInPanel(_cfg, m, beforeIdentity, order);   // 逐个插到同一锚前，相对顺序不变、成员连号

        ConfigStore.Save(_cfg);
        ConfigStore.Log($"文件夹换位：{folder.Name} → 前于 {beforeIdentity ?? "末尾"}");
        SplitApps();
        ApplyFilter();
    }

    /// <summary>落点如果是框里的图标，就用那个框的锚（框的头一个成员）来定位</summary>
    private string BlockAnchorOf(string identity)
    {
        var app = _cfg.Apps.FirstOrDefault(a => SameId(a.Identity, identity));
        return app == null ? identity : AnchorOf(app);
    }

    /// <summary>整块往下拖（落点在这块后面）</summary>
    private bool FolderMovingForward(string folderId, string targetIdentity)
    {
        var folder = PanelFolders.Find(_cfg, folderId);
        var self = FolderAnchor(folder);
        if (self == null) return false;

        var anchors = ViewAnchors();
        var a = anchors.FindIndex(x => SameId(x, self));
        var b = anchors.FindIndex(x => SameId(x, BlockAnchorOf(targetIdentity)));
        return a >= 0 && b >= 0 && a < b;
    }

    /// <summary>整块挪到落点前/后：往下拖排到落点后面（落点已是最后一个就排到末尾）</summary>
    private void MoveFolderNear(string folderId, string targetIdentity, bool forward)
    {
        var folder = PanelFolders.Find(_cfg, folderId);
        if (folder?.Members == null || folder.Members.Count == 0) return;

        var anchors = ViewAnchors();
        var ti = anchors.FindIndex(x => SameId(x, BlockAnchorOf(targetIdentity)));
        string before;
        if (!forward) before = BlockAnchorOf(targetIdentity);
        else before = ti >= 0 && ti + 1 < anchors.Count ? anchors[ti + 1] : null;

        MoveFolderBefore(folderId, before);
    }

    /// <summary>
    /// 框里的图标：点一下启动、右键出单图标菜单、按住拖可以换顺序或拖出框。
    /// cellW/cellH 是框内实际格子（比全局格子小一点点），保证最右/最下那格的选中框
    /// 和框栏边框之间留出间隙，不会压在边框上。
    /// </summary>
    private FrameworkElement MakeFolderMemberTile(AppEntry app, AppFolder folder, double cellW, double cellH)
    {
        var px = UiIconPx;
        var icon = BuildIconVisual(app, px);

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new Grid { Width = px, Height = px, Children = { icon } });
        stack.Children.Add(new TextBlock
        {
            Text = app.Name,
            Foreground = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)),
            FontSize = 11.5,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = cellW - 12,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var tile = new Border
        {
            Width = cellW - 8,
            Height = cellH - 8,
            CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 6, 6, 4),
            Margin = new Thickness(4),
            Child = stack,
            Cursor = Cursors.Hand,
            ToolTip = app.Name,
            Tag = "nodrag"
        };
        _tileView[app] = tile;

        tile.MouseEnter += (_, _) => { if (!_selected.Contains(app)) tile.Background = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)); };
        tile.MouseLeave += (_, _) => tile.Background = _selected.Contains(app) ? SelectedBrush : Brushes.Transparent;
        tile.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            // 右键框里的图标也走"文件夹的操作"：这里是框的地盘，不是单个应用的地盘
            ShowMenuAt(e.GetPosition(this), BuildFolderMenu(folder, app));
        };

        // 拖：框内换顺序；拖到框外 = 移出文件夹；单击选中、双击启动
        var downAt = default(Point);
        var down = false;
        tile.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                down = false;
                LaunchFromPanel(app);
                return;
            }
            SelectTile(app);
            down = true;
            downAt = e.GetPosition(this);
        };
        tile.MouseLeftButtonUp += (_, _) => down = false;
        tile.MouseMove += (_, e) =>
        {
            if (!down || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - downAt.X) < 10 && Math.Abs(p.Y - downAt.Y) < 10) return;
            down = false;
            _dragActive = true;
            DragBus.Begin(app, "panel");
            DragBus.FromFolder = folder.Id;
            ConfigStore.Log($"框内拖动：{app.Name}（{folder.Name}）");
            var oldOpacity = tile.Opacity;
            tile.Opacity = 0.45;
            try
            {
                DragDrop.DoDragDrop(tile, DragBus.Build(), DragDropEffects.Move | DragDropEffects.Copy);
            }
            finally
            {
                _dragActive = false;
                DragBus.End();
                tile.Opacity = oldOpacity;
            }
        };

        tile.AllowDrop = true;
        tile.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = HasDraggable(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                return;
            }
            if (DragBus.All.Count == 0 && DragBus.Folder == null) return;
            e.Effects = DragDropEffects.Move;
            tile.Background = new SolidColorBrush(Color.FromArgb(46, 143, 227, 255));
            e.Handled = true;
        };
        tile.DragLeave += (_, _) => tile.Background = Brushes.Transparent;
        tile.Drop += (_, e) =>
        {
            e.Handled = true;
            tile.Background = Brushes.Transparent;

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                ImportFiles((string[])e.Data.GetData(DataFormats.FileDrop), folder.Group);
                return;
            }

            if (DragBus.Folder != null)
            {
                // 整块压到"另一个框的成员"上 = 按那个框整体定位；压回自己身上就不动
                if (!string.Equals(DragBus.Folder, folder.Id, StringComparison.OrdinalIgnoreCase))
                {
                    var anchorId = folder.Members?.FirstOrDefault() ?? app.Identity;
                    MoveFolderNear(DragBus.Folder, anchorId, FolderMovingForward(DragBus.Folder, anchorId));
                }
                return;
            }

            var draggedApp = DragBus.App;
            if (draggedApp == null || draggedApp == app) return;

            // 本来就在这个框里 → 只是框内换顺序（改成员顺序，不动面板全局顺序）
            if (InFolder(draggedApp, folder))
            {
                ReorderInFolder(folder, draggedApp, app);
                return;
            }

            // 框外的图标（同组、别的分组、桌面、Dock）压到框里 → 收进这个框，插到被压住的那个前面
            DropIntoFolder(folder, app.Identity);
        };

        return tile;
    }

    /// <summary>收起来的样子：一个小方块里塞 2×2 个小图标，点一下重新展开</summary>
    private FrameworkElement MakeFolderTile(AppFolder folder)
    {
        var px = UiIconPx;
        var members = (folder.Members ?? new List<string>())
            .Select(id => _cfg.Apps.FirstOrDefault(a => string.Equals(a.Identity, id, StringComparison.OrdinalIgnoreCase)))
            .Where(a => a != null)
            .Take(4)
            .ToList();

        var mini = Math.Max(16, (px - 14) / 2);
        var grid = new Grid { Width = px, Height = px };
        for (var i = 0; i < 2; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (var i = 0; i < 4; i++)
        {
            var cell = new Border
            {
                Margin = new Thickness(2),
                Background = Brushes.Transparent,
                Child = i < members.Count ? MiniIcon(members[i], mini) : null
            };
            Grid.SetRow(cell, i / 2);
            Grid.SetColumn(cell, i % 2);
            grid.Children.Add(cell);
        }

        // 方块本体：半透明白底 + 细描边，跟系统"文件夹"那种观感一致
        var plate = new Border
        {
            Width = px,
            Height = px,
            CornerRadius = new CornerRadius(px * 0.24),
            Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = grid
        };

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(plate);
        stack.Children.Add(new TextBlock
        {
            Text = folder.Name,
            Foreground = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)),
            FontSize = 11.5,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = _tileW - 10,
            Margin = new Thickness(0, 7, 0, 0)
        });

        var tile = new Border
        {
            Width = _tileW - 8,
            Height = _tileH - 8,
            CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 8, 6, 6),
            Margin = new Thickness(4),
            Child = stack,
            ToolTip = folder.Name,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Top,
            Tag = "nodrag"
        };

        tile.MouseEnter += (_, _) => tile.Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
        tile.MouseLeave += (_, _) => { if (DragBus.App == null) tile.Background = Brushes.Transparent; };
        // 单击选中这一块，双击展开成一整块（跟 Windows 里单击选中、双击打开文件夹一致）
        tile.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                folder.Expanded = true;      // 点两下重新展开成一整块
                ConfigStore.Save(_cfg);
                ApplyFilter();
                return;
            }
            SelectBlock(tile);
        };

        var menu = BuildFolderMenu(folder);
        tile.ContextMenu = menu;
        tile.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenuAt(e.GetPosition(this), BuildFolderMenu(folder));
        };

        // 把图标拖到文件夹方块上 = 收进这个文件夹
        tile.AllowDrop = true;
        tile.DragEnter += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = HasDraggable(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
                if (e.Effects == DragDropEffects.Copy) tile.Background = new SolidColorBrush(Color.FromArgb(46, 143, 227, 255));
                e.Handled = true;
                return;
            }
            if (DragBus.All.Count == 0 && DragBus.Folder == null) return;
            e.Effects = DragDropEffects.Move;
            tile.Background = new SolidColorBrush(Color.FromArgb(46, 143, 227, 255));
            e.Handled = true;
        };
        tile.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = HasDraggable(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
                return;
            }
            if (DragBus.All.Count == 0 && DragBus.Folder == null) return;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
        tile.DragLeave += (_, _) => tile.Background = Brushes.Transparent;
        tile.Drop += (_, e) =>
        {
            e.Handled = true;
            tile.Background = Brushes.Transparent;

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                ImportFiles((string[])e.Data.GetData(DataFormats.FileDrop), folder.Group);
                return;
            }

            // 整块文件夹拖到小方块上 → 整块挪到它前面
            if (DragBus.Folder != null)
            {
                if (!string.Equals(DragBus.Folder, folder.Id, StringComparison.OrdinalIgnoreCase))
                    MoveFolderBefore(DragBus.Folder, folder.Members?.FirstOrDefault());
                return;
            }

            if (DragBus.FromFolder != null &&
                string.Equals(DragBus.FromFolder, folder.Id, StringComparison.OrdinalIgnoreCase))
                return;   // 拖的就是自己框里的图标，拖回来不算

            DropIntoFolder(folder, null);
        };

        return tile;
    }

    private FrameworkElement MiniIcon(AppEntry app, double size)
    {
        var image = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var bmp = IconService.Get(IconKey(app), 64);
        if (bmp != null)
        {
            image.Source = bmp;
            return image;
        }
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.22),
            Background = new SolidColorBrush(LetterColor(app.Name)),
            Child = new TextBlock
            {
                Text = FirstLetter(app.Name),
                FontSize = size * 0.46,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    /// <summary>图标本体：取不到图片时退回"首字色块"</summary>
    private FrameworkElement BuildIconVisual(AppEntry app, double px)
    {
        var bmp = IconService.Get(IconKey(app), TileIconPx);
        if (bmp != null)
        {
            var image = new Image
            {
                Width = px,
                Height = px,
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true,
                Source = bmp
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            return image;
        }
        return new Border
        {
            Width = px - 2,
            Height = px - 2,
            CornerRadius = new CornerRadius(px * 0.22),
            Background = new SolidColorBrush(LetterColor(app.Name)),
            Child = new TextBlock
            {
                Text = FirstLetter(app.Name),
                FontSize = px * 0.46,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private ContextMenu BuildFolderMenu(AppFolder folder, AppEntry rightClicked = null)
    {
        var menu = new ContextMenu();

        // 框栏（面板上的这个方框）自己的动作：先给"改名字"，再给"新建"，
        // 这样不用退回空白处也能在这个分组里再开一个空框栏
        var miRenameFolder = new MenuItem { Header = "重命名" };
        miRenameFolder.Click += (_, _) => RenameFolder(folder);
        menu.Items.Add(miRenameFolder);

        var miNew = new MenuItem { Header = "新建" };
        var miNewEmpty = new MenuItem { Header = "框栏" };
        miNewEmpty.Click += (_, _) => CreateEmptyFolder(folder.Group);
        var miNewDir = new MenuItem { Header = "文件夹" };
        miNewDir.Click += (_, _) => CreateOnDesktop(true);
        var miNewText = new MenuItem { Header = "文本文档" };
        miNewText.Click += (_, _) => CreateOnDesktop(false);
        miNew.Items.Add(miNewEmpty);
        miNew.Items.Add(miNewDir);
        miNew.Items.Add(miNewText);
        menu.Items.Add(miNew);

        // 手输大小：不再给一串预设让人挑，直接弹窗填"几×几"
        var miSize = new MenuItem { Header = "框栏大小" };
        miSize.Click += (_, _) => AskFolderSize(folder);
        menu.Items.Add(Sep());
        menu.Items.Add(miSize);

        if (rightClicked != null)
        {
            var miOpen = new MenuItem { Header = "启动" };
            miOpen.Click += (_, _) => { if (Launcher.Launch(rightClicked)) ClosePanel(); };
            menu.Items.Add(miOpen);
        }
        menu.Items.Add(Sep());

        var miDissolve = new MenuItem { Header = "解散框栏" };
        miDissolve.Click += (_, _) => DissolveFolder(folder);

        menu.Items.Add(miDissolve);
        GuardMenu(menu);
        return menu;
    }

    /// <summary>弹窗手输框大小：× 固定在中间，只填左右两个数字（右=行，0 表示按成员数自动）</summary>
    private void AskFolderSize(AppFolder folder)
    {
        var c = Math.Max(1, Math.Min(6, folder.Cols <= 0 ? 3 : folder.Cols));
        var r = FolderRowsOf(folder);

        _dialogOpen = true;
        var size = SizePrompt.Ask(this, c, r);
        _dialogOpen = false;
        if (size == null) return;

        SetFolderSize(folder, size.Value.Cols, size.Value.Rows);
    }

    /// <summary>框当前实际占几行：手工设过就按它（但至少装得下成员），没设就按成员数算</summary>
    private int FolderRowsOf(AppFolder folder)
    {
        var cols = Math.Max(1, Math.Min(6, folder.Cols <= 0 ? 3 : folder.Cols));
        var n = 0;
        foreach (var id in folder.Members ?? new List<string>())
            if (_cfg.Apps.Any(a => string.Equals(a.Identity, id, StringComparison.OrdinalIgnoreCase))) n++;
        var need = n == 0 ? 1 : (n + cols - 1) / cols;
        var want = folder.Rows > 0 ? Math.Min(6, folder.Rows) : 0;
        return Math.Max(need, want);
    }

    /// <summary>改框的列/行（rows=0 表示回到自动）</summary>
    private void SetFolderSize(AppFolder folder, int cols, int rows)
    {
        folder.Cols = Math.Max(1, Math.Min(6, cols));
        folder.Rows = rows <= 0 ? 0 : Math.Max(1, Math.Min(6, rows));
        ConfigStore.Save(_cfg);
        ConfigStore.Log($"文件夹大小：{folder.Name} → {folder.Cols} × {(folder.Rows == 0 ? "自动" : folder.Rows.ToString())}");
        ApplyFilter();
    }

    private void RenameFolder(AppFolder folder)
    {
        _dialogOpen = true;
        var input = TextPrompt.Ask(this, "重命名框栏", "新名字：", folder.Name);
        _dialogOpen = false;
        if (input == null) return;
        var name = input.Trim();
        if (name.Length == 0 || string.Equals(name, folder.Name, StringComparison.Ordinal)) return;
        PanelFolders.Rename(_cfg, folder, name);
        ConfigStore.Save(_cfg);
        ConfigStore.Log($"文件夹重命名：{folder.Name}");
        ApplyFilter();
    }

    private void DissolveFolder(AppFolder folder)
    {
        _dialogOpen = true;
        var answer = GlassDialog.Confirm(this,
            $"解散「{folder.Name}」？",
            $"图标会留在「{folder.Group}」分组里。",
            "解散", "取消");
        _dialogOpen = false;
        if (!answer) return;

        PanelFolders.Dissolve(_cfg, folder);
        ConfigStore.Save(_cfg);
        ConfigStore.Log($"解散文件夹：{folder.Name}");
        BuildChips();
        ApplyFilter();
    }

    /// <summary>选中一批图标后在这个分组下建一个框栏（不弹名字，默认「框栏」）</summary>
    private void CreateFolderFromSelection(List<AppEntry> targets, string group)
    {
        if (targets == null || targets.Count < 2) return;

        var cols = _selCols > 0 ? _selCols : 3;

        // 同一批图标又框了一次（上次形状不对想重来）：把已有那个框的列数改掉，
        // 不要再建一个重复的框出来
        var ids = targets.Select(t => t.Identity).ToList();
        AppFolder same = null;
        foreach (var f in _cfg.Folders ?? new List<AppFolder>())
        {
            if (f.Members == null || f.Members.Count != ids.Count) continue;
            var equal = true;
            foreach (var m in f.Members)
            {
                if (!ids.Any(i => SameId(i, m))) { equal = false; break; }
            }
            if (equal) { same = f; break; }
        }
        if (same != null)
        {
            same.Cols = Math.Max(1, Math.Min(6, cols));
            ConfigStore.Save(_cfg);
            ConfigStore.Log($"框栏形状：{same.Name} → {same.Cols} 列（{same.Members.Count} 个）");
            _selected.Clear();
            SplitApps();
            ApplyFilter();
            return;
        }

        var folder = PanelFolders.Create(_cfg, targets, group, NextFolderName(group), cols);

        // 兜底：成员不足两个的框栏不要留在配置里（否则面板上会多出一块空的小方框）
        if (folder.Members == null || folder.Members.Count < 2)
        {
            _cfg.Folders?.Remove(folder);
            ConfigStore.Log($"没建框栏：有效成员只有 {folder.Members?.Count ?? 0} 个（至少要 2 个）");
            _selected.Clear();
            BuildChips();
            ApplyFilter();
            return;
        }

        ConfigStore.Save(_cfg);
        ConfigStore.Log($"新建框栏：{folder.Name}（{folder.Members.Count} 个，{folder.Cols} 列）→ {folder.Group}");
        _selected.Clear();
        SplitApps();
        ApplyFilter();
    }

    /// <summary>右键落在文件夹框（含框内空白格）上：别抢，交给框自己的菜单</summary>
    private bool IsInsideFolderBlock(DependencyObject src)
    {
        if (_folderBlocks.Count == 0) return false;
        var node = src;
        var guard = 0;
        while (node != null && guard++ < 40)
        {
            if (node is FrameworkElement fe && _folderBlocks.Contains(fe)) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    /// <summary>右键落在哪个分组胶囊上：返回它自己的菜单（没菜单的胶囊返回 null）</summary>
    private ContextMenu ChipMenuAt(DependencyObject src)
    {
        if (_chipMenus.Count == 0) return null;
        var node = src;
        var guard = 0;
        while (node != null && guard++ < 40)
        {
            if (node is FrameworkElement fe && _chipMenus.TryGetValue(fe, out var menu)) return menu;
            try { node = VisualTreeHelper.GetParent(node); }
            catch { return null; }
        }
        return null;
    }

    /// <summary>窗口级兜底：右键落在哪块磁贴上，就弹那块的菜单（多选时弹批量菜单）</summary>
    private void OnWindowRightDown(object sender, MouseButtonEventArgs e)
    {
        if (_menuOpen) return;
        if (IsInsideFolderBlock(e.OriginalSource as DependencyObject)) return;

        // 点在分组胶囊上 = 弹这个分组自己的菜单（左移/右移/重命名/删除），
        // 不能因为"不是磁贴"就当成空白，那样同一个胶囊右键会时而分组菜单、时而面板菜单。
        var chipMenu = ChipMenuAt(e.OriginalSource as DependencyObject);
        if (chipMenu != null)
        {
            e.Handled = true;
            ShowMenuAt(e.GetPosition(this), chipMenu);
            return;
        }

        var p = e.GetPosition(this);
        AppEntry hit = null;
        FrameworkElement hitTile = null;
        foreach (var kv in _tileFor)
        {
            var tile = kv.Value;
            if (!tile.IsVisible) continue;
            try
            {
                var origin = tile.TransformToAncestor(this).Transform(new Point(0, 0));
                if (new Rect(origin, new Size(tile.ActualWidth, tile.ActualHeight)).Contains(p))
                {
                    hit = kv.Key;
                    hitTile = tile;
                    break;
                }
            }
            catch { }
        }
        if (hit == null || hitTile == null)
        {
            // 空白处右键：优先弹 Windows 原生桌面菜单（查看/排序/刷新/新建/显示设置/个性化），
            // 我们自己的项追加在菜单最下面，和右键图标的做法保持一致
            e.Handled = true;
            try
            {
                var sp = PointToScreen(p);
                var hwnd = new WindowInteropHelper(this).Handle;
                if (ShellMenu.ShowForDesktop(hwnd, (int)sp.X, (int)sp.Y, BuildBlankShellItems(), out var err))
                {
                    ConfigStore.Log("原生桌面右键");
                    return;
                }
                ConfigStore.Log("原生桌面右键失败，退回自绘菜单：" + err);
            }
            catch (Exception ex)
            {
                ConfigStore.Log("原生桌面右键异常，退回自绘菜单：" + ex.Message);
            }
            ShowMenuAt(p, BuildBlankMenu());
            return;
        }

        e.Handled = true;

        // 右键走 Windows 原装菜单（打开方式/发送到/属性/兼容性都在），
        // 自己的几项由 ShellMenu 插到菜单末尾；失败则退回自绘菜单。
        // 右键的这个图标在框选集合里（且不止一个）时，菜单换成"批量"那一套：
        // 建面板文件夹 / 批量移入分组 / 批量删除，跟自绘的批量菜单内容一致。
        var multi = _selected.Count > 1 && _selected.Contains(hit);
        if (!string.IsNullOrWhiteSpace(hit.Path) &&
            !string.Equals(hit.Source, "uwp", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var sp = PointToScreen(p);
                var hwnd = new WindowInteropHelper(this).Handle;
                var own = multi ? BuildSelectionShellItems() : BuildOwnShellItems(hit);
                if (ShellMenu.ShowForPath(hwnd, hit.Path, (int)sp.X, (int)sp.Y, own, out var err))
                {
                    ConfigStore.Log(multi
                        ? $"原生右键（批量 {_selected.Count} 个）：{hit.Name}"
                        : $"原生右键：{hit.Name}");
                    return;
                }
                ConfigStore.Log("原生右键失败，退回自绘菜单：" + err);
            }
            catch (Exception ex)
            {
                ConfigStore.Log("原生右键异常，退回自绘菜单：" + ex.Message);
            }
        }

        if (multi)
            ShowMenuAt(p, BuildSelectionMenu());
        else
            ShowMenuAt(p, BuildAppMenu(hit));
    }

    /// <summary>框选了多个图标时，追加到原生菜单末尾的批量项（建文件夹 / 移入分组 / 删除 / 取消选择）</summary>
    private List<ShellMenu.OwnItem> BuildSelectionShellItems()
    {
        var targets = _selected.ToList();
        var list = new List<ShellMenu.OwnItem>();
        if (targets.Count == 0) return list;

        // 框栏是"分组里的一块"：正在某个分组视图里就用它，在「全部」里框选则按第一个选中图标所在分组算
        var group = TargetGroupForCurrentView()
                    ?? (_groupOf.TryGetValue(targets[0], out var g) ? g : null);

        list.Add(new ShellMenu.OwnItem
        {
            Text = "建立框栏",
            Click = () => CreateFolderFromSelection(targets, group)
        });

        list.Add(new ShellMenu.OwnItem
        {
            Text = "移入分组",
            Children = BuildGroupShellItems(targets)
        });

        list.Add(new ShellMenu.OwnItem
        {
            Text = "删除图标",
            Click = () => DeleteApps(targets)
        });

        list.Add(new ShellMenu.OwnItem
        {
            Text = "取消选择",
            Click = () => ClearSelection()
        });

        return list;
    }

    /// <summary>追加到原生菜单最下面的那几项（顺序 = 显示顺序，作为一整组）</summary>
    private List<ShellMenu.OwnItem> BuildOwnShellItems(AppEntry app)
    {
        var list = new List<ShellMenu.OwnItem>();

        list.Add(new ShellMenu.OwnItem
        {
            Text = app.Pinned ? "从 Dock 移除" : "固定到 Dock",
            Click = () =>
            {
                app.Pinned = !app.Pinned;
                ConfigStore.Save(_cfg);
                _onRefresh?.Invoke();
                Reload();
            }
        });

        // 「移入分组」直接做成原生菜单里的子菜单：以前是点完再弹一个 WPF 弹出菜单，
        // 但原生菜单刚关掉时鼠标还处在菜单捕获状态，WPF 的 ContextMenu 一开就被判成"点到外面"而立刻收起，
        // 表现就是点了没有任何反应。放进同一个原生菜单里就不存在这个时序问题。
        list.Add(new ShellMenu.OwnItem
        {
            Text = "移入分组",
            Children = BuildGroupShellItems(new List<AppEntry> { app })
        });

        list.Add(new ShellMenu.OwnItem
        {
            Text = "从面板移除",
            Click = () => DeleteApps(new List<AppEntry> { app })
        });

        // 打开文件所在位置：文件夹直接进它本身，文件在资源管理器里选中它。
        // 自己加一项的理由：Windows 原生菜单只对快捷方式给"打开文件位置"，
        // 普通文件 / 文件夹 / exe 都没有，补齐后每种图标右键表现一致。
        if (HasRealPath(app))
        {
            list.Add(new ShellMenu.OwnItem
            {
                Text = "打开位置",
                Click = () => Launcher.OpenFileLocation(app)
            });
        }

        return list;
    }

    /// <summary>能不能在资源管理器里定位（UWP、纯 shell 项、无路径的都不行）</summary>
    private static bool HasRealPath(AppEntry app)
    {
        var p = app?.Path;
        if (string.IsNullOrWhiteSpace(p)) return false;
        if (p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return false;
        return Directory.Exists(p) || File.Exists(p);
    }

    /// <summary>原生菜单里的「移入分组」子菜单：分组名单 + 新建分组 + 恢复自动判定</summary>
    private List<ShellMenu.OwnItem> BuildGroupShellItems(List<AppEntry> targets)
    {
        var list = new List<ShellMenu.OwnItem>();
        var take = targets ?? new List<AppEntry>();

        foreach (var g in PanelEdit.EditableGroups(_cfg))
        {
            var name = g;
            list.Add(new ShellMenu.OwnItem { Text = name, Click = () => AssignGroup(take, name) });
        }

        list.Add(new ShellMenu.OwnItem { Text = "新建分组", Click = () => CreateGroupFor(take) });
        list.Add(new ShellMenu.OwnItem { Text = "恢复自动判定", Click = () => AssignGroup(take, null) });
        return list;
    }

    /// <summary>「移入分组 → 新建分组…」：起个名字，选中的图标一起挪进去</summary>
    private void CreateGroupFor(List<AppEntry> targets)
    {
        var take = targets ?? new List<AppEntry>();
        _dialogOpen = true;
        var name = TextPrompt.Ask(this, "新建分组", "名字：");
        _dialogOpen = false;
        if (string.IsNullOrWhiteSpace(name)) return;
        AppGrouper.EnsureGroup(_cfg, name);
        AssignGroup(take, name.Trim());
    }

    /// <summary>单个应用的右键菜单：固定/取消固定、移入分组、打开位置、删除图标</summary>
    private ContextMenu BuildAppMenu(AppEntry app)
    {
        var menu = new ContextMenu();

        var miPin = new MenuItem { Header = app.Pinned ? "从 Dock 移除" : "固定到 Dock" };
        miPin.Click += (_, _) =>
        {
            app.Pinned = !app.Pinned;
            ConfigStore.Save(_cfg);
            _onRefresh?.Invoke();
            Reload();
        };

        var miLoc = new MenuItem { Header = "打开位置" };
        miLoc.Click += (_, _) => Launcher.OpenFileLocation(app);

        var miGroup = new MenuItem { Header = "移入分组" };
        miGroup.Items.Add(BuildGroupSubmenu(new List<AppEntry> { app }));

        var miDelete = new MenuItem { Header = "删除图标" };
        miDelete.Click += (_, _) => DeleteApps(new List<AppEntry> { app });

        menu.Items.Add(miPin);
        menu.Items.Add(miGroup);
        menu.Items.Add(Sep());
        if (HasRealPath(app)) menu.Items.Add(miLoc);
        menu.Items.Add(miDelete);

        // 已经在文件夹里：给一条"拿出来"的出口
        var folder = PanelFolders.FolderOf(_cfg, app);
        if (folder != null)
        {
            var miOut = new MenuItem { Header = "移出框栏" };
            miOut.Click += (_, _) =>
            {
                folder.Members?.RemoveAll(m => string.Equals(m, app.Identity, StringComparison.OrdinalIgnoreCase));
                ConfigStore.Save(_cfg);
                ConfigStore.Log($"移出文件夹：{app.Name} ← {folder.Name}");
                SplitApps();
                ApplyFilter();
            };
            menu.Items.Add(Sep());
            menu.Items.Add(miOut);
        }
        return menu;
    }

    /// <summary>菜单弹在鼠标右键按下的那个点上（窗口内 DIP 坐标），不再钉在磁贴右下角</summary>
    private void ShowMenuAt(Point at, ContextMenu menu)
    {
        _menuOpen = true;
        menu.PlacementTarget = this;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.RelativePoint;
        menu.PlacementRectangle = new Rect(at.X, at.Y, 0, 0);
        menu.HorizontalOffset = 2;
        menu.VerticalOffset = 2;
        menu.IsOpen = true;
        ConfigStore.Log($"弹出菜单：{menu.Items.Count} 项 @{at.X:0},{at.Y:0}");
    }

    /// <summary>空白处右键时追加到 Windows 原生桌面菜单最下面的自有项</summary>
    private List<ShellMenu.OwnItem> BuildBlankShellItems()
    {
        var list = new List<ShellMenu.OwnItem>();
        var targets = _selected.ToList();
        var viewGroup = TargetGroupForCurrentView();
        var custom = !string.IsNullOrWhiteSpace(viewGroup) &&
                     !string.Equals(viewGroup, AppGrouper.Ungrouped, StringComparison.OrdinalIgnoreCase);

        // 站在某个自定义分组的视图里 = 管这个分组（跟右键那个分组胶囊一样）
        if (custom)
        {
            var g = viewGroup;
            list.Add(new ShellMenu.OwnItem { Text = "左移一位", Click = () => NudgeGroup(g, -1) });
            list.Add(new ShellMenu.OwnItem { Text = "右移一位", Click = () => NudgeGroup(g, +1) });
            list.Add(new ShellMenu.OwnItem { Text = "重命名分组", Click = () => RenameGroup(g) });
            list.Add(new ShellMenu.OwnItem { Text = "删除分组", Click = () => DeleteGroup(g) });
        }

        list.Add(new ShellMenu.OwnItem
        {
            Text = "新建",
            Children = new List<ShellMenu.OwnItem>
            {
                new ShellMenu.OwnItem { Text = "框栏", Click = () => CreateEmptyFolder() },
                new ShellMenu.OwnItem { Text = "文件夹", Click = () => CreateOnDesktop(true) },
                new ShellMenu.OwnItem { Text = "文本文档", Click = () => CreateOnDesktop(false) }
            }
        });

        if (targets.Count >= 2)
        {
            var take = targets.ToList();
            var group = custom ? viewGroup : (_groupOf.TryGetValue(take[0], out var gg) ? gg : null);
            list.Add(new ShellMenu.OwnItem
            {
                Text = "建立框栏",
                Click = () => CreateFolderFromSelection(take, group)
            });
        }

        list.Add(new ShellMenu.OwnItem
        {
            Text = "取消选择",
            Enabled = targets.Count > 0,
            Click = () => ClearSelection()
        });
        list.Add(new ShellMenu.OwnItem { Text = "重新识别应用", Click = () => { _onRefresh?.Invoke(); ClosePanel(); } });
        list.Add(new ShellMenu.OwnItem { Text = "设置", Click = () => _onSettings?.Invoke() });

        return list;
    }

    /// <summary>空白处右键菜单：新建文件夹（空框）/ 取消选择 / 刷新 / 设置</summary>
    private ContextMenu BuildBlankMenu()
    {
        var menu = new ContextMenu();
        var targets = _selected.ToList();
        var viewGroup = TargetGroupForCurrentView();      // 「全部」「系统工具」为空，自定义分组才有值

        // 站在某个分组的视图里右键空白处 = 管这个分组：跟右键那个分组胶囊一模一样
        // （「未分组」不算真分组，跟胶囊一样不给这些）
        if (!string.IsNullOrWhiteSpace(viewGroup) &&
            !string.Equals(viewGroup, AppGrouper.Ungrouped, StringComparison.OrdinalIgnoreCase))
        {
            var miLeft = new MenuItem { Header = "左移一位" };
            miLeft.Click += (_, _) => NudgeGroup(viewGroup, -1);
            var miRight = new MenuItem { Header = "右移一位" };
            miRight.Click += (_, _) => NudgeGroup(viewGroup, +1);
            var miRename = new MenuItem { Header = "重命名分组" };
            miRename.Click += (_, _) => RenameGroup(viewGroup);
            var miDelete = new MenuItem { Header = "删除分组" };
            miDelete.Click += (_, _) => DeleteGroup(viewGroup);

            menu.Items.Add(miLeft);
            menu.Items.Add(miRight);
            menu.Items.Add(miRename);
            menu.Items.Add(Sep());
            menu.Items.Add(miDelete);
            menu.Items.Add(Sep());
        }

        // 真在桌面上建东西：建完直接落在当前分组，「全部」里自然也能看到，不再弹分组询问
        var miNew = new MenuItem { Header = "新建" };
        var miNewFolder = new MenuItem { Header = "文件夹" };
        miNewFolder.Click += (_, _) => CreateOnDesktop(true);
        var miNewText = new MenuItem { Header = "文本文档" };
        miNewText.Click += (_, _) => CreateOnDesktop(false);
        miNew.Items.Add(miNewFolder);
        miNew.Items.Add(miNewText);
        miNew.Items.Add(Sep());
        var miNewBox = new MenuItem { Header = "框栏" };
        miNewBox.Click += (_, _) => CreateEmptyFolder();
        miNew.Items.Add(miNewBox);

        var miFolder = new MenuItem
        {
            Header = "建立框栏"
        };
        miFolder.Click += (_, _) =>
        {
            if (targets.Count >= 2)
            {
                string group = null;
                var viewGroup2 = TargetGroupForCurrentView();
                if (!string.IsNullOrWhiteSpace(viewGroup2)) group = viewGroup2;
                else if (_groupOf.TryGetValue(targets[0], out var g)) group = g;
                CreateFolderFromSelection(targets, group);
            }
            else
            {
                CreateEmptyFolder();
            }
        };

        var miClear = new MenuItem { Header = "取消选择", IsEnabled = targets.Count > 0 };
        miClear.Click += (_, _) => ClearSelection();

        var miRefresh = new MenuItem { Header = "重新识别应用" };
        miRefresh.Click += (_, _) => { _onRefresh?.Invoke(); ClosePanel(); };

        var miSettings = new MenuItem { Header = "设置" };
        miSettings.Click += (_, _) => { _onSettings?.Invoke(); };

        menu.Items.Add(miNew);
        menu.Items.Add(miFolder);
        menu.Items.Add(miClear);
        menu.Items.Add(Sep());
        menu.Items.Add(miRefresh);
        menu.Items.Add(miSettings);

        // 留个入口进 Windows 原装的桌面菜单（查看/排序/刷新/新建/显示设置/个性化）
        var miSys = new MenuItem { Header = "系统桌面菜单" };
        miSys.Click += (_, _) => ShowNativeDesktopMenu();
        menu.Items.Add(Sep());
        menu.Items.Add(miSys);

        GuardMenu(menu);
        return menu;
    }

    /// <summary>把右键转发给系统桌面视图，弹出 Windows 原装的桌面背景菜单</summary>
    private void ShowNativeDesktopMenu()
    {
        try
        {
            var progman = Native.FindWindow("Progman", null);
            var defView = progman == IntPtr.Zero
                ? IntPtr.Zero
                : Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);

            if (defView == IntPtr.Zero)
            {
                GlassDialog.Info(this, "系统桌面菜单", "没找到系统桌面视图，可能被其他桌面软件接管。");
                return;
            }

            if (!Native.GetCursorPos(out var pt)) return;
            var lp = (IntPtr)((pt.Y << 16) | (pt.X & 0xFFFF));
            Native.PostMessage(defView, Native.WM_CONTEXTMENU, defView, lp);
            ConfigStore.Log($"系统桌面菜单：已转发 WM_CONTEXTMENU @{pt.X},{pt.Y}");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("系统桌面菜单失败 " + ex.Message);
        }
    }

    /// <summary>
    /// 右键「新建」：真的在桌面上建一个空文件夹 / 空文本文档，
    /// 建完直接归到当前分组（在「全部」里也照样能看到），所以不再弹「放进哪个分组」。
    /// </summary>
    private void CreateOnDesktop(bool asFolder)
    {
        try
        {
            var dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!Directory.Exists(dir)) { ToastNote("找不到桌面目录"); return; }

            var baseName = asFolder ? "新建文件夹" : "新建文本文档";
            var ext = asFolder ? "" : ".txt";
            var path = Path.Combine(dir, baseName + ext);
            for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
                path = Path.Combine(dir, $"{baseName} ({i}){ext}");

            if (asFolder) Directory.CreateDirectory(path);
            else File.WriteAllText(path, "", new System.Text.UTF8Encoding(false));

            var entry = AppScanner.FromFile(path);
            if (entry == null) { ToastNote("已经建好，但这种类型面板不收"); return; }
            entry.SourcePath = path;
            if (!_cfg.Apps.Any(a => string.Equals(a.Identity, entry.Identity, StringComparison.OrdinalIgnoreCase)))
                _cfg.Apps.Add(entry);

            var group = TargetGroupForCurrentView();
            if (!string.IsNullOrWhiteSpace(group))
            {
                AppGrouper.EnsureGroup(_cfg, group);
                AppGrouper.SetGroup(_cfg, entry, group);
            }

            ConfigStore.Save(_cfg);
            ConfigStore.Log($"桌面新建：{path} → {entry.Name}（分组：{(string.IsNullOrWhiteSpace(group) ? "自动判定" : group)}）");
            _onDockChanged?.Invoke();
            SplitApps();
            ApplyFilter();
            SelectOnly(entry);
        }
        catch (Exception ex)
        {
            ConfigStore.Log("桌面新建失败：" + ex.Message);
            _dialogOpen = true;
            GlassDialog.Info(this, "新建失败", ex.Message);
            _dialogOpen = false;
        }
    }

    /// <summary>空白处右键「新建文件夹」：建一个 1×1 的空框，等着往里拖图标（不会被"成员不足两个"自动解散）</summary>
    private void CreateEmptyFolder(string forcedGroup = null)
    {
        var group = string.IsNullOrWhiteSpace(forcedGroup) ? TargetGroupForCurrentView() : forcedGroup.Trim();
        var jumped = false;
        if (string.IsNullOrWhiteSpace(group))
        {
            // 「全部」「系统工具」里没有分组归属：落到「未分组」，并切过去，不然新框在「全部」里看不到
            group = AppGrouper.Ungrouped;
            jumped = true;
        }
        else
        {
            AppGrouper.EnsureGroup(_cfg, group);
        }

        var folder = PanelFolders.Create(_cfg, new List<AppEntry>(), group, NextFolderName(group), 1, true);
        ConfigStore.Save(_cfg);
        ConfigStore.Log($"新建空文件夹：{folder.Name}（0 个，1 列）→ {folder.Group}");

        _selected.Clear();
        if (jumped)
        {
            _category = "g:" + group;
            BuildChips();
        }
        SplitApps();
        ApplyFilter();
    }

    /// <summary>同一个分组里已经有「框栏」时，新的就叫「框栏 2 / 3 …」，别一堆同名框分不清</summary>
    private string NextFolderName(string group)
    {
        var used = (_cfg.Folders ?? new List<AppFolder>())
            .Where(f => string.Equals(f.Group, group, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Name ?? "")
            .ToList();

        if (!used.Any(n => string.Equals(n, "框栏", StringComparison.Ordinal))) return "框栏";
        for (var i = 2; i < 999; i++)
        {
            var candidate = "框栏 " + i;
            if (!used.Any(n => string.Equals(n, candidate, StringComparison.Ordinal))) return candidate;
        }
        return "框栏";
    }

    /// <summary>批量操作菜单：建立框栏 / 移入分组 / 删除图标（作用于当前框选集合）</summary>
    private ContextMenu BuildSelectionMenu()
    {
        var targets = _selected.ToList();
        var menu = new ContextMenu();

        // 框栏是"分组里的一块"，所以先定归属：正在某个分组视图里就用它，
        // 在「全部」里框选则按第一个选中图标当前所在的分组算
        var group = TargetGroupForCurrentView()
                    ?? (targets.Count > 0 && _groupOf.TryGetValue(targets[0], out var g) ? g : null);
        var hasGroup = !string.IsNullOrWhiteSpace(group);

        var miFolder = new MenuItem
        {
            Header = "建立框栏",
            IsEnabled = targets.Count >= 2
        };
        miFolder.Click += (_, _) => CreateFolderFromSelection(targets, hasGroup ? group : null);

        var miGroup = new MenuItem { Header = "移入分组" };
        miGroup.Items.Add(BuildGroupSubmenu(targets));

        var miDelete = new MenuItem { Header = "删除图标" };
        miDelete.Click += (_, _) => DeleteApps(targets);

        var miClear = new MenuItem { Header = "取消选择" };
        miClear.Click += (_, _) => ClearSelection();

        menu.Items.Add(miFolder);
        menu.Items.Add(Sep());
        menu.Items.Add(miGroup);
        menu.Items.Add(Sep());
        menu.Items.Add(miDelete);
        menu.Items.Add(miClear);

        menu.Closed += (_, _) => _menuOpen = false;
        return menu;
    }

    /// <summary>「移入分组」子菜单：现有分组 + 新建分组 + 恢复自动判定</summary>
    private MenuItem BuildGroupSubmenu(List<AppEntry> targets)
    {
        var root = new MenuItem { Header = "选择目标分组" };
        var groups = PanelEdit.EditableGroups(_cfg);   // 与底栏右键共用同一份分组名单

        foreach (var g in groups)
        {
            var name = g;
            var mi = new MenuItem { Header = name };
            mi.Click += (_, _) => AssignGroup(targets, name);
            root.Items.Add(mi);
        }

        if (root.Items.Count > 0) root.Items.Add(Sep());

        var miNew = new MenuItem { Header = "新建分组" };
        miNew.Click += (_, _) => CreateGroupFor(targets);
        root.Items.Add(miNew);

        var miAuto = new MenuItem { Header = "恢复自动判定" };
        miAuto.Click += (_, _) => AssignGroup(targets, null);
        root.Items.Add(miAuto);

        return root;
    }

    private void AssignGroup(List<AppEntry> targets, string group)
    {
        PanelEdit.AssignGroup(_cfg, targets, group);
        SplitApps();
        ApplyFilter();
        ApplySelectionVisuals();
    }

    private void DeleteApps(List<AppEntry> targets)
    {
        if (targets.Count == 0) return;
        _dialogOpen = true;
        var answer = GlassDialog.Confirm(this,
            targets.Count == 1 ? "删除这个图标？" : $"删除 {targets.Count} 个图标？",
            "只删面板记录，不卸载程序。「重新识别应用」可找回。",
            "删除", "取消");
        _dialogOpen = false;
        if (!answer) return;

        PanelEdit.RemoveApps(_cfg, targets);   // 与底栏右键共用：删记录、清顺序表、清手工归类

        _selected.Clear();
        _onDockChanged();
        Reload();
    }

    private static string IconKey(AppEntry app)
    {
        if (!string.IsNullOrEmpty(app.Aumid)) return "shell:AppsFolder\\" + app.Aumid;
        return app.Path;
    }

    private static string FirstLetter(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var t = name.Trim();
        return char.IsLowSurrogate(t[0]) ? t[..2] : t[..1].ToUpperInvariant();
    }

    private static Color LetterColor(string name)
    {
        var palette = new[]
        {
            Color.FromArgb(255, 59, 130, 246), Color.FromArgb(255, 16, 185, 129),
            Color.FromArgb(255, 245, 158, 11), Color.FromArgb(255, 168, 85, 247),
            Color.FromArgb(255, 236, 72, 153), Color.FromArgb(255, 20, 184, 166),
            Color.FromArgb(255, 99, 102, 241), Color.FromArgb(255, 239, 68, 68)
        };
        var h = 0;
        foreach (var c in name ?? "") h = (h * 131 + c) & 0x7fffffff;
        return palette[h % palette.Length];
    }

    // ---------------- 玻璃底 ----------------

    private void RefreshGlass()
    {
        // 实时透明：面板背景不再截静态快照。旧版把桌面/壁纸冻成位图，换壁纸或全屏应用盖上来后，
        // 面板后面还留着那张旧图，就是"残留的背景"。现在只保留一层随透明度滑杆变化的实时遮罩。
        GlassImage.Background = null;
        ApplyTint();
        // 显形交给 RevealPanel：这里只保证"显形之后"透明度不会又被打回 0
        if (_revealed && Opacity < 1) Opacity = 1;
    }

    /// <summary>设置窗拖动透明度滑杆时即时换遮罩（不重截背景，避免每拖一格都截屏）</summary>
    public void ApplyTintFromConfig() => ApplyTint();

    private void ApplyTint()    {
        var p = Math.Clamp(_cfg.Panel.OpacityPercent, 10, 90);
        // 百分比越大越透：10% → 很实的暗玻璃；90% → 几乎只剩模糊/桌面
        var solid = 1 - p / 100.0;

        // Glass 自己不能再压一层不透明的 #E612161B：那样滑杆拖到哪观感都一样，等于滑杆没用
        Glass.Background = Brushes.Transparent;

        Shade.Background = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Clamp(40 + 150 * solid, 26, 190), 8, 11, 15));

        ApplyGlassImageOpacity(solid);
        Glass.BorderBrush = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255));
    }

    /// <summary>实时透明模式：没有快照底图，底图层保持清空、不参与渲染</summary>
    private void ApplyGlassImageOpacity(double solid)
    {
        GlassImage.Background = null;
        GlassImage.Opacity = 0;
    }

    /// <summary>壁纸刷新通知：实时透明模式下没有底图可换，留空保持接口兼容</summary>
    public void ReloadBackdrop(ScreenBackdrop bd) { }

    /// <summary>给外部（脚本/测试）切换分类用</summary>
    public void SelectCategory(string category)
    {
        _category = string.Equals(category, CatSystem, StringComparison.OrdinalIgnoreCase) ? CatSystem : CatAll;
        BuildChips();
        ApplyFilter();
    }

    private void GuardMenu(ContextMenu m)
    {
        m.Opened += (_, _) => _menuOpen = true;
        m.Closed += (_, _) => _menuOpen = false;
    }

    /// <summary>菜单分隔线：显式套主题样式，别再落回系统灰白默认线</summary>
    private static Separator Sep() => new Separator
    {
        Style = (Style)Application.Current.Resources["MenuSeparator"]
    };

    private void ClosePanel(string why = "未知")
    {
        if (_closing) return;

        _closing = true;
        ConfigStore.Log("面板关闭：" + why);
        Close();
    }

    // ---------------- 事件 ----------------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { ClosePanel(); e.Handled = true; return; }

        // 只有不是输入框在收键盘时，才把快捷键让给列表
        if (e.OriginalSource is TextBox) return;

        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        // ---- Windows 桌面那套快捷键（选中图标之后才生效）----
        if (ctrl && e.Key == Key.A)
        {
            _selected.Clear();
            foreach (var kv in _tileView)
                if (kv.Value.IsVisible) _selected.Add(kv.Key);
            _focusEntry = _selected.FirstOrDefault();
            _anchor = _focusEntry;
            ApplySelectionVisuals();
            ToastNote($"已选中 {_selected.Count} 个");
            e.Handled = true;
            return;
        }
        if (ctrl && (e.Key == Key.C || e.Key == Key.X))
        {
            CopySelectionToClipboard(e.Key == Key.X);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.V)
        {
            PasteFromClipboard();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F2) { RenameSelected(); e.Handled = true; return; }
        if (e.Key == Key.Delete) { DeleteSelectedToRecycleBin(); e.Handled = true; return; }
        if (e.Key == Key.Enter) { LaunchSelected(); e.Handled = true; return; }

        if (_selected.Count > 0 &&
            (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down) &&
            MoveSelectionByKey(e.Key))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.PageDown)
        {
            Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + Math.Max(120, Scroller.ViewportHeight * 0.9));
            e.Handled = true;
        }
        else if (e.Key == Key.PageUp)
        {
            Scroller.ScrollToVerticalOffset(Math.Max(0, Scroller.VerticalOffset - Math.Max(120, Scroller.ViewportHeight * 0.9)));
            e.Handled = true;
        }
    }

    // ---------------- 选中 / 快捷键 ----------------

    /// <summary>单击磁贴：默认单选，Ctrl 增减，Shift 连选</summary>
    private void SelectTile(AppEntry app)
    {
        if (app == null) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        ClearBlockSelection();

        if (shift && _anchor != null && !ReferenceEquals(_anchor, app))
        {
            SelectRange(_anchor, app);
        }
        else if (ctrl)
        {
            if (!_selected.Remove(app)) _selected.Add(app);
            _anchor = app;
        }
        else
        {
            _selected.Clear();
            _selected.Add(app);
            _anchor = app;
        }

        _focusEntry = app;
        _selCols = 0;                 // 单选没有形状，之后建文件夹按默认列数
        ApplySelectionVisuals();
        FocusForKeys();
    }

    /// <summary>只选中一个（方向键、程序化选择用）</summary>
    private void SelectOnly(AppEntry app)
    {
        if (app == null) return;
        _selected.Clear();
        _selected.Add(app);
        _anchor = app;
        _focusEntry = app;
        _selCols = 0;
        ApplySelectionVisuals();
        FocusForKeys();
    }

    /// <summary>Shift 连选：按屏幕上的顺序把锚点到目标之间整段选上</summary>
    private void SelectRange(AppEntry from, AppEntry to)
    {
        var order = VisibleOrder();
        var i = order.IndexOf(from);
        var j = order.IndexOf(to);
        if (i < 0 || j < 0) { _selected.Clear(); _selected.Add(to); return; }

        _selected.Clear();
        for (var k = Math.Min(i, j); k <= Math.Max(i, j); k++) _selected.Add(order[k]);
        _selCols = 0;
    }

    /// <summary>按屏幕位置排出可见图标的先后（先上后下、先左后右）</summary>
    private List<AppEntry> VisibleOrder()
    {
        var list = new List<(AppEntry app, double x, double y)>();
        foreach (var kv in _tileView)
        {
            var t = kv.Value;
            if (!t.IsVisible || t.ActualWidth <= 0) continue;
            try
            {
                var p = t.TransformToAncestor(this).Transform(new Point(0, 0));
                list.Add((kv.Key, p.X, p.Y));
            }
            catch { }
        }
        return list
            .OrderBy(a => Math.Round(a.y / Math.Max(1, _tileH)))
            .ThenBy(a => a.x)
            .Select(a => a.app)
            .ToList();
    }

    /// <summary>方向键换选中：按几何位置找那个方向上最近的邻居</summary>
    private bool MoveSelectionByKey(Key key)
    {
        var order = VisibleOrder();
        if (order.Count == 0) return false;

        var cur = _focusEntry != null && _tileView.ContainsKey(_focusEntry) ? _focusEntry : null;
        if (cur == null)
        {
            SelectOnly(order[0]);
            return true;
        }

        var from = TileCenter(cur);
        AppEntry best = null;
        var bestScore = double.MaxValue;

        foreach (var cand in order)
        {
            if (ReferenceEquals(cand, cur)) continue;
            var to = TileCenter(cand);
            var dx = to.X - from.X;
            var dy = to.Y - from.Y;

            var ok = key switch
            {
                Key.Left => dx < -1,
                Key.Right => dx > 1,
                Key.Up => dy < -1,
                Key.Down => dy > 1,
                _ => false
            };
            if (!ok) continue;

            var horizontal = key == Key.Left || key == Key.Right;
            var main = horizontal ? Math.Abs(dx) : Math.Abs(dy);
            var side = horizontal ? Math.Abs(dy) : Math.Abs(dx);
            var score = main + side * 1.6;     // 斜着的邻居加罚，优先同一行/同一列
            if (score < bestScore) { bestScore = score; best = cand; }
        }

        if (best == null) return false;
        SelectOnly(best);
        try { _tileView[best].BringIntoView(); } catch { }
        return true;
    }

    private Point TileCenter(AppEntry app)
    {
        try
        {
            var t = _tileView[app];
            return t.TransformToAncestor(this).Transform(new Point(t.ActualWidth / 2, t.ActualHeight / 2));
        }
        catch { return new Point(0, 0); }
    }

    private void ClearBlockSelection()
    {
        if (_selBlock == null) return;
        _selBlock.BorderBrush = BlockIdleBorder;
        _selBlock = null;
    }

    /// <summary>选完图标就把键盘焦点从搜索框拿回来，F2/Delete 才不会打进搜索框</summary>
    private void FocusForKeys()
    {
        try
        {
            if (SearchBox != null && SearchBox.IsKeyboardFocusWithin) Keyboard.Focus(this);
        }
        catch { }
    }

    private void LaunchFromPanel(AppEntry app)
    {
        if (app == null) return;
        if (Launcher.Launch(app)) ClosePanel();
    }

    private void LaunchSelected()
    {
        var targets = _selected.Count > 0 ? _selected.ToList() : new List<AppEntry>();
        if (targets.Count == 0 && _focusEntry != null) targets.Add(_focusEntry);
        if (targets.Count == 0) return;

        foreach (var a in targets) Launcher.Launch(a);
        if (targets.Count == 1) ClosePanel();
    }

    /// <summary>F2：改磁盘上的真实名字（快捷方式/文件/文件夹都行，UWP 那种没有文件的跳过）</summary>
    private void RenameSelected()
    {
        if (_selected.Count == 0 && _focusEntry == null) return;
        if (_selected.Count > 1) { ToastNote("一次只能改一个名字"); return; }

        var app = _selected.FirstOrDefault() ?? _focusEntry;
        if (app == null) return;

        var path = app.Path;
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            ToastNote("没有对应文件，改不了名");
            return;
        }

        var isDir = Directory.Exists(path);
        var fileName = Path.GetFileName(path);
        // 目录没有主名/后缀之分，整名选中；文件只选中主名，后缀留在选区外——想改后缀就自己把光标挪进去改
        var stemLen = isDir ? fileName.Length : Path.GetFileNameWithoutExtension(path).Length;
        var input = TextPrompt.Ask(this, "重命名", "主名和后缀都能改", fileName, stemLen);
        if (input == null) return;
        input = input.Trim();
        if (input.Length == 0) return;

        if (input.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || input.EndsWith(".") || input.EndsWith(" "))
        {
            ToastNote("名字里有不能用的字符");
            return;
        }

        if (string.Equals(input, fileName, StringComparison.OrdinalIgnoreCase))
        {
            ToastNote("名字没变");
            return;
        }

        // 用户输入什么就用什么：带后缀就是改后缀，不带后缀就是把后缀去掉
        var wanted = input;

        if (!ShellOps.Rename(path, wanted, out var err))
        {
            _dialogOpen = true;
            GlassDialog.Info(this, "改名失败", err ?? "未知原因");
            _dialogOpen = false;
            return;
        }

        var newPath = Path.Combine(Path.GetDirectoryName(path) ?? "", wanted);
        var oldId = app.Identity;
        app.Path = newPath;
        if (string.Equals(app.LaunchTarget, path, StringComparison.OrdinalIgnoreCase)) app.LaunchTarget = newPath;
        if (string.IsNullOrEmpty(app.Aumid))
            app.Name = isDir ? wanted : Path.GetFileNameWithoutExtension(wanted);

        // 手工顺序 / 文件夹成员 / 分组覆盖都是按 Identity 存的，跟着换掉
        var newId = app.Identity;
        ReplaceIdentity(oldId, newId);

        ConfigStore.Save(_cfg);
        ConfigStore.Log($"重命名：{oldId} → {newId}");
        _onDockChanged?.Invoke();
        SplitApps();
        ApplyFilter();
        SelectOnly(_cfg.Apps.FirstOrDefault(a => string.Equals(a.Identity, newId, StringComparison.OrdinalIgnoreCase)));
        ToastNote("已改名");
    }

    /// <summary>Identity 变了（改名/改路径）之后，把引用它的地方一起换掉</summary>
    private void ReplaceIdentity(string oldId, string newId)
    {
        if (string.IsNullOrEmpty(oldId) || string.IsNullOrEmpty(newId) ||
            string.Equals(oldId, newId, StringComparison.OrdinalIgnoreCase)) return;

        void Swap(List<string> list)
        {
            if (list == null) return;
            for (var i = 0; i < list.Count; i++)
                if (string.Equals(list[i], oldId, StringComparison.OrdinalIgnoreCase)) list[i] = newId;
        }

        Swap(_cfg.PanelOrder);
        Swap(_cfg.DockOrder);
        foreach (var f in _cfg.Folders ?? new List<AppFolder>()) Swap(f.Members);

        if (_cfg.GroupOverrides != null && _cfg.GroupOverrides.TryGetValue(oldId, out var g))
        {
            _cfg.GroupOverrides.Remove(oldId);
            _cfg.GroupOverrides[newId] = g;
        }
    }

    /// <summary>Delete：把选中的项目送进回收站（跟桌面一样，不做永久删除）</summary>
    private void DeleteSelectedToRecycleBin()
    {
        var targets = _selected.Where(a => !string.IsNullOrWhiteSpace(a.Path) &&
                                           (File.Exists(a.Path) || Directory.Exists(a.Path)))
                               .ToList();
        if (targets.Count == 0)
        {
            if (_selected.Count > 0) ToastNote("没有对应文件，删不了");
            return;
        }

        var ok = 0;
        var failed = new List<string>();
        foreach (var a in targets)
        {
            if (ShellOps.DeleteToRecycleBin(a.Path, out var err))
            {
                ok++;
                RemoveEntryFromConfig(a);
            }
            else
            {
                failed.Add($"{a.Name}：{err}");
            }
        }

        if (ok > 0)
        {
            ConfigStore.Save(_cfg);
            ConfigStore.Log($"移入回收站：{ok} 个" + (failed.Count > 0 ? $"，失败 {failed.Count}" : ""));
            _selected.Clear();
            _anchor = null;
            _focusEntry = null;
            _onDockChanged?.Invoke();
            SplitApps();
            ApplyFilter();
        }

        if (failed.Count > 0)
        {
            _dialogOpen = true;
            GlassDialog.Info(this, "没能全都删掉", string.Join("\n", failed.Take(6)));
            _dialogOpen = false;
        }
        else if (ok > 0)
        {
            ToastNote(ok == 1 ? "已移入回收站" : $"已移入回收站 {ok} 个");
        }
    }

    private void RemoveEntryFromConfig(AppEntry a)
    {
        var id = a.Identity;
        _cfg.Apps.RemoveAll(x => ReferenceEquals(x, a) ||
                                 string.Equals(x.Identity, id, StringComparison.OrdinalIgnoreCase));
        _cfg.DockOrder?.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        _cfg.PanelOrder?.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        foreach (var f in _cfg.Folders ?? new List<AppFolder>())
            f.Members?.RemoveAll(m => string.Equals(m, id, StringComparison.OrdinalIgnoreCase));
        if (_cfg.GroupOverrides != null) _cfg.GroupOverrides.Remove(id);
    }

    /// <summary>Ctrl+C / Ctrl+X：把选中的真实文件放进剪贴板，粘到资源管理器就是复制/移动</summary>
    private void CopySelectionToClipboard(bool cut)
    {
        var paths = _selected
            .Select(a => a?.Path)
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0) { ToastNote("选中的图标没有对应的文件"); return; }

        try
        {
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, paths);
            // Preferred DropEffect：1 = 复制，2 = 移动（Ctrl+X）
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 1)));
            Clipboard.SetDataObject(data, true);
            ToastNote(cut ? $"已剪切 {paths.Length} 个" : $"已复制 {paths.Length} 个");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("写剪贴板失败：" + ex.Message);
            ToastNote("剪贴板被别的程序占着，稍后再试");
        }
    }

    /// <summary>Ctrl+V：把剪贴板里的文件粘贴到桌面目录，并按当前视图归类</summary>
    private void PasteFromClipboard()
    {
        if (!Clipboard.ContainsFileDropList()) { ToastNote("剪贴板里没有文件"); return; }

        var pasted = ShellOps.PasteFiles(ShellOps.DesktopDir);
        if (pasted.Count == 0) { ToastNote("粘贴失败"); return; }

        ImportFiles(pasted.ToArray(), TargetGroupForCurrentView());
        ToastNote($"已粘贴 {pasted.Count} 个");
    }

    private void ToastNote(string text)
    {
        try
        {
            if (ToastText == null || Toast == null) return;
            ToastText.Text = text;
            Toast.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }
        catch { }
    }

    // ---------------- 自检（不动鼠标，只验证选中状态与画出来的样子） ----------------

    /// <summary>自检用：主界面当前选中的数量（含文件夹方块）</summary>
    internal int SelfTestSelectedCount => _selected.Count + (_selBlock != null ? 1 : 0);

    /// <summary>
    /// 连续改几档图标大小，量每档重排到底要多久（把分块补渲染也一起等完）。
    /// 用来复现/验证"拖图标大小卡顿"：改之前每档都要重新抓 98 个图标，单档几百毫秒到数秒。
    /// </summary>
    internal string SelfTestIconSizing()
    {
        var sb = new System.Text.StringBuilder();
        var sw = new System.Diagnostics.Stopwatch();
        var orig = _cfg.Panel.IconPx;
        try
        {
            foreach (var px in new[] { 32, 48, 64, 80, 96, 48 })
            {
                _cfg.Panel.IconPx = px;
                sw.Restart();
                ComputePageSize();
                RenderPage();
                var guard = 0;
                while (ItemsHost.Children.Count < _items.Count && guard++ < 400)
                    Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
                sw.Stop();
                sb.AppendLine($"图标 {px}px → 画出 {ItemsHost.Children.Count}/{_items.Count} 块 · {sw.ElapsedMilliseconds} ms");
            }
        }
        catch (Exception ex) { sb.AppendLine("自检异常：" + ex.Message); }

        _cfg.Panel.IconPx = orig;
        ConfigStore.Save(_cfg);
        ComputePageSize();
        RenderPage();
        return sb.ToString().TrimEnd();
    }

    /// <summary>程序化选中第一个可见图标，返回一行可读的状态</summary>
    internal string SelfTestSelectFirst()
    {
        try
        {
            var order = VisibleOrder();
            if (order.Count == 0) return "没有可见图标";

            SelectOnly(order[0]);
            var t = _tileView[order[0]];
            var bg = t.Background as SolidColorBrush;
            var bd = t.BorderBrush as SolidColorBrush;
            return $"可见 {order.Count} 个 · 选中「{order[0].Name}」· 选中数 {_selected.Count} · " +
                   $"底色 A={bg?.Color.A} 描边 A={bd?.Color.A} · 键盘目标 {_focusEntry?.Name}";
        }
        catch (Exception ex) { return "自检异常：" + ex.Message; }
    }

    /// <summary>程序化框选前 3 个图标，返回"原生批量菜单"里会出现的项（不动鼠标、不建文件夹）</summary>
    internal string SelfTestSelectionShellMenu()
    {
        try
        {
            var order = VisibleOrder();
            if (order.Count < 3) return "可见图标不足 3 个，无法自检批量菜单";

            _selected.Clear();
            for (var i = 0; i < 3; i++) _selected.Add(order[i]);
            ApplySelectionVisuals();

            var items = BuildSelectionShellItems();
            var sb = new System.Text.StringBuilder();
            sb.Append($"框选 {_selected.Count} 个 → 原生菜单末尾 {items.Count} 项：");
            foreach (var it in items)
            {
                var kids = it.Children == null ? "" : $"（{it.Children.Count} 项子菜单）";
                sb.Append($"「{it.Text}」{kids} ");
            }

            _selected.Clear();
            ApplySelectionVisuals();
            return sb.ToString().TrimEnd();
        }
        catch (Exception ex) { return "自检异常：" + ex.Message; }
    }

    /// <summary>在一个格子里找磁贴（磁贴可能被包在填充层里，不能只认直接子级）</summary>
    private FrameworkElement FindDescendantTile(DependencyObject node)
    {
        if (node == null) return null;
        if (node is FrameworkElement fe && _tileView.Values.Any(v => ReferenceEquals(v, fe))) return fe;
        var n = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < n; i++)
        {
            var hit = FindDescendantTile(VisualTreeHelper.GetChild(node, i));
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>
    /// 自检：选中框栏里最右下那个图标，并量它（选中高亮）离框边还有多少像素。
    /// 用来复现"右侧/下侧图标选中时高亮压在框线上"的问题，量化验证留了几像素间隙。
    /// </summary>
    internal string SelfTestFrameCorner()
    {
        try
        {
            // 框栏是挂在某个分组下的，默认视图（全部）里不一定有；先切到有框栏的分组
            if (_folderBlocks.Count == 0 && _cfg.Folders != null)
            {
                foreach (var g in _cfg.Folders.Select(f => f.Group).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct())
                {
                    _category = "g:" + g;
                    BuildChips();
                    ApplyFilter();
                    var guard = 0;
                    while (_folderBlocks.Count == 0 && guard++ < 200)
                        Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
                    if (_folderBlocks.Count > 0) break;
                }
            }

            if (_folderBlocks.Count == 0) return "没有框栏可测";

            // 框刚建好时还没量过尺寸（ActualWidth 为 0），这里把布局推完再量
            for (var i = 0; i < 40; i++)
            {
                UpdateLayout();
                if (_folderBlocks.All(b => b.ActualWidth > 0)) break;
                Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Render);
            }

            FrameworkElement best = null;
            var worstGapRight = double.MaxValue;
            var worstGapBottom = double.MaxValue;
            var worstOverflow = double.MinValue;
            var info = "";
            foreach (var fe in _folderBlocks)
            {
                if (fe is not Border block || block.Child is not Grid grid) continue;

                // 框内内容区（去掉左右/上下各 2px 的边框+内衬）能装多宽多高
                var inset = block.BorderThickness.Left + block.Padding.Left;
                var contentW = block.ActualWidth - inset * 2;
                var contentH = block.ActualHeight - inset * 2;
                var cw = grid.ColumnDefinitions.Count > 0 ? grid.ColumnDefinitions[0].ActualWidth : 0.0;
                var rh = grid.RowDefinitions.Count > 0 ? grid.RowDefinitions[0].ActualHeight : 0.0;
                var first = grid.Children.OfType<FrameworkElement>().FirstOrDefault();
                var tw = first != null ? first.ActualWidth : 0.0;
                var overflow = Math.Round(Math.Max(grid.ActualWidth - contentW, grid.ActualHeight - contentH), 1);
                if (overflow > worstOverflow)
                {
                    worstOverflow = overflow;
                    info = $"溢出 {overflow}px（框 {Math.Round(block.ActualWidth, 1)} · 设 {Math.Round(block.Width, 1)} · 格网 {Math.Round(grid.ActualWidth, 1)}x{Math.Round(grid.ActualHeight, 1)} · 列 {grid.ColumnDefinitions.Count} 行 {grid.RowDefinitions.Count} · 格 {Math.Round(cw, 1)}x{Math.Round(rh, 1)} · 磁贴宽 {Math.Round(tw, 1)} · 全局格 {Math.Round((double)_tileW, 1)}x{Math.Round((double)_tileH, 1)}）";
                }

                foreach (var child in grid.Children)
                {
                    if (child is not FrameworkElement cell) continue;
                    var tile = FindDescendantTile(cell);
                    if (tile == null) continue;
                    var p = tile.TransformToAncestor(block).Transform(new Point(0, 0));
                    var gapR = Math.Round(block.ActualWidth - (p.X + tile.ActualWidth), 1);
                    var gapB = Math.Round(block.ActualHeight - (p.Y + tile.ActualHeight), 1);
                    if (gapR < worstGapRight) { worstGapRight = gapR; best = tile; }
                    if (gapB < worstGapBottom) worstGapBottom = gapB;
                }
            }

            if (best == null) return "框栏里没有图标";
            var app = _tileView.Where(k => ReferenceEquals(k.Value, best)).Select(k => k.Key).FirstOrDefault();
            if (app != null) SelectTile(app);
            return $"框 {_folderBlocks.Count} 个 · {info} · 最贴右边距 {worstGapRight}px · 最贴下边距 {worstGapBottom}px（边距 ≥3px 且无溢出才算不压框线）";
        }
        catch (Exception ex) { return "自检异常：" + ex.Message; }
    }

    /// <summary>把窗口自己渲染成 PNG（不需要截屏，也不会动鼠标）</summary>
    internal void SelfTestSnapshot(string path)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var w = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
            var h = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
            var rtb = new RenderTargetBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            rtb.Render(this);

            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
        }
        catch (Exception ex) { ConfigStore.Log("自检截图失败：" + ex.Message); }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        ApplyFilter();
    }

    private void OnChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string key) return;
        if (string.Equals(_category, key, StringComparison.OrdinalIgnoreCase)) return;

        _category = key;
        BuildChips();
        ApplyFilter();
    }


    private void OnIconSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IconSizeText == null) return;
        if (!_init) _cfg.Panel.IconPx = (int)e.NewValue;
        IconSizeText.Text = $"{_cfg.Panel.IconPx} px";
        if (!_ready || _init) return;

        // 不在这里直接重排：滑块每动一格都会进来一次，先只做整块缩放预览（不碰布局），
        // 停下来 260ms 后再按真实尺寸重排一次
        var basePx = Math.Max(1, _iconBasePx);
        var ratio = Math.Clamp((double)UiIconPx / basePx, 0.3, 3.0);
        _sizePreview.ScaleX = ratio;
        _sizePreview.ScaleY = ratio;

        _iconSizeTimer.Stop();
        _iconSizeTimer.Start();
    }

    /// <summary>节流后真正生效：存一次配置 → 重算格子 → 重铺图标</summary>
    private void ApplyIconSize()
    {
        if (!_ready) return;
        _sizePreview.ScaleX = 1;
        _sizePreview.ScaleY = 1;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        ConfigStore.Save(_cfg);
        ComputePageSize();
        RenderPage();
        ConfigStore.Log($"图标大小生效：{_cfg.Panel.IconPx}px · 重排 {_items.Count} 项 · 派发 {sw.ElapsedMilliseconds}ms");
    }

    private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityText == null || Shade == null) return;
        if (!_init) _cfg.Panel.OpacityPercent = (int)e.NewValue;
        OpacityText.Text = $"{_cfg.Panel.OpacityPercent}%";
        ApplyTint();
        if (!_ready || _init) return;
        ConfigStore.Save(_cfg);
    }

    /// <summary>顶栏「＋」新建：建立框栏（空框）、桌面文件夹/文本文档、新建分组</summary>
    private void OnNewClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();

        var miEmpty = new MenuItem { Header = "框栏" };
        miEmpty.Click += (_, _) => { menu.IsOpen = false; CreateEmptyFolder(); };
        var miDir = new MenuItem { Header = "文件夹" };
        miDir.Click += (_, _) => { menu.IsOpen = false; CreateOnDesktop(true); };
        var miText = new MenuItem { Header = "文本文档" };
        miText.Click += (_, _) => { menu.IsOpen = false; CreateOnDesktop(false); };
        var miGroup = new MenuItem { Header = "新建分组" };
        miGroup.Click += (_, _) => { menu.IsOpen = false; CreateNewGroup(); };

        menu.Items.Add(miEmpty);
        menu.Items.Add(Sep());
        menu.Items.Add(miDir);
        menu.Items.Add(miText);
        menu.Items.Add(Sep());
        menu.Items.Add(miGroup);

        if (sender is FrameworkElement fe)
        {
            menu.PlacementTarget = fe;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        }
        GuardMenu(menu);
        menu.IsOpen = true;
        ConfigStore.Log($"顶栏新建菜单：{menu.Items.Count} 项");
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var miRefresh = new MenuItem { Header = "重新识别应用" };
        miRefresh.Click += (_, _) => { _onRefresh?.Invoke(); ClosePanel(); };
        var miUpdate = new MenuItem { Header = "检查更新" };
        // 检查更新不关主界面：弹窗浮在上面，面板保持原样（用户要看着面板等结果）
        miUpdate.Click += (_, _) => { _onCheckUpdate?.Invoke(); };
        var miSettings = new MenuItem { Header = "设置" };
        // 设置窗独立浮在上面，不关主界面（用户要能同时看着面板调外观）
        miSettings.Click += (_, _) => { _onSettings?.Invoke(); };
        var miNewGroup = new MenuItem { Header = "新建分组" };
        miNewGroup.Click += (_, _) =>
        {
            menu.IsOpen = false;
            CreateNewGroup();
        };
        menu.Items.Add(miRefresh);
        menu.Items.Add(Sep());
        menu.Items.Add(miNewGroup);
        menu.Items.Add(Sep());
        menu.Items.Add(miUpdate);
        menu.Items.Add(miSettings);

        // 省略号菜单的内容整体居中（含分隔线宽度对齐）
        foreach (var item in menu.Items)
            if (item is MenuItem mi)
                mi.HorizontalContentAlignment = HorizontalAlignment.Center;

        GuardMenu(menu);
        menu.IsOpen = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => ClosePanel();
}
