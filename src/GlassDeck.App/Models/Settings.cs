using System.Text.Json.Serialization;

namespace GlassDeck.Models;

public class AppEntry
{
    public string Name { get; set; } = "";
    /// <summary>快捷方式 / exe 的实际路径，用于取图标与打开所在目录</summary>
    public string Path { get; set; } = "";
    /// <summary>启动目标：文件路径、steam:// 等协议、或 UWP 的 AUMID</summary>
    public string LaunchTarget { get; set; } = "";
    public string Arguments { get; set; } = "";
    /// <summary>UWP 应用的应用模型 ID（非 UWP 为空）</summary>
    public string Aumid { get; set; } = "";
    public string Group { get; set; } = "未分组";
    public bool Pinned { get; set; }
    /// <summary>来源：start（开始菜单）/ desktop（桌面）/ uwp（商店应用）/ system（系统工具）</summary>
    public string Source { get; set; } = "start";
    /// <summary>桌面上那个原始文件（.lnk / 文档 / 文件夹）的路径。
    /// .lnk 解析后 Path 会变成目标程序，靠这个字段才能在桌面删图标时把面板里的条目对上。</summary>
    public string SourcePath { get; set; } = "";
    [JsonIgnore] public string Identity => string.IsNullOrEmpty(Aumid) ? Path : Aumid;
}

/// <summary>同一分组里的一堆图标：面板上显示成一块"安卓机风格"的框栏，点开才铺开里面的图标</summary>
public class AppFolder
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "框栏";
    /// <summary>所在分组（成员必须都在这个组里；换组后会被自动移出）</summary>
    public string Group { get; set; } = "未分组";
    /// <summary>成员 Identity 列表（= Path 或 AUMID）</summary>
    public List<string> Members { get; set; } = new();
    /// <summary>展开成"框住一块区域"的样子（默认）；false = 收成一个小方块</summary>
    public bool Expanded { get; set; } = true;

    /// <summary>框的列数：跟着框选时选区的形状走（选 2 列 3 行就存 2）</summary>
    public int Cols { get; set; } = 3;

    /// <summary>手工指定的行数（右键「文件夹大小」设的）；0 = 自动跟成员数走</summary>
    public int Rows { get; set; } = 0;

    /// <summary>手工新建的框（空白处右键建出来的）：允许暂时没有成员、也不会被"成员不足两个"自动解散</summary>
    public bool Manual { get; set; } = false;
}

public class PanelSettings
{
    public int IconPx { get; set; } = 48;
    /// <summary>面板玻璃的不透明度百分比</summary>
    public int OpacityPercent { get; set; } = 28;
    public int Width { get; set; } = 1240;
    public int Height { get; set; } = 700;
    /// <summary>窗口大小跟随屏幕分辨率自动算（用户拖动右下角改了大小后置 false，尺寸以 Width/Height 为准）</summary>
    public bool AutoSize { get; set; } = true;
    /// <summary>用户拖动过面板后为 true，此时用 X / Y（物理像素）定位，否则默认居中于 Dock 所在屏</summary>
    public bool Free { get; set; }
    /// <summary>主界面位置固定：固定后拖不动窗口（仍可用「主界面居中」重新摆放）</summary>
    public bool Locked { get; set; }
    public int? X { get; set; }
    public int? Y { get; set; }
}

public class DockSettings
{
    public double OpacityPercent { get; set; } = 65;
    public int IconSize { get; set; } = 34;
    public int Spacing { get; set; } = 6;
    public int Padding { get; set; } = 10;
    public int Radius { get; set; } = 20;
    public double MagnifyScale { get; set; } = 1.1;
    public bool ShowLauncher { get; set; } = true;
    public bool ShowSeparator { get; set; } = true;
    public bool ShowSettings { get; set; } = true;
    public bool ShowRunning { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = false;
    public bool AutoHide { get; set; } = false;
    public int AutoHideDelayMs { get; set; } = 900;
    /// <summary>Snapshot（静态快照毛玻璃，默认，零 GPU 开销）/ Acrylic（DWM 实时）/ Plain（纯半透明）</summary>
    public string MaterialMode { get; set; } = "Snapshot";
    public int MaxPinned { get; set; } = 20;
}

public class PlacementSettings
{
    public double? DockLeft { get; set; }
    public double? DockTop { get; set; }
    public bool DockLocked { get; set; }
    /// <summary>显示在哪个显示器：-1 = 主屏（默认），-2 = 副屏，0/1/... = Screen.AllScreens 顺序</summary>
    public int MonitorIndex { get; set; } = -1;
    /// <summary>贴边锚点：bottom-center / bottom-left / bottom-right / top-center / free（free 时用 DockLeft+DockTop）</summary>
    public string Anchor { get; set; } = "bottom-center";
}

public class UpdateSettings
{
    /// <summary>更新源：本地目录 / UNC 路径 / HTTPS。默认指向 GitHub Releases 的 latest 目录——
    /// 只要每个 Release 都带一个叫 update.json 的资产，这个地址就永远指向最新清单。</summary>
    public string Source { get; set; } = "https://github.com/zg-qc/GlassDeck/releases/latest/download";
    public bool AutoCheck { get; set; } = false;
}

public class StartupSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>用户是否自己动过这个开关（没动过就只维护已有的自启入口，不擅自加）</summary>
    public bool UserSet { get; set; }
    /// <summary>除了注册表 Run 项，再在「启动」文件夹放一个兜底快捷方式（注册表项被清理软件删掉时还能进来）</summary>
    public bool UseShortcut { get; set; } = true;
    /// <summary>登录后延迟秒数，避开其它自启程序的争抢</summary>
    public int DelaySeconds { get; set; } = 20;
    /// <summary>启动前等待系统空闲（CPU 忙率低于阈值）</summary>
    public bool WaitForIdle { get; set; } = true;
}

