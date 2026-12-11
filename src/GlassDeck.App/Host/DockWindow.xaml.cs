using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using GlassDeck.Core;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck.Host;

public partial class DockWindow : Window
{
    private sealed class IconSlot
    {
        public AppEntry App;
        public Grid Container;
        public ScaleTransform Scale;
        public double CenterX;
    }

    private readonly Settings _cfg;
    private readonly List<IconSlot> _slots = new();
    /// <summary>本次排布实际用的格子边长（配置值 × 分辨率系数，再按可用宽度收敛）</summary>
    private int _resolvedBox = 34;
    private DispatcherTimer _autoHideTimer;
    private DispatcherTimer _deskTimer;
    private bool _hidden;
    private bool _dropHandled;
    private bool _dragged;
    private Point _dragStart;
    /// <summary>菜单已经弹着：别再被空白处右键 / 拖窗处理器抢一次</summary>
    private bool _menuOpen;

    // Dock 选中态：单击只高亮，双击才启动（跟主界面一致）
    private AppEntry _selApp;
    private Border _selBox;
    /// <summary>非应用按钮（回收站）的选中框，跟 _selBox 互斥</summary>
    private Border _selChrome;
    /// <summary>回收站按钮本体，自检时要拿它的底板</summary>
    private Border _recycleButton;

    public event Action LauncherRequested;
    public event Action SettingsRequested;
    /// <summary>底栏改了配置（取消固定 / 换分组 / 删图标）：让主界面跟着刷新</summary>
    public event Action ConfigChanged;

    public DockWindow(Settings cfg)
    {
        _cfg = cfg;
        InitializeComponent();

        var d = cfg.Dock;
        Topmost = false;      // 底栏也取消置顶：点别的程序时它一样被盖住
        ItemHost.Margin = new Thickness(d.Padding);
        Glass.CornerRadius = new CornerRadius(d.Radius);
        GlassImage.CornerRadius = new CornerRadius(d.Radius);
        Tint.CornerRadius = new CornerRadius(d.Radius);
        Gloss.CornerRadius = new CornerRadius(d.Radius);

        ApplyOpacity();
        BuildContent();
        ComputeSize();

        Loaded += OnLoaded;
        MouseLeftButtonDown += OnBlankMouseDown;   // 点空白 = 取消选中
        MouseLeftButtonDown += OnDragStart;
        MouseMove += OnWindowDragMove;
        MouseLeftButtonUp += OnWindowDragEnd;
        MouseRightButtonUp += OnBlankRightClick;
        ItemHost.MouseMove += OnContentMouseMove;
        ItemHost.MouseLeave += (_, _) => ResetMagnify();
        SetupDropTarget();
    }

    // ---------------- 拖拽排序 / 拖入固定 / 拖出取消 ----------------

