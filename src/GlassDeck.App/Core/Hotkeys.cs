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
    /// <summary>Win 是否正被按住、按下的时刻、期间有没有按别的键（组合键）</summary>
    private static volatile bool _winDown;
    private static DateTime _winDownAt = DateTime.MinValue;
    private static volatile bool _winComboUsed;
    /// <summary>这一次 Win 键被 Dock 接管了（系统没收到，也就不会弹开始菜单）</summary>
    private static volatile bool _winOwned;
    /// <summary>接管期间为了组合键，已经替系统补发过一次 Win 按下</summary>
    private static volatile bool _winPatched;
    /// <summary>低层键盘钩子看到的键带 INJECTED 标记就一律放行，避免自己补发的键又被自己吞掉</summary>
    private const int LLKHF_INJECTED = 0x10;
    /// <summary>我们自己补发、还没经过钩子的键数量（只放行这些，别人的重映射工具发来的键照常处理）</summary>
    private static int _selfInject;

    /// <summary>补发一个按键：先记账再发，钩子里看到这条注入键就直接放行</summary>
    public static void InjectKey(byte vk, bool up)
    {
        Interlocked.Increment(ref _selfInject);
        Native.keybd_event(vk, 0, (uint)(up ? 2 : 0), UIntPtr.Zero);
    }
    /// <summary>轻点上限：按住超过这个时长就当作没按，不切任务栏（按住 Win 常是组合键或误触）</summary>
    private const int WinHoldMaxMs = 350;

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

    /// <summary>
    /// 低层键盘钩子必须跑在自己的线程上，不能挂在 UI 线程。
    /// 挂在 UI 线程时，Dock 重绘、图标缓存刷新、壁纸快照这些活儿会把消息泵堵住，
    /// 钩子回调排队超过系统 LowLevelHooksTimeout，Windows 就把这一次按键丢掉不通知，
    /// 结果就是“第一下 Win 没反应、第二下才动”。钩子线程只负责收键转发，不碰 UI、不写日志。
    /// </summary>
    private static void InstallKeyboardHook()
    {
        if (_hookThread != null) return;
        _hookThread = new Thread(HookThreadMain)
        {
            IsBackground = true,
            Name = "GlassDeck.WinKeyHook"
        };
        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();
    }

    private static Thread _hookThread;

    private static void HookThreadMain()
    {
        try
        {
            _lowLevelProc = OnLowLevelKey;
            var hMod = Marshal.GetHINSTANCE(typeof(Hotkeys).Module);
            _keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _lowLevelProc, hMod, 0);
            ConfigStore.Log(_keyHook == IntPtr.Zero
                ? "快捷键：Win 键观察钩子安装失败（错误码 " + Marshal.GetLastWin32Error() + "）"
                : "快捷键：Win 键观察钩子已安装（独立线程）");
            if (_keyHook == IntPtr.Zero) return;
        }
        catch (Exception ex)
        {
            ConfigStore.Log("快捷键：Win 键观察钩子异常：" + ex.Message);
            return;
        }

        // 钩子线程必须自己抽消息，否则钩子一个键也收不到
        while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
        // 走到这里说明消息泵断了（GetMessage 返回 0 或 -1），钩子已经在系统那边失效，
        // 后面按 Win 就完全没有反应——必须写进日志，别再让这种静默失效看起来像“按键被吞”
        ConfigStore.Log($"快捷键：Win 键钩子线程已退出（GetMessage 结束，最后一次错误码 {Marshal.GetLastWin32Error()}），需要重启 GlassDeck");
        if (_keyHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
    }

    /// <summary>是否有按键真的进了钩子（诊断用）：钩子线程只加计数，不做 IO</summary>
    public static int WinPressSeq { get; private set; }

    private static IntPtr OnLowLevelKey(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // 钩子回调里出异常会把钩子线程带崩（系统那边就再也不通知了），所以整段兜住
        try
        {
            return OnLowLevelKeyCore(nCode, wParam, lParam);
        }
        catch (Exception ex)
        {
            if (_hookErrors++ < 20) ConfigStore.Log("快捷键：Win 键钩子回调异常：" + ex.Message);
            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }
    }

    private static int _hookErrors;
    private static int _hookDbg;

    /// <summary>把“Win 键按了一下”甩到 UI 线程：钩子回调必须毫秒级返回，否则钩子会被系统摘掉</summary>
    private static void RaisePressedOnUi()
    {
        var handler = WinKeyPressed;
        if (handler == null) return;
        var app = System.Windows.Application.Current;
        if (app == null) return;
        app.Dispatcher.BeginInvoke(new Action(() =>
        {
            try { handler(); } catch { /* 订阅者异常不影响钩子线程 */ }
        }));
    }

    private static IntPtr OnLowLevelKeyCore(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);

        var vk = Marshal.ReadInt32(lParam);
        var flags = Marshal.ReadInt32(lParam, 8);
        var down = wParam == (IntPtr)Native.WM_KEYDOWN || wParam == (IntPtr)Native.WM_SYSKEYDOWN;
        var up = wParam == (IntPtr)Native.WM_KEYUP || wParam == (IntPtr)Native.WM_SYSKEYUP;

        // 自己补发的键必须原样放行，否则会自己吞自己
        if ((flags & LLKHF_INJECTED) != 0 && Interlocked.CompareExchange(ref _selfInject, 0, 0) > 0)
        {
            Interlocked.Decrement(ref _selfInject);
            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        if (vk is Native.VK_LWIN or Native.VK_RWIN)
        {
            if (down)
            {
                // 按住 Win 会一直发自动重复的 KEYDOWN，这里只在第一次按下时记时间，重复一律不理
                if (!_winDown)
                {
                    _winDown = true;
                    _winComboUsed = false;
                    _winDownAt = DateTime.UtcNow;
                    // 只在“收起”这一路接管 Win：任务栏此刻露着，说明这次轻点是要把它收起来，
                    // 那就把这次 Win 整个吞掉，系统根本收不到，开始菜单一次都不弹。
                    // 任务栏藏着时这次是“唤出”，开始菜单要照常弹出来，所以原样放行给系统。
                    // 这里只读缓存——在钩子回调里做窗口查询会超时，钩子会被系统悄悄摘掉。
                    _winOwned = TaskbarGuard.CachedWinOwned && TaskbarGuard.CachedTrayVisible;
                    // 每次新的 Win 按下都让上一轮“收起后盯开始面板”的盯梢立刻失效：
                    // 不然上一轮的 1 秒盯梢还没结束就按了唤出，会把这次刚弹出来的开始菜单关掉（闪一下又缩回去）
                    TaskbarGuard.CancelStartSurfaceCloser();
                }
                // 归 Dock 管的时候连自动重复一起吞：系统从头到尾没收到这次 Win 按下，
                // 所以它不会弹开始菜单，也就不会有“先弹出来再被关掉”的闪一下
                return _winOwned ? (IntPtr)1 : Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
            }

            if (up && _winDown)
            {
                // 判定放在松手这一刻：轻点才算“按了一下”，按住超过 WinHoldMaxMs 视为没按。
                var hold = (DateTime.UtcNow - _winDownAt).TotalMilliseconds;
                _winDown = false;
                var owned = _winOwned;
                _winOwned = false;
                var patched = _winPatched;
                _winPatched = false;

                // 组合键那一路替系统补发过 Win 按下，这里补回抬起，把系统键状态对齐
                if (patched)
                    InjectKey((byte)Native.VK_LWIN, true);

                // 松手判定：轻点才算按了一下，按住超过 WinHoldMaxMs 视为没按；
                // 期间按过别的键（Win+E 之类）只让系统处理组合键，不翻任务栏
                if (!_winComboUsed && hold <= WinHoldMaxMs)
                {
                    WinPressSeq++;
                    // 千万不能在钩子回调里同步干活：显隐任务栏 + 写日志一旦超过系统的
                    // LowLevelHooksTimeout，Windows 会把整个钩子摘掉，之后按 Win 就彻底没反应。
                    // 这里只把活儿甩给 UI 线程，钩子立刻返回。
                    RaisePressedOnUi();
                }

                // 接管的那一路（收起）连抬起一起吞掉：系统没收到按下、也没收到抬起，
                // 开始菜单不会弹；唤出那一路原样交给系统，开始菜单照常弹出来
                return owned ? (IntPtr)1 : Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
            }

            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        if (down && _winDown)
        {
            _winComboUsed = true;   // Win + 某键：当组合键处理，松手时不要翻任务栏
            // 接管期间系统还不知道 Win 正被按住，得先把 Win 按下补给系统，组合键才认；
            // 键序上补发的按下会排在这次按键之前进队列，Win+E 这类照旧有效
            if (_winOwned && !_winPatched)
            {
                _winPatched = true;
                InjectKey((byte)Native.VK_LWIN, false);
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