/// <summary>桌面层（接管系统桌面图标）里一个分组的盒子</summary>
public class DesktopBox
{
    /// <summary>相对工作区的比例（0~1）：换分辨率/换屏后不会跑到屏幕外；-1 表示还没摆过</summary>
    public double X { get; set; } = -1;
    public double Y { get; set; } = -1;
    public double W { get; set; } = 320;
    public bool Collapsed { get; set; }
}

public class DesktopLayerSettings
{
    /// <summary>监听桌面目录：新加图标自动进面板并询问分组；桌面删了文件，面板和底栏里的图标一起删</summary>
    public bool WatchDesktop { get; set; } = true;
    /// <summary>新图标进面板后是否弹「放进哪个分组」的提示（关掉就按自动判定）</summary>
    public bool PromptNewIconGroup { get; set; } = true;

    /// <summary>上次正常退出时是否处于接管状态：启动时据此自动接管</summary>
    public bool Enabled { get; set; }
    /// <summary>用户用快捷键藏起系统桌面图标后记住状态：下次开机继续保持隐藏</summary>
    public bool IconsHidden { get; set; }
    /// <summary>盒子位置：键是分组名；多屏时是 "屏序号#分组名"</summary>
    public Dictionary<string, DesktopBox> Boxes { get; set; } = new();
    /// <summary>盒子内图标的手工顺序：键是分组名，值是 Identity 列表</summary>
    public Dictionary<string, List<string>> Orders { get; set; } = new();
    public int IconPx { get; set; } = 44;
    /// <summary>排序方式：name / type / size / time / manual（manual = 用户拖出来的顺序）</summary>
    public string SortMode { get; set; } = "name";
    /// <summary>接管所有显示器（否则只接管主屏）</summary>
    public bool AllMonitors { get; set; } = true;
    /// <summary>盒子标题栏上的数量、折叠按钮是否显示</summary>
    public bool ShowBoxHeader { get; set; } = true;
}

public class TaskbarSettings
{
    /// <summary>
    /// 系统任务栏行为：0=常驻显示；1=隐藏，仅 Win 键 / 临时热键唤出；2=自动隐藏，鼠标靠近或 Win 键 / 热键唤出。
    /// 分别对「全屏应用占用」和「无全屏应用」两种前台状态生效。
    /// </summary>
    public int FullscreenMode { get; set; } = 1;
    public int NormalMode { get; set; } = 0;
    /// <summary>关闭自动识别后的手动互斥模式：0=常驻；1=隐藏；2=Win 唤出；3=鼠标靠近唤出</summary>
    public int ManualMode { get; set; } = 0;
    /// <summary>打开：按前台是否全屏自动选择对应任务栏模式；关闭：不自动避让，任务栏由快捷键手动控制</summary>
    public bool AutoDetect { get; set; } = true;
}

public class HotkeySettings
{
    /// <summary>切换桌面图标显示/隐藏，形如 Ctrl+Alt+D；留空即不启用</summary>
    public string HideDesktopIcons { get; set; } = "Ctrl+Alt+D";
    /// <summary>切换任务栏显示/隐藏，形如 Ctrl+Alt+T；留空即不启用</summary>
    public string HideTaskbar { get; set; } = "Ctrl+Alt+T";
    /// <summary>全屏占用时临时把系统任务栏叫出来，形如 Ctrl+Alt+G；留空即不启用</summary>
    public string RevealTaskbar { get; set; } = "Ctrl+Alt+G";
    /// <summary>按当前前台状态循环切换任务栏模式：常驻 → Win 唤出 → 鼠标靠近；留空即不启用</summary>
    public string CycleTaskbarMode { get; set; } = "Ctrl+Alt+N";
}

public class Settings
{
    public int FormatVersion { get; set; } = 3;
    public string AppVersion { get; set; } = "1.0.0";
    public string Theme { get; set; } = "Dark";
    public List<AppEntry> Apps { get; set; } = new();
    /// <summary>Dock 里固定图标的手工顺序（存 Identity），拖动排序 / 拖入会维护它</summary>
    public List<string> DockOrder { get; set; } = new();
    /// <summary>主界面图标的手工顺序（存 Identity），拖动排序会维护它</summary>
    public List<string> PanelOrder { get; set; } = new();
    /// <summary>分组名（顺序即胶囊顺序；自动分出来的组首次出现时也会追加进来）</summary>
    public List<string> Groups { get; set; } = new();
    /// <summary>被删掉的分组名：词库自动分出来的同名组不会再冒出来</summary>
    public List<string> RemovedGroups { get; set; } = new();
    /// <summary>手工归类：Identity -> 分组名。有值就压过自动词库判定</summary>
    public Dictionary<string, string> GroupOverrides { get; set; } = new();
    /// <summary>分组里的文件夹（安卓风格方块）</summary>
    public List<AppFolder> Folders { get; set; } = new();
    /// <summary>是否已经给 Dock 播过默认图标；播过之后哪怕你把图标全删了也不会再自动恢复</summary>
    public bool DockSeeded { get; set; }

    public DockSettings Dock { get; set; } = new();
    public PanelSettings Panel { get; set; } = new();
    public PlacementSettings Placement { get; set; } = new();
    public UpdateSettings Update { get; set; } = new();
    public StartupSettings Startup { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public TaskbarSettings Taskbar { get; set; } = new();
    public DesktopLayerSettings Desktop { get; set; } = new();
}
