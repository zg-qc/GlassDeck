using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;
using System.Windows.Interop;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 全局快捷键：注册在一个 message-only 窗口上，不依赖面板/Dock 是否可见。
/// 现在管两件事——切换桌面图标、切换任务栏。
/// </summary>
public static class Hotkeys
{
    private const int IdDesktopIcons = 0x9001;
    private const int IdTaskbar = 0x9002;
    private const int IdRevealTaskbar = 0x9003;
    private const int IdCycleTaskbarMode = 0x9004;

    private static HwndSource _src;
    private static Settings _cfg;

    /// <summary>上一次 Apply 的结果描述，设置页直接显示它</summary>
    public static string Status { get; private set; } = "尚未注册";

    /// <summary>全局热键：全屏占用时把系统任务栏唤出 / 再按收起</summary>
    public static event Action RevealTaskbarRequested;
    /// <summary>全局热键：按当前前台状态循环切换任务栏模式</summary>
    public static event Action CycleTaskbarModeRequested;
    /// <summary>只观察、不拦截：按下左右 Win 键时通知一次，由任务栏避让逻辑决定唤出还是收起</summary>
    public static event Action WinKeyPressed;

    private static Native.LowLevelProc _lowLevelProc;
    private static IntPtr _keyHook;
    /// <summary>上一次判定为“按下 Win”的时刻，用来吃掉按住不放产生的自动重复</summary>
    private static DateTime _lastWinDown = DateTime.MinValue;
    /// <summary>同一次按键的重复窗口：250ms 内的重复 KEYDOWN 只认第一下</summary>
    private const int WinRepeatGuardMs = 250;

