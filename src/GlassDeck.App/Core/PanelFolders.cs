using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 面板里的文件夹（安卓风格方块）：就是把同一分组里的几个图标收在一起显示。
/// 成员一律存 Identity，归属始终跟着分组的实际生效分组走，换组即自动移出。
/// </summary>
public static class PanelFolders
{
    public static AppFolder Find(Settings cfg, string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        return (cfg.Folders ?? new List<AppFolder>())
            .FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>这个应用现在属于哪个文件夹（只认"它当前所在分组"里的文件夹）</summary>
    public static AppFolder FolderOf(Settings cfg, AppEntry app)
    {
        if (app == null || cfg.Folders == null || cfg.Folders.Count == 0) return null;
        var id = app.Identity;
        if (string.IsNullOrEmpty(id)) return null;
        var group = AppGrouper.GroupOf(cfg, app);
        foreach (var f in cfg.Folders)
        {
            if (!string.Equals(f.Group, group, StringComparison.OrdinalIgnoreCase)) continue;
            if (f.Members != null && f.Members.Any(m => string.Equals(m, id, StringComparison.OrdinalIgnoreCase)))
                return f;
        }
        return null;
    }

    /// <summary>把一批图标收成一个文件夹；它们会被一并归到 group（跨组选中的情况也能成立）</summary>
    public static AppFolder Create(Settings cfg, IEnumerable<AppEntry> apps, string group, string name, int cols = 3, bool manual = false)
    {
        cfg.Folders ??= new List<AppFolder>();
        var members = new List<string>();
        foreach (var a in apps)
        {
            var id = a.Identity;
            if (string.IsNullOrEmpty(id)) continue;
            if (members.Any(m => string.Equals(m, id, StringComparison.OrdinalIgnoreCase))) continue;

            // 先把已有的文件夹关系解开，免得一个图标同时挂在两个文件夹里
            foreach (var old in cfg.Folders)
                old.Members?.RemoveAll(m => string.Equals(m, id, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(group)) AppGrouper.SetGroup(cfg, a, group);
            members.Add(id);
        }

        var folder = new AppFolder
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 12),
            Name = string.IsNullOrWhiteSpace(name) ? "框栏" : name.Trim(),
            Group = string.IsNullOrWhiteSpace(group) ? AppGrouper.Ungrouped : group,
            Members = members,
            Cols = Math.Max(1, Math.Min(6, cols)),
            Manual = manual
        };
        cfg.Folders.Add(folder);
        return folder;
    }

    public static void Dissolve(Settings cfg, AppFolder folder)
    {
        cfg.Folders?.Remove(folder);      // 图标原样留在原分组，只是不再打包显示
    }

    public static void Rename(Settings cfg, AppFolder folder, string name)
    {
        if (folder == null || string.IsNullOrWhiteSpace(name)) return;
        folder.Name = name.Trim();
    }

    /// <summary>把文件夹名跟着分组改名走（分组改名后文件夹不能掉到不存在的组里）</summary>
    public static void RenameGroup(Settings cfg, string oldName, string newName)
    {
        foreach (var f in cfg.Folders ?? new List<AppFolder>())
            if (string.Equals(f.Group, oldName, StringComparison.OrdinalIgnoreCase))
                f.Group = newName;
    }

    /// <summary>清掉已经不属于本组 / 已被删掉的成员；不足两个成员的文件夹自动解散</summary>
    public static void Prune(Settings cfg)
    {
        if (cfg.Folders == null || cfg.Folders.Count == 0) return;
        foreach (var f in cfg.Folders.ToList())
        {
            f.Members ??= new List<string>();
            var valid = new List<string>();
            foreach (var id in f.Members)
            {
                if (valid.Any(m => string.Equals(m, id, StringComparison.OrdinalIgnoreCase))) continue;
                var app = cfg.Apps.FirstOrDefault(a => string.Equals(a.Identity, id, StringComparison.OrdinalIgnoreCase));
                if (app == null) continue;
                if (!string.Equals(AppGrouper.GroupOf(cfg, app), f.Group, StringComparison.OrdinalIgnoreCase)) continue;
                valid.Add(id);
            }
            f.Members = valid;
            // 手工建的框允许空着（等用户往里拖图标），其余不足两个成员的自动解散
            if (f.Members.Count < 2 && !f.Manual) cfg.Folders.Remove(f);
        }
    }

    /// <summary>
    /// 老配置里的默认名「文件夹 / 文件夹 2…」统一改成「框栏 / 框栏 2…」。
    /// 只改自动生成的那几个名字，用户自己起过名字的框一律不动。
    /// </summary>
    public static bool MigrateLegacyNames(Settings cfg)
    {
        var changed = false;
        foreach (var f in cfg.Folders ?? new List<AppFolder>())
        {
            var n = f.Name ?? "";
            if (string.Equals(n, "文件夹", StringComparison.Ordinal)) { f.Name = "框栏"; changed = true; continue; }

            const string prefix = "文件夹 ";
            if (n.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(n.Substring(prefix.Length), out var num) && num >= 2)
            {
                f.Name = "框栏 " + num;
                changed = true;
            }
        }
        return changed;
    }
}
