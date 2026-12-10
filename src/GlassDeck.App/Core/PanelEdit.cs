using System;
using System.Collections.Generic;
using System.Linq;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 主界面与底部栏共用的「改归属」动作：移入分组 / 从面板移除。
/// 两边的右键菜单都调这里，保证同一个动作在哪边长按都是同一个结果。
/// </summary>
internal static class PanelEdit
{
    /// <summary>「移入分组…」里列出来的目标分组（去掉系统工具与未分组）</summary>
    public static List<string> EditableGroups(Settings cfg)
        => (cfg.Groups ?? new List<string>())
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .Where(g => !string.Equals(g, AppScanner.GroupSystem, StringComparison.OrdinalIgnoreCase))
            .Where(g => !string.Equals(g, AppGrouper.Ungrouped, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>把一批图标挪进某个分组；group 传 null/空 = 恢复自动判定</summary>
    public static void AssignGroup(Settings cfg, IEnumerable<AppEntry> targets, string group)
    {
        var list = (targets ?? Enumerable.Empty<AppEntry>()).ToList();
        foreach (var a in list) AppGrouper.SetGroup(cfg, a, group);
        ConfigStore.Save(cfg);
        ConfigStore.Log($"分组：{list.Count} 个应用 → {(string.IsNullOrWhiteSpace(group) ? "自动判定" : group)}");
    }

    /// <summary>从面板移除记录：不动磁盘上的文件，也不卸载程序</summary>
    public static void RemoveApps(Settings cfg, IEnumerable<AppEntry> targets)
    {
        var list = (targets ?? Enumerable.Empty<AppEntry>()).ToList();
        if (list.Count == 0) return;

        foreach (var a in list)
        {
            cfg.Apps.Remove(a);
            cfg.DockOrder?.RemoveAll(x => string.Equals(x, a.Identity, StringComparison.OrdinalIgnoreCase));
            cfg.PanelOrder?.RemoveAll(x => string.Equals(x, a.Identity, StringComparison.OrdinalIgnoreCase));
            if (cfg.GroupOverrides != null && !string.IsNullOrEmpty(a.Identity))
                cfg.GroupOverrides.Remove(a.Identity);
        }

        ConfigStore.Save(cfg);
        ConfigStore.Log($"从面板移除：{list.Count} 个");
    }
}