    private void SetupDropTarget()
    {
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            if (DragBus.App == null) return;
            e.Effects = DragDropEffects.Move;
            ShowDropLine(e.GetPosition(this).X);
            e.Handled = true;
        };
        DragLeave += (_, _) => DropLine.Visibility = Visibility.Collapsed;
        Drop += (_, e) =>
        {
            _dropHandled = true;
            DropLine.Visibility = Visibility.Collapsed;
            var app = DragBus.App;
            if (app == null) return;

            // 从主界面拖进来的顺便固定上，然后统一按插入下标排
            app.Pinned = true;
            AppOrder.MoveInDock(_cfg, app.Identity, ComputeInsertIndex(e.GetPosition(this).X));
            TrimOverflowPinned();
            ConfigStore.Save(_cfg);
            RebuildLayout();
            e.Handled = true;
        };
    }

    /// <summary>Dock 宽度上限对应 MaxPinned，超出的最末一个取消固定，避免"拖进来却看不见"</summary>
    private void TrimOverflowPinned()
    {
        var pinned = AppOrder.PinnedOrdered(_cfg);
        for (var i = _cfg.Dock.MaxPinned; i < pinned.Count; i++)
            pinned[i].Pinned = false;
    }

    private int ComputeInsertIndex(double xInWindow)
    {
        var count = 0;
        foreach (var slot in _slots)
        {
            try
            {
                var pt = slot.Container.TranslatePoint(new Point(slot.Container.ActualWidth / 2, 0), this);
                if (pt.X < xInWindow) count++;
            }
            catch { /* 布局未就绪 */ }
        }
        return count;
    }

    private void ShowDropLine(double xInWindow)
    {
        if (_slots.Count == 0)
        {
            DropLine.Visibility = Visibility.Collapsed;
            return;
        }

        var idx = ComputeInsertIndex(xInWindow);
        double x;
        try
        {
            if (idx < _slots.Count)
            {
                x = _slots[idx].Container.TranslatePoint(new Point(0, 0), this).X - 3;
            }
            else
            {
                var last = _slots[^1].Container;
                x = last.TranslatePoint(new Point(last.ActualWidth, 0), this).X + 3;
            }
            var g = ItemHost.TranslatePoint(new Point(0, 0), this);
            DropLine.Margin = new Thickness(x - g.X, 0, 0, 0);
            DropLine.Height = Math.Max(24, _resolvedBox * 0.9);
            DropLine.Visibility = Visibility.Visible;
        }
        catch { DropLine.Visibility = Visibility.Collapsed; }
    }

    private void RebuildLayout()
    {
        BuildContent();
        ComputeSize();
        SnapToMonitor();
        RecomputeCenters();
        // 宽度变了就得重截一次玻璃，但拖拽过程中不能截（会闪），所以等手停下来再补
        ScheduleGlassRefresh();
    }

    private DispatcherTimer _glassTimer;

    private void ScheduleGlassRefresh()
    {
        _glassTimer ??= new DispatcherTimer(DispatcherPriority.Background);
        _glassTimer.Interval = TimeSpan.FromMilliseconds(320);
        _glassTimer.Tick += (_, _) =>
        {
            _glassTimer.Stop();
            try
            {
                // 底图是"整屏一次截好、只换 Viewbox"的做法，窗口变宽变窄只要重定取景框就行。
                // 之前这里直接 RefreshGlass()（清背景 + 藏窗口 18ms + 重截），拖图标出栏会闪一下。
                if (GlassImage.Background is ImageBrush)
                {
                    RetargetGlass();
                    ConfigStore.Log("Dock 玻璃：重取景（不重截）");
                }
                else
                {
                    ConfigStore.Log("Dock 玻璃：重截（无底图）");
                    RefreshGlass();     // 还没底图（首帧/全透明模式）时才真的截一次
                }
            }
            catch { }
        };
        _glassTimer.Stop();
        _glassTimer.Start();
    }

    /// <summary>设置里拖「底部栏背景透明度」时即时套用，不重建窗口</summary>
    public void ApplyTintNow() => ApplyOpacity();

    /// <summary>
    /// cfg.Dock.OpacityPercent 存的是"背景可见度"（0 = 全透明，100 = 现在的实心观感）。
    /// 只淡出 Glass/Tint/Gloss 这层背景，ItemHost 里的图标不参与，永远不透明。
    /// </summary>
    private void ApplyOpacity()
    {
        var vis = Math.Clamp(_cfg.Dock.OpacityPercent, 0, 100) / 100.0;
        Glass.Opacity = vis;
        Gloss.Opacity = vis;
        Tint.Opacity = 0.32 * vis;    // 暗层跟着一起淡，色调不会在低透明度时突然发白
        Glass.BorderBrush = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
        // 全透明时干脆把模糊底图卸掉：省一张位图，也避免残留旧快照透出重影
        if (vis <= 0.01) GlassImage.Background = null;
        ConfigStore.Log($"Dock 透明度：可见度 {vis:P0}（Glass.Opacity={Glass.Opacity:P0}，底色{(GlassImage.Background == null ? "已清空" : "保留")}）");
    }

    private void BuildContent()
    {
        ItemHost.Children.Clear();
        _slots.Clear();
        _selBox = null;
        _selApp = null;
        _selChrome = null;

        var d = _cfg.Dock;
        var box = ResolveBox();
        var pad = PaddingFor(box);
        ItemHost.Margin = new Thickness(pad);
        var radius = new CornerRadius(Math.Max(10, (int)Math.Round(box * 0.5)));
        Glass.CornerRadius = radius;
        Tint.CornerRadius = radius;
        Gloss.CornerRadius = radius;

        var pinned = AppOrder.PinnedOrdered(_cfg).Take(d.MaxPinned).ToList();

        if (d.ShowLauncher)
            ItemHost.Children.Add(MakeChromeButton(box, g => DrawLauncherGlyph(g, box), () => LauncherRequested?.Invoke()));

        // 回收站紧挨着主界面按钮：单击只选中（跟图标一致），双击才打开
        _recycleButton = MakeChromeButton(box, g => DrawRecycleGlyph(g, box),
            () => Launcher.OpenRecycleBin(), OpenRecycleMenu, "回收站", doubleClickToOpen: true);
        ItemHost.Children.Add(_recycleButton);

        if (d.ShowSeparator && pinned.Count > 0)
            ItemHost.Children.Add(MakeSeparator(box));

        foreach (var app in pinned)
            ItemHost.Children.Add(MakeAppSlot(app, box));

        if (d.ShowSettings)
        {
            if (pinned.Count > 0) ItemHost.Children.Add(MakeSeparator(box));
            ItemHost.Children.Add(MakeChromeButton(box, g => DrawGearGlyph(g, box), () => SettingsRequested?.Invoke()));
        }
    }

    private static int SpacingFor(int box) => Math.Max(4, (int)Math.Round(box * 0.22));

    /// <summary>图标只占格子的一部分：格子还是 box，图标本身按比例缩小，四周留出呼吸位</summary>
    private static int IconPxFor(int box) => Math.Max(18, (int)Math.Round(box * 0.84));

    private static int PaddingFor(int box) => Math.Max(6, (int)Math.Round(box * 0.26));

    /// <summary>
    /// 图标尺寸自适应：先取配置值，再按"不超过屏幕可用宽度 90%"等比缩，
    /// 这样把图标调多大都不会把 Dock 撑到屏幕外面。
    /// </summary>
    private int ResolveBox()
    {
        var screen = PickScreen();
        // 分辨率自适应：34 是 1080p 的基准，4K 屏按系数放大、1366 屏收小；再夹到 26～160
        var scale = UiMetrics.ScaleFor(screen);
        var size = UiMetrics.Px(_cfg.Dock.IconSize, scale, 26, 160);
        var avail = (screen != null ? screen.WorkingArea.Width : 1920) * 0.9;
        while (size > 26 && EstimateWidth(size) > avail) size--;
        _resolvedBox = size;
        return size;
    }

    private int EstimateWidth(int box)
    {
        var d = _cfg.Dock;
        var pinned = Math.Min(_cfg.Apps.Count(a => a.Pinned), d.MaxPinned);
        var items = pinned + (d.ShowLauncher ? 1 : 0) + (d.ShowSettings ? 1 : 0) + 1;   // +1 = 回收站
        var seps = ((d.ShowSeparator && pinned > 0) ? 1 : 0) +
                   ((d.ShowSettings && pinned > 0) ? 1 : 0);
        return items * (box + SpacingFor(box)) + seps * 13 + PaddingFor(box) * 2;
    }

    private Border MakeChromeButton(int size, Action<Grid> paint, Action onClick,
                                    Action onRightClick = null, string tip = null,
                                    bool doubleClickToOpen = false)
    {
        var glyph = new Grid { Width = size, Height = size };
        paint(glyph);

        // 选中底板：跟应用图标同一套观感（单击点亮它，双击才执行）
        var hl = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            IsHitTestVisible = false
        };

        var inner = new Grid();
        inner.Children.Add(hl);
        inner.Children.Add(glyph);

        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent,
            Child = inner,
            Margin = new Thickness(SpacingFor(size) / 2.0, 0, SpacingFor(size) / 2.0, 0),
            Cursor = Cursors.Hand,
            ToolTip = tip
        };

        border.MouseEnter += (_, _) =>
        {
            if (ReferenceEquals(_selChrome, hl)) return;
            border.Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
        };
        border.MouseLeave += (_, _) =>
        {
            if (ReferenceEquals(_selChrome, hl)) return;
            border.Background = Brushes.Transparent;
        };
        // 必须在按下时就把事件吃掉，否则会冒泡到窗口变成"拖动 Dock"，
        // 点九宫格/齿轮就变成了把 Dock 拖走
        border.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (doubleClickToOpen)
            {
                SelectChrome(hl);
                if (e.ClickCount == 2) onClick();
                return;
            }
            onClick();
        };
        border.MouseLeftButtonUp += (_, e) => e.Handled = true;
        // 右键同理：不处理就会冒泡成"底栏空白右键"（美化设置项那一套）
        border.MouseRightButtonDown += (_, e) => e.Handled = true;
        border.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (onRightClick != null) onRightClick();
            else OnBlankRightClick(this, e);
        };
        return border;
    }

    /// <summary>
    /// 非应用按钮（回收站这类）的选中：跟图标选中互斥，同一时刻底栏只有一个框亮着。
    /// </summary>
    private void SelectChrome(Border hl)
    {
        if (_selBox != null)
        {
            _selBox.Background = Brushes.Transparent;
            _selBox.BorderBrush = Brushes.Transparent;
        }
        _selApp = null;
        _selBox = null;

        if (_selChrome != null && !ReferenceEquals(_selChrome, hl))
        {
            _selChrome.Background = Brushes.Transparent;
            _selChrome.BorderBrush = Brushes.Transparent;
        }
        _selChrome = hl;
        hl.Background = new SolidColorBrush(Color.FromArgb(78, 143, 227, 255));
        hl.BorderBrush = new SolidColorBrush(Color.FromArgb(200, 143, 227, 255));
        SelectionMade?.Invoke();
    }

    private void DrawLauncherGlyph(Grid grid, int box)
    {
        var dots = new UniformGrid
        {
            Rows = 3,
            Columns = 3,
            Width = box * 0.36,
            Height = box * 0.36,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var brush = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255));
        for (var i = 0; i < 9; i++)
        {
            dots.Children.Add(new Border
            {
                Width = box * 0.075,
                Height = box * 0.075,
                CornerRadius = new CornerRadius(box * 0.038),
                Background = brush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        grid.Children.Add(dots);
    }

    private void DrawGearGlyph(Grid grid, int box)
    {
        grid.Children.Add(new TextBlock
        {
            Text = "\uE713",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = Math.Max(12, box * 0.38),
            Foreground = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
    }

    /// <summary>
    /// 回收站图标：白色实心小桶（桶盖 + 提手 + 桶身），不用字体图标——
    /// 字体里的"删除"符号在 34px 下容易糊成一坨，矢量在任意尺寸都清楚。
    /// </summary>
    private void DrawRecycleGlyph(Grid grid, int box)
    {
        var b = (double)box;
        var brush = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255));
        var canvas = new Canvas
        {
            Width = b,
            Height = b,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        // 桶盖提手
        var handle = new Rectangle
        {
            Width = b * 0.20,
            Height = b * 0.055,
            RadiusX = b * 0.028,
            RadiusY = b * 0.028,
            Fill = brush
        };
        Canvas.SetLeft(handle, b * 0.40);
        Canvas.SetTop(handle, b * 0.245);

        // 桶盖
        var lid = new Rectangle
        {
            Width = b * 0.50,
            Height = b * 0.06,
            RadiusX = b * 0.03,
            RadiusY = b * 0.03,
            Fill = brush
        };
        Canvas.SetLeft(lid, b * 0.25);
        Canvas.SetTop(lid, b * 0.315);

        // 桶身：上宽下窄、底部两角收圆
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(b * 0.345, b * 0.385), true, true);
            ctx.LineTo(new Point(b * 0.655, b * 0.385), true, false);
            ctx.LineTo(new Point(b * 0.622, b * 0.760), true, false);
            ctx.QuadraticBezierTo(new Point(b * 0.618, b * 0.795), new Point(b * 0.585, b * 0.795), true, false);
            ctx.LineTo(new Point(b * 0.415, b * 0.795), true, false);
            ctx.QuadraticBezierTo(new Point(b * 0.382, b * 0.795), new Point(b * 0.378, b * 0.760), true, false);
        }
        geo.Freeze();

        var body = new System.Windows.Shapes.Path { Data = geo, Fill = brush };

        canvas.Children.Add(body);
        canvas.Children.Add(lid);
        canvas.Children.Add(handle);
        grid.Children.Add(canvas);
    }

    /// <summary>
    /// 回收站右键：直接借 Windows 自己的那份菜单（清空回收站 / 属性 / 打开…），
    /// 拿不到就退回只有两项的自绘菜单，绝不出现"右键没反应"。
    /// </summary>
    private void OpenRecycleMenu()
    {
        if (_menuOpen) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        var oldStyle = IntPtr.Zero;
        var styleChanged = false;
        try
        {
            var pos = PointToScreen(Mouse.GetPosition(this));

            // 底栏常驻 WS_EX_NOACTIVATE（点它不抢前台），原生菜单必须由前台窗口拥有，
            // 所以只在弹菜单这一小会儿去掉，弹完立刻还回去。
            oldStyle = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
            var style = oldStyle.ToInt64();
            if (oldStyle != IntPtr.Zero && (style & Native.WS_EX_NOACTIVATE) != 0)
            {
                Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(style & ~Native.WS_EX_NOACTIVATE));
                styleChanged = true;
            }
            try { Native.SetForegroundWindow(hwnd); } catch { }

            if (ShellMenu.ShowForPath(hwnd, Launcher.RecycleBinClsid, (int)pos.X, (int)pos.Y,
                                      new List<ShellMenu.OwnItem>(), out var err))
            {
                ConfigStore.Log("底栏回收站右键：系统菜单");
                return;
            }
            ConfigStore.Log("底栏回收站原生菜单失败，退回自绘菜单：" + err);
        }
        catch (Exception ex)
        {
            ConfigStore.Log("底栏回收站右键异常，退回自绘菜单：" + ex.Message);
        }
        finally
        {
            if (styleChanged)
            {
                try { Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, oldStyle); } catch { }
            }
        }

        var menu = new ContextMenu();
        var miOpen = new MenuItem { Header = "打开回收站" };
        miOpen.Click += (_, _) => Launcher.OpenRecycleBin();
        var miEmpty = new MenuItem { Header = "清空回收站…" };
        miEmpty.Click += (_, _) => Launcher.EmptyRecycleBin();
        menu.Items.Add(miOpen);
        menu.Items.Add(miEmpty);
        GuardMenu(menu);
        menu.IsOpen = true;
    }

    private Rectangle MakeSeparator(int box)
    {
        return new Rectangle
        {
            Width = 1,
            Height = box * 0.62,
            Fill = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)),
            Margin = new Thickness(SpacingFor(box), 0, SpacingFor(box), 0),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private static string FirstLetter(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var trimmed = name.Trim();
        return char.IsLowSurrogate(trimmed[0]) ? trimmed[..2] : trimmed[..1].ToUpperInvariant();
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

    private FrameworkElement MakeAppSlot(AppEntry app, int box)
    {
        var iconPx = IconPxFor(box);
        var image = new Image
        {
            Width = iconPx,
            Height = iconPx,
            Stretch = Stretch.Uniform,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        var bmp = IconService.Get(
            string.IsNullOrEmpty(app.Aumid) ? app.Path : "shell:AppsFolder\\" + app.Aumid,
            Math.Max(48, iconPx * 2));

        FrameworkElement visual;
        if (bmp != null)
        {
            image.Source = bmp;
            visual = image;
        }
        else
        {
            // 兜底：首字母 + 名称哈希取色的圆角块，保证 Dock 里不出现空白
            visual = new Border
            {
                Width = iconPx - 2,
                Height = iconPx - 2,
                CornerRadius = new CornerRadius(iconPx * 0.22),
                Background = new SolidColorBrush(LetterColor(app.Name)),
                Child = new TextBlock
                {
                    Text = FirstLetter(app.Name),
                    FontSize = iconPx * 0.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        var scale = new ScaleTransform(1, 1);
        var container = new Grid
        {
            Width = box,
            Height = box + 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(SpacingFor(box) / 2.0, 0, SpacingFor(box) / 2.0, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            RenderTransform = scale,
            RenderTransformOrigin = new Point(0.5, 0.5),
            ToolTip = app.Name
        };
        container.Children.Add(visual);

        // ---- 选中/悬停底板：单击点亮它，双击才是启动 ----
        var hl = new Border
        {
            CornerRadius = new CornerRadius(Math.Max(6, box * 0.24)),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            IsHitTestVisible = false,
            Margin = new Thickness(-2)
        };
        container.Children.Insert(0, hl);

        container.MouseEnter += (_, _) =>
        {
            if (_selApp == app) return;
            hl.Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        };
        container.MouseLeave += (_, _) =>
        {
            if (_selApp == app) return;
            hl.Background = Brushes.Transparent;
        };

        // 按下先记住起点：单击 = 选中，双击 = 打开，拖出去才是"排序 / 拖出取消"
        container.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;

            if (e.ClickCount == 2)
            {
                _dragged = true;          // 第二下别再被 up 当成拖动
                SelectDockApp(app, hl);
                Launcher.Launch(app);
                return;
            }

            SelectDockApp(app, hl);
            _dragStart = e.GetPosition(this);
            _dragged = false;
        };
        container.MouseMove += (_, e) =>
        {
            if (_dragged) return;         // 双击启动中 / 已经拖过一轮
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _dragStart.X) < 10 && Math.Abs(p.Y - _dragStart.Y) < 10) return;

            _dragged = true;
            _dropHandled = false;
            DragBus.Begin(app, "dock");
            try
            {
                DragDrop.DoDragDrop(container, DragBus.Build(), DragDropEffects.Move | DragDropEffects.Copy);
            }
            finally
            {
                // 没落在 Dock 上（丢到桌面 / 面板 / 空处）→ 取消固定
                if (!_dropHandled && app.Pinned)
                {
                    app.Pinned = false;
                    AppOrder.SyncDockOrder(_cfg);
                    ConfigStore.Save(_cfg);
                    RebuildLayout();
                }
                DragBus.End();
                DropLine.Visibility = Visibility.Collapsed;
            }
        };
        container.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _dragged = false;         // 单击不再启动，双击才启动
        };

        // 右键跟主界面一致：先弹 Windows 原装菜单（打开方式 / 发送到 / 属性…），
        // 我们自己的几项固定追加在末尾；UWP 或没有真实路径的图标退回自绘菜单。
        container.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenAppMenu(app, container, e);
        };

        _slots.Add(new IconSlot { App = app, Container = container, Scale = scale });
        return container;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {        ApplyPlacement();
        _hidden = false;

        // 钉到所有虚拟桌面：能固定就固定，固定不了就每 800ms 跟一次当前桌面
        var hwnd0 = new WindowInteropHelper(this).Handle;

        // 不抢层级：点击底栏不会把它提到别的窗口前面，也不抢走焦点
        try
        {
            var ex = Native.GetWindowLongPtr(hwnd0, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(hwnd0, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_NOACTIVATE));
        }
        catch { }

        var pinned = VirtualDesktop.TryPinAllDesktops(hwnd0);
        ConfigStore.Log(pinned
            ? "虚拟桌面：底栏已固定到所有桌面"
            : "虚拟桌面：内部接口不可用，改为跟随当前桌面（每 800ms）");
        if (!pinned)
        {
            _deskTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _deskTimer.Tick += (_, _) =>
            {
                if (VirtualDesktop.FollowCurrentDesktop(hwnd0))
                {
                    SnapToMonitor();
                    ConfigStore.Log("虚拟桌面：底栏已搬到当前桌面");
                }
            };
            _deskTimer.Start();
        }

        StartAutoHideLoop();
        // 图标增减会让窗口变宽/变窄：尺寸一落地就按锚点重新居中，否则会从一边收缩
        SizeChanged += (_, _) =>
        {
            RecomputeCenters();
            SnapToMonitor();
            // 尺寸变了要让 WPF 重画整层：部分机器上透明窗口重排后四角会残留一条白边
            Host.InvalidateVisual();
        };
        ItemHost.SizeChanged += (_, _) => RecomputeCenters();
        RecomputeCenters();

        // 位置落定后再截图：此时把内容临时收起，窗口透出的是真实桌面，不会把自己截进去
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SnapToMonitor();
            RecomputeCenters();
            RefreshGlass();
            SendBehindAll();
        }), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 压到所有普通窗口之下、桌面之上：底栏不该盖住任何程序。
    /// 直接把窗口设到底会掉到桌面窗口后面（看不见），所以把 Progman 再往下压一层保底。
    /// </summary>
    private void SendBehindAll()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || !IsVisible) return;
            Native.SetWindowPos(hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            var progman = Native.FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
                Native.SetWindowPos(progman, Native.HWND_BOTTOM, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        catch { }
    }

    /// <summary>固定尺寸，避免 SizeToContent 在定位时反复改 ActualWidth</summary>
    private void ComputeSize()
    {
        double contentW = 0, maxH = 0;
        foreach (var child in ItemHost.Children)
        {
            if (child is not FrameworkElement fe) continue;
            contentW += fe.Width + fe.Margin.Left + fe.Margin.Right;
            maxH = Math.Max(maxH, fe.Height + fe.Margin.Top + fe.Margin.Bottom);
        }
        var m = ItemHost.Margin;
        Width = contentW + m.Left + m.Right;
        Height = Math.Max(maxH, _resolvedBox + 6) + m.Top + m.Bottom;
    }

    /// <summary>初值定位（DIP），真正的像素级对齐在 SnapToMonitor 里做</summary>
    private void ApplyPlacement()
    {
        var screen = PickScreen();
        if (screen == null) return;
        var wa = screen.WorkingArea;
        var anchor = (_cfg.Placement.Anchor ?? "bottom-center").Trim().ToLowerInvariant();

        if (anchor == "free" && _cfg.Placement.DockLeft is { } l && _cfg.Placement.DockTop is { } t)
        {
            Left = l;
            Top = t;
            return;
        }

        var w = Width > 0 ? Width : 420;
        var h = Height > 0 ? Height : 60;

        Left = wa.X + (wa.Width - w) / 2;
        Top = wa.Bottom - h - 12;
        if (anchor == "bottom-left") Left = wa.X + 24;
        else if (anchor == "bottom-right") Left = wa.Right - w - 24;
        else if (anchor == "top-center") Top = wa.Y + 12;
    }

    private System.Windows.Forms.Screen PickScreen()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Length == 0) return null;

        var idx = _cfg.Placement.MonitorIndex;
        if (idx == -1) return screens.FirstOrDefault(s => s.Primary) ?? screens[0];      // 主屏
        if (idx == -2)                                                                   // 副屏（第一块非主屏）
            return screens.FirstOrDefault(s => !s.Primary) ?? screens[0];
        if (idx >= 0 && idx < screens.Length) return screens[idx];
        return screens.FirstOrDefault(s => s.Primary) ?? screens[0];
    }

    /// <summary>用物理像素把窗口钉到目标显示器的锚点上（绕开 DPI 换算的误差）</summary>
    /// <summary>强制回到"屏幕中间底部"（设置里的"底部栏居中"、图标增减后都走这里）</summary>
    public void RecenterOnScreen()
    {
        _cfg.Placement.Anchor = "bottom-center";
        SnapToMonitor();
        ConfigStore.Save(_cfg);
    }

    private void SnapToMonitor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var screen = PickScreen();
        if (screen == null) return;

        var anchor = (_cfg.Placement.Anchor ?? "bottom-center").Trim().ToLowerInvariant();
        if (anchor == "free") return;

        var r = default(Native.RECT);
        if (!Native.GetWindowRect(hwnd, out r)) return;
        var w = r.Right - r.Left;
        var h = r.Bottom - r.Top;
        var wa = screen.WorkingArea;

        var x = wa.X + (wa.Width - w) / 2;
        var y = wa.Y + wa.Height - h - 12;
        if (anchor == "bottom-left") x = wa.X + 24;
        else if (anchor == "bottom-right") x = wa.X + wa.Width - w - 24;
        else if (anchor == "top-center") y = wa.Y + 12;

        Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST,
            x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        ConfigStore.Log($"Dock 定位：屏{screen.DeviceName.Trim()} {x},{y} {w}x{h} anchor={anchor}");
    }

    /// <summary>
    /// 静态快照毛玻璃：把内容收起 → 截窗口下方真实桌面 → 冻结成位图当背景 → 恢复内容。
    /// 不用 Opacity 技巧，避免分层窗口在某些显示器上不恢复合成导致“窗口在但看不见”。
    /// </summary>
    public void RefreshGlass()
    {
        if (!string.Equals(_cfg.Dock.MaterialMode, "Snapshot", StringComparison.OrdinalIgnoreCase))
        {
            // 非快照模式也走透明度：滑杆拖到底就是真透明，拖上去就慢慢变实
            var v0 = Math.Clamp(_cfg.Dock.OpacityPercent, 0, 100) / 100.0;
            GlassImage.Background = v0 <= 0.01
                ? null
                : new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(40 + 200 * v0, 0, 255), 15, 19, 24));
            return;
        }

        // 背景全透明时不需要模糊底图：不截图、不藏窗口，也就不会闪
        if (Math.Clamp(_cfg.Dock.OpacityPercent, 0, 100) <= 1)
        {
            GlassImage.Background = null;
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var wasVisible = Visibility == Visibility.Visible;
        var oldBorder = Glass.BorderBrush;

        // 先把玻璃自己的边框清掉，并把内容收起，再把窗口本身隐藏一瞬间去截桌面。
        // 只清背景不隐藏窗口的话，截到的会是"上一版玻璃"，越用越黑；
        // 而窗口隐藏只在设置改动时发生一帧，看不见闪烁。
        GlassImage.Background = null;
        Glass.BorderBrush = null;
        Host.Visibility = Visibility.Collapsed;
        if (wasVisible)
            Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_HIDEWINDOW);

        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                // 等 DWM 真把这一帧的窗口从合成画面摘掉，否则截到的是自己（会出现重影图标）
                if (wasVisible) Thread.Sleep(18);
                var r = default(Native.RECT);
                if (Native.GetWindowRect(hwnd, out r))
                {
                    // 整屏底图：之后 Dock 移动只换 Viewbox，底图钉在桌面上
                    var bd = BackdropService.Capture();
                    GlassImage.Background = bd != null
                        ? bd.BrushFor(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top)
                        : new SolidColorBrush(Color.FromArgb(190, 15, 19, 24));
                }
                else
                {
                    GlassImage.Background = new SolidColorBrush(Color.FromArgb(190, 15, 19, 24));
                }
            }
            catch (Exception ex)
            {
                ConfigStore.Log("快照背景失败：" + ex.Message);
                GlassImage.Background = new SolidColorBrush(Color.FromArgb(190, 15, 19, 24));
            }
            finally
            {
                if (Glass.BorderBrush == null) Glass.BorderBrush = oldBorder;
                Host.Visibility = Visibility.Visible;
                if (wasVisible)
                {
                    Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST, 0, 0, 0, 0,
                        Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                    SendBehindAll();      // 重新显形后排回所有窗口之下
                }
            }
        }), DispatcherPriority.Background);
    }

    /// <summary>壁纸变化后换上新底图（窗口已经在外面藏过一帧，这里只换 Brush，不再截屏）</summary>
    public void ReloadBackdrop(ScreenBackdrop bd)
    {
        if (bd == null) return;
        if (!string.Equals(_cfg.Dock.MaterialMode, "Snapshot", StringComparison.OrdinalIgnoreCase)) return;
        var vis = Math.Clamp(_cfg.Dock.OpacityPercent, 0, 100) / 100.0;
        if (vis <= 0.01)
        {
            GlassImage.Background = null;
            return;
        }
        var hwnd = new WindowInteropHelper(this).Handle;
        var r = default(Native.RECT);
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out r)) return;
        GlassImage.Background = bd.BrushFor(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        ApplyOpacity();
    }

    /// <summary>窗口矩形变了就重定向底图 Viewbox（拖动时每帧调）</summary>
    private void RetargetGlass()
    {
        var bd = BackdropService.Current;
        if (bd == null) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        var r = default(Native.RECT);
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out r)) return;
        ScreenBackdrop.Retarget(GlassImage.Background, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, bd);
    }

    /// <summary>Dock 项变了（桌面删了图标、外面改了固定项）：只重建内容，不整窗刷新底图</summary>
    public void RefreshItems() => RebuildLayout();

    /// <summary>设置改动后平滑重排（不重建窗口，避免 Dock 闪一下）</summary>
    public void ApplyDockSettings()
    {
        _cfg.Dock.IconSize = Math.Clamp(_cfg.Dock.IconSize, 26, 96);
        BuildContent();
        ComputeSize();
        SnapToMonitor();
        RecomputeCenters();
        RefreshGlass();
    }

    private void StartAutoHideLoop()
    {
        if (!_cfg.Dock.AutoHide) return;
        _autoHideTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _autoHideTimer.Tick += (_, _) =>
        {
            if (!Native.GetCursorPos(out var pt)) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            var origin = PointToScreen(new Point(0, 0));
            var inside = pt.X >= origin.X && pt.X <= origin.X + ActualWidth * dpi.DpiScaleX
                         && pt.Y >= origin.Y && pt.Y <= origin.Y + ActualHeight * dpi.DpiScaleY;

            if (inside)
            {
                if (_hidden) { ShowDock(); _hidden = false; }
            }
            else if (!_hidden)
            {
                _hidden = true;
                HideDock();
            }
        };
        _autoHideTimer.Start();
    }

    public void HideDock() => Visibility = Visibility.Hidden;
    public void ShowDock() => Visibility = Visibility.Visible;

    private void RecomputeCenters()
    {
        foreach (var slot in _slots)
        {
            try
            {
                var p = slot.Container.TranslatePoint(new Point(slot.Container.ActualWidth / 2, 0), ItemHost);
                slot.CenterX = p.X;
            }
            catch { /* 布局未就绪时忽略 */ }
        }
    }

    private void OnContentMouseMove(object sender, MouseEventArgs e)
    {
        if (_slots.Count == 0) return;
        var p = e.GetPosition(ItemHost);
        var span = _resolvedBox * 2.4;
        foreach (var slot in _slots)
        {
            var d = Math.Abs(p.X - slot.CenterX);
            var t = Math.Max(0, 1 - d / span);
            var scale = 1 + (_cfg.Dock.MagnifyScale - 1) * t * t;
            slot.Scale.ScaleX = slot.Scale.ScaleY = scale;
        }
    }

    private void ResetMagnify()
    {
        foreach (var slot in _slots)
            slot.Scale.ScaleX = slot.Scale.ScaleY = 1;
    }

    // ---------------- 手动拖动（不用 DragMove：它挡住消息循环，底图没法逐帧重定位） --------------

    private bool _dragOn;
    private int _dragBaseX, _dragBaseY;
    private Native.POINT _dragCursorFrom;
    private bool _dragMoved;

    private void OnBlankMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.Handled) return;            // 点在图标上已经处理过了
        ClearDockSelection();
    }

    /// <summary>自检用：选中第一个图标并报告状态（不动鼠标）</summary>
    internal string SelfTestSelectFirst()
    {
        var slot = _slots.FirstOrDefault();
        if (slot == null) return "Dock 没有图标";
        if (slot.Container.Children.Count == 0 || slot.Container.Children[0] is not Border hl) return "Dock 底板缺失";
        SelectDockApp(slot.App, hl);
        return $"Dock 图标 {_slots.Count} 个 · 选中「{slot.App.Name}」· 底板 A={(hl.Background as SolidColorBrush)?.Color.A}";
    }

    /// <summary>自检用：底栏当前是否有选中（图标或回收站）</summary>
    internal bool SelfTestHasSelection => _selBox != null || _selChrome != null;

    /// <summary>自检用：选中回收站按钮并报告状态（不动鼠标）</summary>
    internal string SelfTestSelectRecycle()
    {
        if (_recycleButton?.Child is not Grid g || g.Children.Count == 0 || g.Children[0] is not Border hl)
            return "Dock 没有回收站按钮";
        SelectChrome(hl);
        var iconSel = _selBox != null;
        return $"Dock 回收站选中 · 底板 A={(hl.Background as SolidColorBrush)?.Color.A} · 图标选中={iconSel}（应为 False）";
    }

    /// <summary>自检用：把底栏自己渲染成 PNG</summary>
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
        catch (Exception ex) { ConfigStore.Log("Dock 自检截图失败：" + ex.Message); }
    }

    private void SelectDockApp(AppEntry app, Border box)
    {
        if (_selBox != null && !ReferenceEquals(_selBox, box))
        {
            _selBox.Background = Brushes.Transparent;
            _selBox.BorderBrush = Brushes.Transparent;
        }
        // 图标选中就把回收站那个框灭掉，底栏同一时刻只亮一个
        if (_selChrome != null)
        {
            _selChrome.Background = Brushes.Transparent;
            _selChrome.BorderBrush = Brushes.Transparent;
            _selChrome = null;
        }
        _selApp = app;
        _selBox = box;
        box.Background = new SolidColorBrush(Color.FromArgb(78, 143, 227, 255));
        box.BorderBrush = new SolidColorBrush(Color.FromArgb(200, 143, 227, 255));
        SelectionMade?.Invoke();
    }

    /// <summary>底栏出现选中时触发，给主界面做互斥</summary>
    public event Action SelectionMade;

    /// <summary>外部（主界面选中）要求取消底栏的选中</summary>
    public void ClearSelectionFromOutside() => ClearDockSelection();

    private void ClearDockSelection()
    {
        if (_selBox != null)
        {
            _selBox.Background = Brushes.Transparent;
            _selBox.BorderBrush = Brushes.Transparent;
        }
        if (_selChrome != null)
        {
            _selChrome.Background = Brushes.Transparent;
            _selChrome.BorderBrush = Brushes.Transparent;
        }
        _selApp = null;
        _selBox = null;
        _selChrome = null;
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        if (_cfg.Placement.DockLocked) return;
        if (e.OriginalSource is Image) return;
        if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        var r = default(Native.RECT);
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out r)) return;
        if (!Native.GetCursorPos(out _dragCursorFrom)) return;

        _dragBaseX = r.Left;
        _dragBaseY = r.Top;
        _dragOn = true;
        _dragMoved = false;

        // 底图是钉在桌面上的整屏快照：拖动时只需把它裁到新位置，不用换纯色（那样会变黑）
        var vis = Math.Clamp(_cfg.Dock.OpacityPercent, 0, 100) / 100.0;
        if (vis > 0.01)
        {
            if (BackdropService.Current == null) BackdropService.Capture();
            RetargetGlass();
        }
        CaptureMouse();
        e.Handled = true;
    }

    private void OnWindowDragMove(object sender, MouseEventArgs e)
    {
        if (!_dragOn) return;
        if (!Native.GetCursorPos(out var p)) return;

        var dx = p.X - _dragCursorFrom.X;
        var dy = p.Y - _dragCursorFrom.Y;
        if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) < 4) return;   // 手抖不过门槛
        _dragMoved = true;

        var hwnd = new WindowInteropHelper(this).Handle;
        Native.SetWindowPos(hwnd, Native.HWND_NOTOPMOST,
            _dragBaseX + dx, _dragBaseY + dy, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        RetargetGlass();      // 底图钉在桌面，窗口走到哪就看到哪一块
    }

    private void OnWindowDragEnd(object sender, MouseButtonEventArgs e)
    {
        if (!_dragOn) return;
        _dragOn = false;
        ReleaseMouseCapture();
        if (!_dragMoved) return;

        _cfg.Placement.Anchor = "free";
        _cfg.Placement.DockLeft = Left;
        _cfg.Placement.DockTop = Top;
        ConfigStore.Save(_cfg);
        RetargetGlass();
        ConfigStore.Log($"Dock 拖动：{Left},{Top}");
    }

    private void OnBlankRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_menuOpen) return;

        var menu = new ContextMenu();
        var miSettings = new MenuItem { Header = "美化设置项" };
        miSettings.Click += (_, _) => SettingsRequested?.Invoke();
        var miHide = new MenuItem { Header = "隐藏 Dock" };
        miHide.Click += (_, _) => HideDock();
        var miExit = new MenuItem { Header = "退出 GlassDeck" };
        miExit.Click += (_, _) => Application.Current.Shutdown();
        menu.Items.Add(miSettings);
        menu.Items.Add(miHide);
        menu.Items.Add(Sep());
        menu.Items.Add(miExit);
        GuardMenu(menu);
        menu.IsOpen = true;
    }

    /// <summary>菜单分隔线：显式套主题样式，别再落回系统灰白默认线</summary>
    private static Separator Sep() => new Separator
    {
        Style = (Style)Application.Current.Resources["MenuSeparator"]
    };

    // ---------------- 图标右键：与主界面同一套（原生菜单 + 自有项） ----------------

    /// <summary>
    /// 右键一个 Dock 图标。有真实路径（非 UWP）就弹 Windows 原装菜单，
    /// 自有项追加在末尾；拿不到就退回自绘菜单，绝不出现"右键没反应"。
    /// </summary>
    private void OpenAppMenu(AppEntry app, FrameworkElement host, MouseButtonEventArgs e)
    {
        if (_menuOpen) return;

        var hasPath = !string.IsNullOrWhiteSpace(app.Path) &&
                      !string.Equals(app.Source, "uwp", StringComparison.OrdinalIgnoreCase);

        if (hasPath)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var oldStyle = IntPtr.Zero;
            var styleChanged = false;
            try
            {
                var sp = host.PointToScreen(e.GetPosition(host));

                // 底栏平时带 WS_EX_NOACTIVATE（点它不抢前台）。原生菜单必须由前台窗口拥有，
                // 否则菜单会"弹出来就自己关"。所以只在弹菜单这一小会儿去掉该样式，弹完立刻还回去。
                oldStyle = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
                var style = oldStyle.ToInt64();
                if (oldStyle != IntPtr.Zero && (style & Native.WS_EX_NOACTIVATE) != 0)
                {
                    Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(style & ~Native.WS_EX_NOACTIVATE));
                    styleChanged = true;
                }
                try { Native.SetForegroundWindow(hwnd); } catch { }

                if (ShellMenu.ShowForPath(hwnd, app.Path, (int)sp.X, (int)sp.Y,
                                          BuildOwnShellItems(app), out var err))
                {
                    ConfigStore.Log($"底栏原生右键：{app.Name}");
                    return;
                }
                ConfigStore.Log("底栏原生右键失败，退回自绘菜单：" + err);
            }
            catch (Exception ex)
            {
                ConfigStore.Log("底栏原生右键异常，退回自绘菜单：" + ex.Message);
            }
            finally
            {
                if (styleChanged)
                {
                    try { Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, oldStyle); } catch { }
                }
            }
        }

        ShowMenuAt(e.GetPosition(this), BuildAppMenu(app));
    }

    /// <summary>追加到原生菜单末尾：顺序与主界面一致，只是首项换成"从 Dock 移除"</summary>
    private List<ShellMenu.OwnItem> BuildOwnShellItems(AppEntry app)
    {
        var list = new List<ShellMenu.OwnItem>
        {
            new ShellMenu.OwnItem { Text = "从 Dock 移除", Click = () => UnpinApp(app) },
            new ShellMenu.OwnItem { Text = "移入分组…", Click = () => ShowGroupMenuFor(app) },
            new ShellMenu.OwnItem { Text = "从面板移除（不删文件）", Click = () => RemoveFromPanel(app) }
        };

        // 跟主界面一致：能定位到资源管理器就补一项，UWP / 无真实路径的不显示
        var p = app?.Path;
        if (!string.IsNullOrWhiteSpace(p) &&
            !p.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
            (File.Exists(p) || Directory.Exists(p)))
        {
            list.Add(new ShellMenu.OwnItem
            {
                Text = "打开文件所在位置",
                Click = () => Launcher.OpenFileLocation(app)
            });
        }

        return list;
    }

    /// <summary>自绘兜底菜单（UWP / 原生菜单失败时）：内容与原生菜单末尾那几项对齐</summary>
    private ContextMenu BuildAppMenu(AppEntry app)
    {
        var menu = new ContextMenu();

        var miUnpin = new MenuItem { Header = "从 Dock 移除" };
        miUnpin.Click += (_, _) => UnpinApp(app);

        var miGroup = new MenuItem { Header = "移入分组…" };
        miGroup.Items.Add(BuildGroupSubmenu(app));      // 悬停即展开，跟主界面一样少点一次

        var miRemove = new MenuItem { Header = "从面板移除（不删文件）" };
        miRemove.Click += (_, _) => RemoveFromPanel(app);

        var miLoc = new MenuItem { Header = "打开文件所在位置" };
        miLoc.Click += (_, _) => Launcher.OpenFileLocation(app);
        var canLocate = !string.IsNullOrWhiteSpace(app.Path) &&
                        !app.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                        (File.Exists(app.Path) || Directory.Exists(app.Path));

        menu.Items.Add(miUnpin);
        menu.Items.Add(miGroup);
        menu.Items.Add(miRemove);
        if (canLocate)
        {
            menu.Items.Add(Sep());
            menu.Items.Add(miLoc);
        }
        return menu;
    }

    private void ShowMenuAt(Point at, ContextMenu menu)
    {
        _menuOpen = true;
        menu.PlacementTarget = this;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.RelativePoint;
        menu.PlacementRectangle = new Rect(at.X, at.Y, 0, 0);
        menu.HorizontalOffset = 2;
        menu.VerticalOffset = 2;
        GuardMenu(menu);
        menu.IsOpen = true;
        ConfigStore.Log($"底栏菜单：{menu.Items.Count} 项 @{at.X:0},{at.Y:0}");
    }

    private void GuardMenu(ContextMenu m)
    {
        m.Opened += (_, _) => _menuOpen = true;
        m.Closed += (_, _) => _menuOpen = false;
    }

    /// <summary>「移入分组…」：跟主界面同一个分组名单（PanelEdit），只是由底栏弹</summary>
    private void ShowGroupMenuFor(AppEntry app)
    {
        try
        {
            var m = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
            m.Items.Add(BuildGroupSubmenu(app));
            GuardMenu(m);
            m.IsOpen = true;
        }
        catch (Exception ex) { ConfigStore.Log("底栏移入分组菜单失败 " + ex.Message); }
    }

    private MenuItem BuildGroupSubmenu(AppEntry app)
    {
        var targets = new List<AppEntry> { app };
        var root = new MenuItem { Header = "选择目标分组" };

        foreach (var g in PanelEdit.EditableGroups(_cfg))
        {
            var name = g;
            var mi = new MenuItem { Header = name };
            mi.Click += (_, _) => AssignGroup(targets, name);
            root.Items.Add(mi);
        }

        var miNew = new MenuItem { Header = "新建分组…" };
        miNew.Click += (_, _) =>
        {
            var name = TextPrompt.Ask(null, "新建分组", "给分组起个名字，这个图标会一起移进去");
            if (string.IsNullOrWhiteSpace(name)) return;
            AppGrouper.EnsureGroup(_cfg, name);
            AssignGroup(targets, name.Trim());
        };
        root.Items.Add(miNew);

        var miAuto = new MenuItem { Header = "恢复自动判定" };
        miAuto.Click += (_, _) => AssignGroup(targets, null);
        root.Items.Add(miAuto);

        return root;
    }

    private void AssignGroup(List<AppEntry> targets, string group)
    {
        PanelEdit.AssignGroup(_cfg, targets, group);
        ConfigChanged?.Invoke();          // 主界面重算分组/文件夹
        RebuildLayout();                  // 顺序表被清过，底栏自己的排版也跟着走一遍
    }

    /// <summary>从 Dock 取消固定（图标还在主界面里）</summary>
    private void UnpinApp(AppEntry app)
    {
        if (!app.Pinned) return;
        app.Pinned = false;
        AppOrder.SyncDockOrder(_cfg);
        ConfigStore.Save(_cfg);
        ConfigStore.Log($"底栏取消固定：{app.Name}");
        RebuildLayout();
        ConfigChanged?.Invoke();
    }

    /// <summary>从面板移除这条记录（不动磁盘文件），与主界面「删除图标」等价</summary>
    private void RemoveFromPanel(AppEntry app)
    {
        // 底栏是 NOACTIVATE 窗口，弹窗不挂 Owner，避免对话框拿不到焦点点不动
        var answer = GlassDialog.Confirm(null, "删除这个图标？",
            "只删除面板里的这条记录，不会卸载程序；之后点主界面右上角「⋯」里的「重新识别桌面应用」就能扫回来。",
            "删除", "取消");
        if (!answer) return;

        PanelEdit.RemoveApps(_cfg, new List<AppEntry> { app });
        RebuildLayout();
        ConfigChanged?.Invoke();
    }
}
