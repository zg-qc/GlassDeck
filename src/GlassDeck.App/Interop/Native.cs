using System.Runtime.InteropServices;

namespace GlassDeck.Interop;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SIZE { public int cx, cy; public SIZE(int w, int h) { cx = w; cy = h; } }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>WM_WINDOWPOSCHANGING 的载荷：改 hwndInsertAfter 就能决定这次改动落到哪一层</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    internal const int WM_WINDOWPOSCHANGING = 0x0046;
    internal const int WM_ACTIVATE = 0x0006;

    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("kernel32.dll")] internal static extern bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);
    [DllImport("kernel32.dll")] internal static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] internal static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr hObject);

    // ---- 直接从 DIB 读像素（保留 alpha，避免图标边缘发黑）----
    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors0;
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern int GetObject(IntPtr h, int c, ref BITMAP pv);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] internal static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] internal static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")]
    internal static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines,
        byte[] bits, ref BITMAPINFO bmi, uint usage);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("psapi.dll")] internal static extern bool EmptyWorkingSet(IntPtr hProcess);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] internal static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hWnd);
    internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("user32.dll")] internal static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    /// <summary>取某块显示器的 DPI：面板还没搬过去时用它换算物理尺寸，不能拿窗口当前 DPI 凑</summary>
    [DllImport("Shcore.dll")] internal static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);
    internal const uint MONITOR_DEFAULTTONEAREST = 2;
    internal const int MDT_EFFECTIVE_DPI = 0;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] internal static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    // ---- 全屏判定 / 键盘钩子 ----
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentProcessId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder sb, int max);

    internal delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")]
    internal static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr GetModuleHandle(string lpModuleName);

    // ---- 独立线程跑键盘钩子所需的消息循环 ----
    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        public IntPtr hwnd;
        public int message;
        public IntPtr wParam;
        public IntPtr lParam;
        public int time;
        public int ptX;
        public int ptY;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, int wMsgFilterMin, int wMsgFilterMax);
    [DllImport("user32.dll")]
    internal static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr DispatchMessage(ref MSG lpMsg);

    internal const int WH_KEYBOARD_LL = 13;
    internal const int WM_KEYDOWN = 0x0100;
    internal const int WM_KEYUP = 0x0101;
    internal const int WM_SYSKEYDOWN = 0x0104;
    internal const int WM_SYSKEYUP = 0x0105;
    internal const int VK_LWIN = 0x5B;
    internal const int VK_RWIN = 0x5C;
    internal const int VK_ESCAPE = 0x1B;

    /// <summary>发一个按键（dwFlags=0 按下，2 松开）：收起任务栏后用它把开始菜单关掉</summary>
    [DllImport("user32.dll")]
    internal static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    internal static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    internal static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
    /// <summary>压到 Z 序最底：永远不盖住任何程序窗口</summary>
    internal static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
    internal const uint SWP_NOSIZE = 0x0001;
    internal const uint SWP_NOMOVE = 0x0002;
    internal const uint SWP_NOZORDER = 0x0004;
    internal const uint SWP_NOACTIVATE = 0x0010;
    /// <summary>跨进程挪窗口时投递给目标线程，不阻塞 UI 线程（目标程序卡死时也不会把 Dock 拖住）</summary>
    internal const uint SWP_ASYNCWINDOWPOS = 0x4000;
    internal const uint SWP_HIDEWINDOW = 0x0080;
    internal const uint SWP_SHOWWINDOW = 0x0040;
    internal const int WM_CONTEXTMENU = 0x007B;

    internal const int GWL_EXSTYLE = -20;
    internal const int GWL_STYLE = -16;
    internal const long WS_SYSMENU = 0x00080000L;
    internal const long WS_MINIMIZEBOX = 0x00020000L;
    internal const long WS_MAXIMIZEBOX = 0x00010000L;
    internal const long WS_CAPTION = 0x00C00000L;
    internal const int SW_RESTORE = 9;
    /// <summary>点击不激活：窗口不会因为被点而冒到前面，也不抢焦点</summary>
    internal const int WS_EX_NOACTIVATE = 0x08000000;

    internal const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;
    internal const int SW_SHOWNOACTIVATE = 4;
    internal const int SW_HIDE = 0;
    internal const int SW_SHOW = 5;
    /// <summary>显示窗口但不激活：恢复任务栏时避免抢焦点并强制 XAML 岛重排</summary>
    internal const int SW_SHOWNA = 8;

    // ---- 系统工作区（任务栏藏起来以后要把主屏工作区临时扩满，否则最大化窗口底下留一条缝）----
    internal const uint SPI_GETWORKAREA = 0x0030;
    internal const uint SPI_SETWORKAREA = 0x002F;
    /// <summary>改完广播 WM_SETTINGCHANGE。只在“还原”时用：扩满时广播会立刻被资源管理器按任务栏重新算回去</summary>
    internal const uint SPIF_SENDCHANGE = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);

    [DllImport("user32.dll")] internal static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
    [DllImport("user32.dll")] internal static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("gdi32.dll")] internal static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
    /// <summary>取窗口当前区域：0=NULLREGION（整窗可见）1=SIMPLEREGION 2=COMPLEXREGION 3=ERROR</summary>
    [DllImport("user32.dll")] internal static extern int GetWindowRgn(IntPtr hWnd, IntPtr hRgn);
    /// <summary>取区域外接矩形，返回 0 表示空区域（等价于整窗被裁没了）</summary>
    [DllImport("gdi32.dll")] internal static extern int GetRgnBox(IntPtr hRgn, out RECT lprc);
    internal const uint RDW_INVALIDATE = 0x0001;
    internal const uint RDW_UPDATENOW = 0x0100;
    internal const uint RDW_ALLCHILDREN = 0x0080;

    // ---- 热键 / 桌面图标 / 任务栏 ----
    internal const uint WM_COMMAND = 0x0111;
    internal const int WM_HOTKEY = 0x0312;
    internal const uint MOD_ALT = 0x0001;
    internal const uint MOD_CONTROL = 0x0002;
    internal const uint MOD_SHIFT = 0x0004;
    internal const uint MOD_WIN = 0x0008;
    /// <summary>发给 Progman 的"切换桌面图标"命令号</summary>
    internal const int DESKTOP_ICONS_TOGGLE = 0x7402;

    // ---- Shell 图标（可拿到 256px 真图标，含 UWP）----
    [Flags]
    internal enum SIIGBF : uint
    {
        NONE = 0,
        BIGGERSIZEOK = 0x1,
        MEMORYONLY = 0x2,
        ICONONLY = 0x4,
        THUMBNAILONLY = 0x8,
        INCACHEONLY = 0x10,
        CROPTOSQUARE = 0x20,
        WIDETHUMBNAILS = 0x40,
        ICONBACKGROUND = 0x80,
        SCALEUP = 0x100
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    internal static extern void SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path,
        IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    /// <summary>文件里一共有几个图标资源（-1 = 不是可读文件）；0 表示这 exe 压根没塞图标</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern int ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, int count);

    /// <summary>按指定像素从 exe/dll 里取图标（比 Shell 给的 32px 放大更清楚）。
    /// 注意：别用 PrivateExtractIcons，它在 shell32 里只有序数导出、按名字找不到。</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern int SHDefExtractIconW(string file, int index, uint flags,
        out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIconSize);

    /// <summary>清空回收站（flags=0 时由系统弹确认框与进度条）。返回 0 表示成功。</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern int SHEmptyRecycleBin(IntPtr hwnd, string rootPath, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon,
        int cx, int cy, int istep, IntPtr hbr, uint flags);

    internal const uint DI_NORMAL = 0x0003;

    /// <summary>当前系统 CPU 忙率（0~1），只读一次系统计数器，开销可忽略</summary>
    internal static double CpuBusyRatio(out long idleDelta, out long totalDelta)
    {
        idleDelta = 0; totalDelta = 0;
        long i1, k1, u1, i2, k2, u2;
        if (!GetSystemTimes(out i1, out k1, out u1)) return 1;
        Thread.Sleep(500);
        if (!GetSystemTimes(out i2, out k2, out u2)) return 1;
        idleDelta = i2 - i1;
        totalDelta = (k2 - k1) + (u2 - u1);
        if (totalDelta <= 0) return 1;
        return 1.0 - (double)idleDelta / totalDelta;
    }
}
