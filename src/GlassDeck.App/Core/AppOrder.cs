using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 手工顺序：Dock 的固定项顺序、主界面图标顺序。
/// 都用 Identity 列表存，重装/重扫不会丢（同名同路径的 identity 稳定）。
/// </summary>
public static class AppOrder
{
    /// <summary>Dock 里应显示的固定项（按手工顺序，未排序的接在后面）</summary>
    public static List<AppEntry> PinnedOrdered(Settings cfg)
    {
        var pinned = cfg.Apps.Where(a => a.Pinned).ToList();
        var map = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in pinned)
        {
            if (string.IsNullOrEmpty(a.Identity)) continue;
            map[a.Identity] = a;
        }

        var result = new List<AppEntry>();
        foreach (var id in cfg.DockOrder ?? new List<string>())
        {
            if (map.TryGetValue(id, out var app))
            {
                result.Add(app);
                map.Remove(id);
            }
        }
        // 顺序表里没有的（新固定 / 扫描新增）按原有顺序排在后面
        foreach (var a in pinned)
        {
            if (!string.IsNullOrEmpty(a.Identity) && map.Remove(a.Identity)) result.Add(a);
        }
        return result;
    }

    /// <summary>把当前固定项的实际顺序写回配置（首次拖动前对齐一次）</summary>
    public static void SyncDockOrder(Settings cfg)
    {
        cfg.DockOrder = PinnedOrdered(cfg).Select(a => a.Identity).ToList();
    }

    /// <summary>Dock 内移动，返回新下标；index 为插入位置（0..count）</summary>
    public static void MoveInDock(Settings cfg, string identity, int index)
    {
        SyncDockOrder(cfg);
        var order = cfg.DockOrder;
        var from = order.FindIndex(x => string.Equals(x, identity, StringComparison.OrdinalIgnoreCase));
        if (from >= 0)
        {
            order.RemoveAt(from);
            if (from < index) index--;   // 移除后下标左移
        }
        index = Math.Clamp(index, 0, order.Count);
        order.Insert(index, identity);
    }

    /// <summary>
    /// 把还没进顺序表的图标按传入顺序补到末尾。面板每次重建时都调一次，
    /// 保证顺序表 = 界面上看到的全部图标：不然"拖到某个图标后面"会因为锚点不在表里，
    /// 被 append 到表的末尾，看起来像"跑到第三个去了"。
    /// </summary>
    public static void EnsureOrder(Settings cfg, IEnumerable<string> visibleOrder)
    {
        var order = cfg.PanelOrder ??= new List<string>();
        var known = new HashSet<string>(order.Where(x => !string.IsNullOrEmpty(x)), StringComparer.OrdinalIgnoreCase);
        foreach (var id in visibleOrder)
        {
            if (string.IsNullOrEmpty(id)) continue;
            if (known.Add(id)) order.Add(id);
        }
    }

    /// <summary>主界面列表排序：有手工顺序的按顺序，没有的排在后面并保持原相对次序</summary>
    public static List<AppEntry> SortForPanel(Settings cfg, List<AppEntry> list)
    {
        var order = cfg.PanelOrder ?? new List<string>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < order.Count; i++)
        {
            if (string.IsNullOrEmpty(order[i])) continue;
            index[order[i]] = i;
        }

        var ordered = list.Where(a => index.ContainsKey(a.Identity))
            .OrderBy(a => index[a.Identity])
            .ToList();
        var rest = list.Where(a => !index.ContainsKey(a.Identity)).ToList();
        return ordered.Concat(rest).ToList();
    }

    /// <summary>
    /// 主界面内把 dragged 挪到 target 前面（target 为 null 则挪到最后）。
    /// currentOrder 是"当前界面上实际看到的顺序"，首次拖动时用它兜底，
    /// 保证没被拖动的图标一个都不移位。
    /// </summary>
    public static void MoveInPanel(Settings cfg, string draggedId, string targetId, IEnumerable<string> currentOrder)
    {
        var order = cfg.PanelOrder ??= new List<string>();
        if (order.Count == 0)
            order.AddRange(currentOrder);

        order.RemoveAll(x => x == null || string.Equals(x, draggedId, StringComparison.OrdinalIgnoreCase));
        if (targetId == null)
        {
            order.Add(draggedId);
            return;
        }
        var to = order.FindIndex(x => string.Equals(x, targetId, StringComparison.OrdinalIgnoreCase));
        if (to < 0) order.Add(draggedId);
        else order.Insert(to, draggedId);
    }
}
