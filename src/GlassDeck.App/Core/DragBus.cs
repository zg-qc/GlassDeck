using System.IO;
using System.Windows;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 同一个进程内的拖拽载荷。拖拽只在 App 内部发生，用静态字段传数据最省事，
/// DataObject 里再放一份 identity 只是为了兼容系统其它拖放目标。
/// </summary>
internal static class DragBus
{
    public const string Format = "GlassDeck.AppEntry.v1";
    public const string GroupFormat = "GlassDeck.AppGroup.v1";
    public const string FolderFormat = "GlassDeck.AppFolder.v1";

    public static AppEntry App { get; set; }
    /// <summary>一次拖多个（框选后整体拖进分组时用），App 始终是列表里的第一个</summary>
    public static List<AppEntry> Apps { get; set; }
    /// <summary>拖拽来源：dock / panel</summary>
    public static string Source { get; set; }
    /// <summary>正在拖的分组名（拖动分组胶囊调顺序时用）</summary>
    public static string Group { get; set; }
    /// <summary>正在拖的文件夹 Id（拖动"框住的那一块"换位置时用）</summary>
    public static string Folder { get; set; }
    /// <summary>拖的图标原本待在哪个文件夹里（拖出框 = 移出文件夹）</summary>
    public static string FromFolder { get; set; }

    public static void Begin(AppEntry app, string source)
    {
        App = app;
        Apps = new List<AppEntry> { app };
        Source = source;
        Group = null;
        Folder = null;
        FromFolder = null;
    }

    /// <summary>拖一整批（框选结果），列表里第一个当主元素</summary>
    public static void BeginMany(IEnumerable<AppEntry> apps, string source)
    {
        var list = apps?.Where(a => a != null).ToList();
        if (list == null || list.Count == 0) return;
        Apps = list;
        App = list[0];
        Source = source;
        Group = null;
        Folder = null;
        FromFolder = null;
    }

    /// <summary>拖整个文件夹（框住的那一块）</summary>
    public static void BeginFolder(string folderId)
    {
        App = null;
        Apps = null;
        Source = "folder";
        Group = null;
        Folder = folderId;
        FromFolder = null;
    }

    /// <summary>当前这一拖涉及的全部应用（至少含 App）</summary>
    public static List<AppEntry> All
    {
        get
        {
            if (Apps != null && Apps.Count > 0) return Apps;
            return App == null ? new List<AppEntry>() : new List<AppEntry> { App };
        }
    }

    public static void BeginGroup(string group)
    {
        App = null;
        Apps = null;
        Source = "group";
        Group = group;
        Folder = null;
        FromFolder = null;
    }

    public static void End()
    {
        App = null;
        Apps = null;
        Source = null;
        Group = null;
        Folder = null;
        FromFolder = null;
    }

    public static DataObject Build()
    {
        var data = new DataObject();
        data.SetData(Format, App?.Identity ?? "");
        data.SetData(DataFormats.Text,
            Apps != null && Apps.Count > 1 ? $"{Apps.Count} 个应用" : (App?.Name ?? ""));
        AttachFiles(data);
        return data;
    }

    /// <summary>
    /// 把真实路径挂进 FileDrop：这样同一个图标既能拖到资源管理器/桌面（复制文件），
    /// 也能拖进别的程序（以文件方式打开）。只挂磁盘上真存在的路径，UWP/开始菜单条目跳过。
    /// </summary>
    private static void AttachFiles(DataObject data)
    {
        var paths = All
            .Select(a => a?.Path)
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0) return;

        data.SetData(DataFormats.FileDrop, paths);

        // 默认给"复制"：拖到同盘目录时资源管理器默认是移动，容易把用户的文件搬走。
        // 想移动的话按住 Shift 拖即可。
        try
        {
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1))); // DROPEFFECT_COPY
        }
        catch { }
    }

    public static DataObject BuildFolder(string folderId)
    {
        var data = new DataObject();
        data.SetData(FolderFormat, folderId ?? "");
        data.SetData(DataFormats.Text, "文件夹");
        return data;
    }

    public static DataObject BuildGroup(string group)
    {
        var data = new DataObject();
        data.SetData(GroupFormat, group ?? "");
        data.SetData(DataFormats.Text, group ?? "");
        return data;
    }
}