    public static void Start(Settings cfg)
    {
        _cfg = cfg;
        if (_src == null)
        {
            var p = new HwndSourceParameters("GlassDeckHotkeys")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ExtendedWindowStyle = 0,
                ParentWindow = new IntPtr(-3)          // HWND_MESSAGE
            };
            _src = new HwndSource(p);
            _src.AddHook(WndProc);
            InstallKeyboardHook();
        }
        Apply(cfg);
    }

    /// <summary>按配置重新注册全部热键，返回给设置页显示的状态文字</summary>
    public static string Apply(Settings cfg)
    {
        _cfg = cfg;
        if (_src == null) { Start(cfg); return Status; }

        Native.UnregisterHotKey(_src.Handle, IdDesktopIcons);
        Native.UnregisterHotKey(_src.Handle, IdTaskbar);
        Native.UnregisterHotKey(_src.Handle, IdRevealTaskbar);
        Native.UnregisterHotKey(_src.Handle, IdCycleTaskbarMode);

        var parts = new List<string>();
        parts.Add(Register(IdDesktopIcons, cfg.Hotkeys.HideDesktopIcons, "桌面图标"));
        parts.Add(Register(IdTaskbar, cfg.Hotkeys.HideTaskbar, "任务栏"));
        parts.Add(Register(IdRevealTaskbar, cfg.Hotkeys.RevealTaskbar, "临时显示任务栏"));
        parts.Add(Register(IdCycleTaskbarMode, cfg.Hotkeys.CycleTaskbarMode, "循环任务栏模式"));

        Status = string.Join("　·　", parts);
        ConfigStore.Log("快捷键：" + Status);
        return Status;
    }

    private static string Register(int id, string text, string label)
    {
        if (string.IsNullOrWhiteSpace(text)) return $"{label}：未设置";
        if (!TryParse(text, out var mods, out var vk, out var err)) return $"{label}：{err}";

        if (!Native.RegisterHotKey(_src.Handle, id, mods, vk))
            return $"{label}：{text} 注册失败（可能被别的程序占用）";
        return $"{label}：{text}";
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;

        var id = wParam.ToInt32();
        if (id == IdDesktopIcons) ToggleDesktopIcons();
        else if (id == IdTaskbar) ToggleTaskbar();
        else if (id == IdRevealTaskbar) RevealTaskbarRequested?.Invoke();
        else if (id == IdCycleTaskbarMode) CycleTaskbarModeRequested?.Invoke();
        handled = true;
        return IntPtr.Zero;
    }

    /// <summary>低层键盘钩子：只观察 Win 键按下，绝不拦截（return CallNextHookEx），开始菜单等系统行为不受影响</summary>
    private static void InstallKeyboardHook()
    {
        if (_keyHook != IntPtr.Zero) return;
        try
        {
            _lowLevelProc = OnLowLevelKey;
            var hMod = Marshal.GetHINSTANCE(typeof(Hotkeys).Module);
            _keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _lowLevelProc, hMod, 0);
            ConfigStore.Log(_keyHook == IntPtr.Zero ? "快捷键：Win 键观察钩子安装失败" : "快捷键：Win 键观察钩子已安装");
        }
        catch (Exception ex)
        {
            ConfigStore.Log("快捷键：Win 键观察钩子异常：" + ex.Message);
        }
    }

    private static IntPtr OnLowLevelKey(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)Native.WM_KEYDOWN || wParam == (IntPtr)Native.WM_SYSKEYDOWN))
        {
            var vk = Marshal.ReadInt32(lParam);
            if (vk is Native.VK_LWIN or Native.VK_RWIN)
            {
                // 按住 Win 会触发系统自动重复，每次重复都是一条 WM_KEYDOWN。
                // 不去抖就会把“唤出 / 收起”连着翻两次，画面看起来跟没按一样。
                var now = DateTime.UtcNow;
                if ((now - _lastWinDown).TotalMilliseconds >= WinRepeatGuardMs)
                {
                    _lastWinDown = now;
                    try { WinKeyPressed?.Invoke(); } catch { /* 事件订阅者异常不影响钩子 */ }
                }
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    // ---------------- 动作 ----------------

    /// <summary>
    /// 切换桌面图标显示。0x7402 给 Progman 在部分系统上没反应，
    /// 所以直接找桌面图标列表视图（SHELLDLL_DefView → SysListView32）收/放。
    /// </summary>
    public static bool ToggleDesktopIcons()
    {
        var list = DesktopListView();
        if (list == IntPtr.Zero)
        {
            ConfigStore.Log("快捷键：找不到桌面图标列表，桌面图标没切成");
            return false;
        }

        var visible = Native.IsWindowVisible(list);
        Native.ShowWindow(list, visible ? Native.SW_HIDE : Native.SW_SHOW);
        ConfigStore.Log($"快捷键：{(visible ? "隐藏" : "显示")}桌面图标");

        // 记住这次选择：关机前藏着，下次开机就还是藏着的
        try
        {
            App.Cfg.Desktop.IconsHidden = visible;
            ConfigStore.Save(App.Cfg);
        }
        catch (Exception ex) { ConfigStore.Log("桌面图标状态没记住：" + ex.Message); }

        return true;
    }

    /// <summary>显式设置系统桌面图标是否可见（桌面接管/恢复用）；返回是否成功</summary>
    public static bool SetDesktopIconsVisible(bool visible)
    {
        try
        {
            var list = DesktopListView();
            if (list == IntPtr.Zero) return false;
            Native.ShowWindow(list, visible ? Native.SW_SHOW : Native.SW_HIDE);
            return true;
        }
        catch { return false; }
    }

    /// <summary>系统桌面图标当前是否可见（自检/诊断用）</summary>
    public static bool DesktopIconsVisible()
    {
        try
        {
            var list = DesktopListView();
            return list != IntPtr.Zero && Native.IsWindowVisible(list);
        }
        catch { return false; }
    }

    /// <summary>桌面图标所在的 SysListView32（Win10/11 可能在 Progman 或某个 WorkerW 下面）</summary>
    private static IntPtr DesktopListView()
    {
        var progman = Native.FindWindow("Progman", null);
        var defView = progman == IntPtr.Zero
            ? IntPtr.Zero
            : Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);

        if (defView == IntPtr.Zero)
        {
            EnumWindows((h, _) =>
            {
                if (ClassOf(h) != "WorkerW") return true;
                var dv = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (dv != IntPtr.Zero) { defView = dv; return false; }
                return true;
            }, IntPtr.Zero);
        }

        if (defView == IntPtr.Zero) return IntPtr.Zero;
        return Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
    }

    /// <summary>切换常驻 / 纯隐藏；自动识别开启时由 TaskbarGuard 判定为无效</summary>
    public static bool ToggleTaskbar()
    {
        TaskbarGuard.ToggleResidentHidden();
        return true;
    }

    // ---------------- 解析 / 格式化 ----------------

    /// <summary>把 "Ctrl+Alt+D" 解析成 RegisterHotKey 需要的修饰键 + 虚拟键码</summary>
    public static bool TryParse(string text, out uint mods, out uint vk, out string error)
    {
        mods = 0;
        vk = 0;
        error = null;

        if (string.IsNullOrWhiteSpace(text)) { error = "未设置"; return false; }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) { error = "至少要一个修饰键（Ctrl / Alt / Shift / Win）加一个按键"; return false; }

        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl":
                case "control": mods |= Native.MOD_CONTROL; break;
                case "alt": mods |= Native.MOD_ALT; break;
                case "shift": mods |= Native.MOD_SHIFT; break;
                case "win":
                case "windows": mods |= Native.MOD_WIN; break;
                default: error = $"看不懂修饰键「{parts[i]}」"; return false;
            }
        }

        var key = parts[^1];
        if (!TryParseKey(key, out var wpfKey)) { error = $"看不懂按键「{key}」"; return false; }
        vk = (uint)KeyInterop.VirtualKeyFromKey(wpfKey);
        if (vk == 0) { error = $"看不懂按键「{key}」"; return false; }
        return true;
    }

    private static bool TryParseKey(string token, out Key key)
    {
        key = Key.None;
        if (token.Length == 1 && char.IsDigit(token[0]))
        {
            key = Key.D0 + (token[0] - '0');
            return true;
        }
        if (token.Length == 1) token = token.ToUpperInvariant();
        if (Enum.TryParse(token, true, out key) && key != Key.None) return true;
        return false;
    }

    /// <summary>按键事件转成 "Ctrl+Alt+D" 这种文本（只按修饰键返回 null）</summary>
    public static string Format(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return null;

        var sb = new StringBuilder();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) sb.Append("Ctrl+");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) sb.Append("Alt+");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) sb.Append("Shift+");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) sb.Append("Win+");

        var name = key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            Key.Space => "Space",
            Key.Escape => "Esc",
            Key.Delete => "Delete",
            Key.Back => "Back",
            Key.Enter => "Enter",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            _ => key.ToString()
        };
        return sb.Append(name).ToString();
    }

    // ---------------- P/Invoke ----------------

    private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc cb, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);

    private static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(256);
        var n = GetClassName(h, sb, sb.Capacity);
        return n <= 0 ? "" : sb.ToString();
    }
}
