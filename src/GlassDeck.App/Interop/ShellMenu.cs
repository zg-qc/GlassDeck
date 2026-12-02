using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace GlassDeck.Interop
{
    /// <summary>
    /// Windows 原生右键菜单（IContextMenu）。
    /// 目的：让文件/文件夹的右键回到系统原装那一套（打开方式、发送到、属性、兼容性、固定到…），
    /// 同时把 GlassDeck 自己的几项插到菜单最上面，而不是自己重画一份菜单。
    /// </summary>
    internal static class ShellMenu
    {
        /// <summary>要插到原生菜单顶部的自有项</summary>
        public sealed class OwnItem
        {
            public string Text = "";
            public Action? Click;
            public bool Separator;
            /// <summary>true 时在它前面补一条分隔线（只在不是第一项时生效）</summary>
            public bool BeginGroup;
        }

        private const uint CMF_NORMAL = 0x00000000;
        private const uint CMF_EXTENDEDVERBS = 0x00000100;

        private const uint TPM_LEFTALIGN = 0x0000;
        private const uint TPM_TOPALIGN = 0x0000;
        private const uint TPM_RETURNCMD = 0x0100;
        private const uint TPM_RIGHTBUTTON = 0x0002;

        private const uint MF_STRING = 0x0000;
        private const uint MF_SEPARATOR = 0x0800;
        private const uint MF_BYPOSITION = 0x0400;
        private const uint MF_GRAYED = 0x0001;

        private const int ID_FIRST = 1;          // 系统命令 id 从这里开始
        private const int ID_LAST = 0x6FFF;      // 系统命令 id 上限
        private const int OWN_BASE = 0x7001;     // 自有项 id 从这里开始（避开系统区间）

        /// <summary>
        /// 为单个文件/文件夹弹原生右键菜单，自有项插在最上面。
        /// 返回 false 表示没弹出来（error 里有原因），调用方应回退到自己的 WPF 菜单。
        /// </summary>
        public static bool ShowForPath(IntPtr owner, string path, int screenX, int screenY,
                                       IList<OwnItem> own, out string error)
        {
            error = "";
            if (owner == IntPtr.Zero) { error = "窗口句柄为空"; return false; }
            if (string.IsNullOrWhiteSpace(path)) { error = "路径为空"; return false; }

            IntPtr pidl = IntPtr.Zero;
            IntPtr childPidl = IntPtr.Zero;
            IntPtr menu = IntPtr.Zero;
            object? folderObj = null;
            object? cmObj = null;
            HwndSource? src = null;
            HwndSourceHook? hook = null;

            try
            {
                var hr = SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out _);
                if (hr != 0 || pidl == IntPtr.Zero)
                {
                    error = "SHParseDisplayName 失败 hr=0x" + hr.ToString("X8");
                    return false;
                }

                var iidFolder = typeof(IShellFolder).GUID;
                SHBindToParent(pidl, ref iidFolder, out var folderPtr, out childPidl);
                if (folderPtr == IntPtr.Zero) { error = "拿不到 IShellFolder"; return false; }
                folderObj = Marshal.GetObjectForIUnknown(folderPtr);
                if (folderObj is not IShellFolder folder) { error = "IShellFolder 接口转换失败"; return false; }

                var iidMenu = typeof(IContextMenu).GUID;
                folder.GetUIObjectOf(owner, 1, ref childPidl, ref iidMenu, IntPtr.Zero, out var cmPtr);
                if (cmPtr == IntPtr.Zero) { error = "拿不到 IContextMenu"; return false; }
                cmObj = Marshal.GetObjectForIUnknown(cmPtr);

                var cm = (IContextMenu)cmObj;
                menu = CreatePopupMenu();
                if (menu == IntPtr.Zero) { error = "CreatePopupMenu 失败"; return false; }

                var added = cm.QueryContextMenu(menu, 0, ID_FIRST, ID_LAST, CMF_NORMAL | CMF_EXTENDEDVERBS);
                if (added < 0) { error = "QueryContextMenu 失败 0x" + added.ToString("X8"); return false; }

                var ids = InsertOwnItems(menu, own);

                // 子菜单/自绘项要靠 IContextMenu2/3 处理，否则会空白
                var cm2 = cmObj as IContextMenu2;
                var cm3 = cmObj as IContextMenu3;
                if (cm2 != null || cm3 != null)
                {
                    src = HwndSource.FromHwnd(owner);
                    if (src != null)
                    {
                        hook = (IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                        {
                            // WM_INITMENUPOPUP / WM_DRAWITEM / WM_MEASUREITEM
                            if (msg == 0x0117 || msg == 0x002B || msg == 0x002C)
                            {
                                if (cm2 != null) { cm2.HandleMenuMsg(msg, w, l); handled = true; }
                                return IntPtr.Zero;
                            }
                            // WM_MENUCHAR
                            if (msg == 0x0120)
                            {
                                if (cm3 != null) { cm3.HandleMenuMsg2(msg, w, l, out _); handled = true; }
                                return IntPtr.Zero;
                            }
                            return IntPtr.Zero;
                        };
                        src.AddHook(hook);
                    }
                }

                var cmd = TrackPopupMenuEx(menu,
                    TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_LEFTALIGN | TPM_TOPALIGN,
                    screenX, screenY, owner, IntPtr.Zero);

                if (cmd > 0)
                {
                    if (ids.TryGetValue(cmd, out var ownItem))
                    {
                        // 自有项：等菜单收干净再执行，避免在菜单消息循环里弹 WPF 对话框
                        var act = ownItem.Click;
                        if (act != null)
                            System.Windows.Application.Current?.Dispatcher.BeginInvoke(
                                new Action(() => { try { act(); } catch (Exception ex) { Core.ConfigStore.Log("原生菜单：自有项执行失败 " + ex.Message); } }),
                                System.Windows.Threading.DispatcherPriority.Background);
                    }
                    else
                    {
                        var info = new CMINVOKECOMMANDINFO
                        {
                            cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                            fMask = 0,
                            hwnd = owner,
                            lpVerb = (IntPtr)(cmd - ID_FIRST),   // 系统命令用偏移，不是 id
                            lpParameters = IntPtr.Zero,
                            lpDirectory = IntPtr.Zero,
                            nShow = 1,                            // SW_SHOWNORMAL
                            dwHotKey = IntPtr.Zero,
                            hIcon = IntPtr.Zero
                        };
                        cm.InvokeCommand(ref info);
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                Core.ConfigStore.Log("原生菜单：弹出失败 " + ex);
                return false;
            }
            finally
            {
                try { if (hook != null && src != null) src.RemoveHook(hook); } catch { }
                try { if (menu != IntPtr.Zero) DestroyMenu(menu); } catch { }
                try { if (cmObj != null && Marshal.IsComObject(cmObj)) Marshal.ReleaseComObject(cmObj); } catch { }
                try { if (folderObj != null && Marshal.IsComObject(folderObj)) Marshal.ReleaseComObject(folderObj); } catch { }
                try { if (pidl != IntPtr.Zero) ILFree(pidl); } catch { }
            }
        }

        /// <summary>
        /// 把自有项整组追加到菜单末尾（前面补一条分隔线），返回 id → 项 的映射。
        /// 放在最下面：既不打乱系统项的老位置，用户也能固定在同一处找到我们这几项。
        /// </summary>
        private static Dictionary<int, OwnItem> InsertOwnItems(IntPtr menu, IList<OwnItem> own)
        {
            var map = new Dictionary<int, OwnItem>();
            if (own == null || own.Count == 0) return map;

            var pos = Math.Max(0, GetMenuItemCount(menu));

            // 与系统项之间隔一条线；菜单本来是空的话就不加
            if (pos > 0)
            {
                InsertMenu(menu, (uint)pos, MF_BYPOSITION | MF_SEPARATOR, UIntPtr.Zero, null);
                pos++;
            }

            foreach (var it in own)
            {
                if (it == null) continue;

                if (it.Separator) continue;   // 自有项之间不要再拆开，保持一整组

                var id = OWN_BASE + map.Count;
                InsertMenu(menu, (uint)pos, MF_BYPOSITION | MF_STRING, (UIntPtr)(uint)id, it.Text);
                map[id] = it;
                pos++;
            }

            return map;
        }

        /// <summary>
        /// 诊断/自检：只构建菜单并统计项数，不弹出来。用来确认 COM 链路和插入都正常。
        /// </summary>
        public static string Probe(string path, IList<OwnItem> own)
        {
            IntPtr pidl = IntPtr.Zero, childPidl = IntPtr.Zero, menu = IntPtr.Zero;
            object? folderObj = null, cmObj = null;
            try
            {
                var hr = SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out _);
                if (hr != 0 || pidl == IntPtr.Zero) return "SHParseDisplayName 失败 0x" + hr.ToString("X8");

                var iidFolder = typeof(IShellFolder).GUID;
                SHBindToParent(pidl, ref iidFolder, out var folderPtr, out childPidl);
                if (folderPtr == IntPtr.Zero) return "IShellFolder 为空";
                folderObj = Marshal.GetObjectForIUnknown(folderPtr);
                if (folderObj is not IShellFolder folder) return "IShellFolder 转换失败";

                var iidMenu = typeof(IContextMenu).GUID;
                folder.GetUIObjectOf(IntPtr.Zero, 1, ref childPidl, ref iidMenu, IntPtr.Zero, out var cmPtr);
                if (cmPtr == IntPtr.Zero) return "IContextMenu 为空";
                cmObj = Marshal.GetObjectForIUnknown(cmPtr);
                if (cmObj is not IContextMenu cm) return "IContextMenu 转换失败";

                menu = CreatePopupMenu();
                var added = cm.QueryContextMenu(menu, 0, ID_FIRST, ID_LAST, CMF_NORMAL);
                if (added < 0) return "QueryContextMenu 失败 0x" + added.ToString("X8");

                var count = GetMenuItemCount(menu);
                var ids = InsertOwnItems(menu, own);
                var count2 = GetMenuItemCount(menu);
                return $"系统菜单 {count} 项（QueryContextMenu 返回 {added}），末尾追加自有项 {ids.Count} 项后共 {count2} 项";
            }
            catch (Exception ex)
            {
                return ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                try { if (menu != IntPtr.Zero) DestroyMenu(menu); } catch { }
                try { if (cmObj != null && Marshal.IsComObject(cmObj)) Marshal.ReleaseComObject(cmObj); } catch { }
                try { if (folderObj != null && Marshal.IsComObject(folderObj)) Marshal.ReleaseComObject(folderObj); } catch { }
                try { if (pidl != IntPtr.Zero) ILFree(pidl); } catch { }
            }
        }

        // ---------------- COM / Win32 ----------------

        [StructLayout(LayoutKind.Sequential)]
        private struct CMINVOKECOMMANDINFO
        {
            public int cbSize;
            public int fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            public IntPtr lpParameters;
            public IntPtr lpDirectory;
            public int nShow;
            public IntPtr dwHotKey;
            public IntPtr hIcon;
        }

        [ComImport]
        [Guid("000214E6-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellFolder
        {
            void ParseDisplayName(IntPtr hwnd, IntPtr pbc,
                [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName,
                out uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);
            void EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);
            void BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            void BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
            void CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
            void GetAttributesOf(uint cidl, IntPtr apidl, ref uint rgfInOut);
            void GetUIObjectOf(IntPtr hwndOwner, uint cidl, ref IntPtr apidl,
                ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
            void GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);
            void SetNameOf(IntPtr hwnd, IntPtr pidl,
                [MarshalAs(UnmanagedType.LPWStr)] string pszName, uint uFlags, out IntPtr ppidlOut);
        }

        [ComImport]
        [Guid("000214E4-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, int idCmdFirst, int idCmdLast, uint uFlags);
            void InvokeCommand(ref CMINVOKECOMMANDINFO pici);
            void GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
        }

        // 注意：这两个接口故意不写 C# 继承，直接按完整 vtable 顺序声明，避免 QueryInterface 走错槽位
        [ComImport]
        [Guid("000214F4-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu2
        {
            [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, int idCmdFirst, int idCmdLast, uint uFlags);
            void InvokeCommand(ref CMINVOKECOMMANDINFO pici);
            void GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
            [PreserveSig] int HandleMenuMsg(int uMsg, IntPtr wParam, IntPtr lParam);
        }

        [ComImport]
        [Guid("BCFCE0A0-EC17-11d0-8D10-00A0C90F2719")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu3
        {
            [PreserveSig] int QueryContextMenu(IntPtr hMenu, uint indexMenu, int idCmdFirst, int idCmdLast, uint uFlags);
            void InvokeCommand(ref CMINVOKECOMMANDINFO pici);
            void GetCommandString(IntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
            [PreserveSig] int HandleMenuMsg(int uMsg, IntPtr wParam, IntPtr lParam);
            [PreserveSig] int HandleMenuMsg2(int uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);

        [DllImport("shell32.dll")]
        private static extern void ILFree(IntPtr pidl);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool InsertMenu(IntPtr hMenu, uint uPosition, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

        [DllImport("user32.dll")]
        private static extern int GetMenuItemCount(IntPtr hMenu);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);
    }
}
