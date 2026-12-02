using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 桌面层用到的文件操作：新建、重命名、删除到回收站、属性、粘贴、排序。
/// 全部走资源管理器的原生语义（回收站、属性对话框），不做"永久删除"。
/// </summary>
public static class ShellOps
{
    public static string DesktopDir => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    // ---------------- 新建 ----------------

    public static string NewFolder(string parent)
    {
        var dir = parent;
        var name = "新建文件夹";
        var i = 2;
        while (Directory.Exists(Path.Combine(dir, name)))
            name = "新建文件夹 (" + (i++) + ")";
        var full = Path.Combine(dir, name);
        Directory.CreateDirectory(full);
        return full;
    }

    public static string NewTextFile(string parent)
    {
        var name = "新建文本文档.txt";
        var i = 2;
        while (File.Exists(Path.Combine(parent, name)))
            name = "新建文本文档 (" + (i++) + ").txt";
        var full = Path.Combine(parent, name);
        File.WriteAllText(full, "");
        return full;
    }

    /// <summary>按目标文件夹的现有文件，给新名字补一个不冲突的后缀</summary>
    public static string UniqueName(string dir, string wanted)
    {
        var stem = Path.GetFileNameWithoutExtension(wanted);
        var ext = Path.GetExtension(wanted);
        if (string.IsNullOrWhiteSpace(stem)) stem = wanted;
        var name = stem + ext;
        var i = 2;
        while (File.Exists(Path.Combine(dir, name)) || Directory.Exists(Path.Combine(dir, name)))
            name = stem + " (" + (i++) + ")" + ext;
        return name;
    }

    // ---------------- 重命名 ----------------

    public static bool Rename(string path, string newName, out string error)
    {
        error = null;
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) { error = "这个项目已经不存在了"; return false; }
            var name = (newName ?? "").Trim();
            if (name.Length == 0) { error = "名字不能为空"; return false; }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { error = "名字里有不能用的字符"; return false; }

            var parent = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(parent)) { error = "找不到所在文件夹"; return false; }
            if (File.Exists(path)) if (!Path.HasExtension(name)) name += Path.GetExtension(path);

            var target = Path.Combine(parent, name);
            if (string.Equals(target, path, StringComparison.OrdinalIgnoreCase)) return true;
            if (File.Exists(target) || Directory.Exists(target)) { error = "同名的东西已经在了"; return false; }

            if (Directory.Exists(path)) Directory.Move(path, target);
            else File.Move(path, target);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    // ---------------- 删除到回收站 ----------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    public static bool DeleteToRecycleBin(string path, out string error)
    {
        error = null;
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) { error = "这个项目已经不存在了"; return false; }

            // SHFileOperation 要双空结尾的路径列表
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = path + "\0\0",
                fFlags = (ushort)(FOF_ALLOWUNDO | FOF_WANTNUKEWARNING)
            };
            var r = SHFileOperation(ref op);
            if (r != 0) { error = "删除失败（错误码 " + r + "）"; return false; }
            if (op.fAnyOperationsAborted) { error = "已取消"; return false; }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    // ---------------- 属性 ----------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ShellExecuteExW")]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    private const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;

    public static void ShowProperties(IntPtr owner, string path)
    {
        try
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                fMask = SEE_MASK_INVOKEIDLIST,
                hwnd = owner,
                lpVerb = "properties",
                lpFile = path,
                lpDirectory = Path.GetDirectoryName(path),
                nShow = 5
            };
            ShellExecuteEx(ref info);
        }
        catch (Exception ex) { ConfigStore.Log("打开属性失败：" + ex.Message); }
    }

    // ---------------- 粘贴 ----------------

    /// <summary>把剪贴板里的文件粘贴到桌面；返回粘贴出来的路径</summary>
    public static List<string> PasteFiles(string targetDir)
    {
        var result = new List<string>();
        try
        {
            if (!Clipboard.ContainsFileDropList()) return result;
            foreach (var src in Clipboard.GetFileDropList())
            {
                if (string.IsNullOrWhiteSpace(src)) continue;
                var isDir = Directory.Exists(src);
                if (!isDir && !File.Exists(src)) continue;

                var name = UniqueName(targetDir, Path.GetFileName(src));
                var dst = Path.Combine(targetDir, name);
                if (isDir) CopyDir(src, dst);
                else File.Copy(src, dst, false);
                result.Add(dst);
            }
        }
        catch (Exception ex) { ConfigStore.Log("粘贴失败：" + ex.Message); }
        return result;
    }

    /// <summary>把外部拖进来的文件收到桌面目录（重名自动加序号），返回落盘路径</summary>
    public static List<string> ImportFiles(string[] sources, string targetDir)
    {
        var result = new List<string>();
        foreach (var src in sources)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(src)) continue;
                var isDir = Directory.Exists(src);
                if (!isDir && !File.Exists(src)) continue;

                // 已经在桌面上了（用户）就别复制，直接归组
                if (string.Equals(Path.GetDirectoryName(src), targetDir, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(src);
                    continue;
                }

                var name = UniqueName(targetDir, Path.GetFileName(src));
                var dst = Path.Combine(targetDir, name);
                if (isDir) CopyDir(src, dst);
                else File.Copy(src, dst, false);
                result.Add(dst);
            }
            catch (Exception ex) { ConfigStore.Log("拖入文件失败：" + ex.Message); }
        }
        return result;
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), false);
        foreach (var d in Directory.GetDirectories(src))
            CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    // ---------------- 排序 ----------------

    public static List<AppEntry> Sort(List<AppEntry> list, string mode, List<string> manualOrder)
    {
        IEnumerable<AppEntry> q = mode switch
        {
            "type" => list.OrderBy(a => DirFirst(a)).ThenBy(a => Ext(a), StringComparer.CurrentCulture)
                          .ThenBy(a => a.Name, StringComparer.CurrentCulture),
            "size" => list.OrderByDescending(a => DirFirst(a)).ThenBy(a => Size(a))
                          .ThenBy(a => a.Name, StringComparer.CurrentCulture),
            "time" => list.OrderByDescending(a => Modified(a)).ThenBy(a => a.Name, StringComparer.CurrentCulture),
            _ => list.OrderBy(a => a.Name, StringComparer.CurrentCulture)
        };

        if (!string.Equals(mode, "manual", StringComparison.OrdinalIgnoreCase)) return q.ToList();

        // 手工顺序：先按存的顺序排，没记录过的接在后面（仍按名称）
        var pos = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < manualOrder.Count; i++) pos[manualOrder[i]] = i;
        return list
            .OrderBy(a => pos.TryGetValue(a.Identity, out var i) ? i : int.MaxValue)
            .ThenBy(a => a.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    private static int DirFirst(AppEntry a) => Directory.Exists(a.Path) ? 0 : 1;
    private static string Ext(AppEntry a) => Directory.Exists(a.Path) ? "" : Path.GetExtension(a.Path).ToLowerInvariant();

    private static long Size(AppEntry a)
    {
        try
        {
            if (Directory.Exists(a.Path)) return 0;
            return new FileInfo(a.Path).Length;
        }
        catch { return 0; }
    }

    private static DateTime Modified(AppEntry a)
    {
        try
        {
            if (Directory.Exists(a.Path)) return Directory.GetLastWriteTime(a.Path);
            if (File.Exists(a.Path)) return File.GetLastWriteTime(a.Path);
        }
        catch { }
        return DateTime.MinValue;
    }
}
