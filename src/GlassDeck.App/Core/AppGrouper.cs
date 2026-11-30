using System.IO;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 自动分组：读 data\AppGroups.tsv 的词库，按应用名字判定属于哪个组。
/// 手工归类（GroupOverrides）优先于词库，拖到某个分组胶囊上就会写一条 override。
/// </summary>
public static class AppGrouper
{
    public const string Ungrouped = "未分组";

    private sealed class Rule
    {
        public string Group;
        public string Alias;    // 已小写
        public bool Exact;
    }

    private static List<Rule> _rules = new();
    private static DateTime _stamp = DateTime.MinValue;

    public static string DataDir
    {
        get
        {
            // D:\GlassDeck\userdata -> D:\GlassDeck\data
            var parent = Path.GetDirectoryName(ConfigStore.RootDir);
            if (parent != null)
            {
                var p = Path.Combine(parent, "data");
                if (Directory.Exists(p)) return p;
            }
            return Path.Combine(AppContext.BaseDirectory, "data");
        }
    }

    private static List<Rule> LoadRules()
    {
        var path = Path.Combine(DataDir, "AppGroups.tsv");
        try
        {
            if (!File.Exists(path)) return new List<Rule>();
            var stamp = File.GetLastWriteTimeUtc(path);
            if (stamp == _stamp && _rules.Count > 0) return _rules;

            var rules = new List<Rule>();
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                var parts = line.Split('\t');
                if (parts.Length < 3) continue;
                var group = parts[0].Trim();
                var kind = parts[1].Trim().ToLowerInvariant();
                foreach (var alias in parts[2].Split('|'))
                {
                    var a = alias.Trim();
                    if (a.Length == 0) continue;
                    rules.Add(new Rule { Group = group, Alias = a.ToLowerInvariant(), Exact = kind == "exact" });
                }
            }
            // exact 优先，同类型里长别名优先（避免"steam"被"steamcommunity"之类吃掉）
            rules = rules
                .OrderByDescending(r => r.Exact)
                .ThenByDescending(r => r.Alias.Length)
                .ToList();

            _rules = rules;
            _stamp = stamp;
            return rules;
        }
        catch
        {
            return _rules;
        }
    }

    /// <summary>按词库判定（不看手工归类）</summary>
    public static string AutoGroup(AppEntry app)
    {
        // 桌面上没有图标的东西（内置系统工具、开始菜单、商店应用）统统归「系统工具」，
        // 「全部」就干净地只留用户自己摆在桌面上的图标
        if (!string.Equals(app.Source, "desktop", StringComparison.OrdinalIgnoreCase))
            return AppScanner.GroupSystem;

        // 网页快捷方式（.url）先看协议：steam:// / epicgames:// 一律算游戏
        var byShortcut = ShortcutGroup(app);
        if (byShortcut != null) return byShortcut;

        // 普通文件与文件夹按类型归档：文档 / 图片 / 音频 / 视频 / 压缩包 / 程序 / 文件夹
        var byType = FileTypeGroup(app);
        if (byType != null) return byType;

        // 名字、快捷方式文件名、目标 exe 名都参与匹配：
        // 桌面上很多 .lnk 名字被改过，但文件名/目标仍是原始程序名
        var rules = LoadRules();
        if (rules.Count == 0) return Ungrouped;

        foreach (var raw in Candidates(app))
        {
            var lower = raw.ToLowerInvariant();
            if (lower.Length == 0) continue;
            foreach (var r in rules)
            {
                if (r.Exact)
                {
                    if (lower == r.Alias) return r.Group;
                }
                else if (lower.Contains(r.Alias))
                {
                    return r.Group;
                }
            }
        }
        return Ungrouped;
    }

    // .url 文件读一次按 (路径, 修改时间) 缓存，面板反复打开不做重复 IO
    private static readonly Dictionary<string, (DateTime stamp, string group)> _shortcutCache = new(StringComparer.OrdinalIgnoreCase);

    private static string ShortcutGroup(AppEntry app)
    {
        var path = app.Path;
        if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) return null;

        try
        {
            if (!File.Exists(path)) return null;
            var stamp = File.GetLastWriteTimeUtc(path);
            if (_shortcutCache.TryGetValue(path, out var hit) && hit.stamp == stamp) return hit.group;

            var text = File.ReadAllText(path);
            string group = null;
            if (text.IndexOf("steam://", StringComparison.OrdinalIgnoreCase) >= 0) group = "游戏";
            else if (text.IndexOf("epicgames://", StringComparison.OrdinalIgnoreCase) >= 0) group = "游戏";
            else if (text.IndexOf("uplay://", StringComparison.OrdinalIgnoreCase) >= 0) group = "游戏";

            _shortcutCache[path] = (stamp, group);
            return group;
        }
        catch
        {
            return null;
        }
    }

    // 文件类型 → 分组。桌面上随便什么文件都能进面板，总得有个地方放
    private static readonly Dictionary<string, string> ExtGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        [".doc"] = "文档", [".docx"] = "文档", [".pdf"] = "文档", [".txt"] = "文档",
        [".md"] = "文档", [".rtf"] = "文档", [".odt"] = "文档", [".wps"] = "文档",
        [".xls"] = "文档", [".xlsx"] = "文档", [".csv"] = "文档", [".ppt"] = "文档",
        [".pptx"] = "文档", [".epub"] = "文档", [".chm"] = "文档",

        [".png"] = "图片", [".jpg"] = "图片", [".jpeg"] = "图片", [".gif"] = "图片",
        [".bmp"] = "图片", [".webp"] = "图片", [".svg"] = "图片", [".ico"] = "图片",
        [".tif"] = "图片", [".tiff"] = "图片", [".psd"] = "图片", [".heic"] = "图片",

        [".mp3"] = "音频", [".wav"] = "音频", [".flac"] = "音频", [".aac"] = "音频",
        [".m4a"] = "音频", [".ogg"] = "音频", [".wma"] = "音频",

        [".mp4"] = "视频", [".mkv"] = "视频", [".avi"] = "视频", [".mov"] = "视频",
        [".wmv"] = "视频", [".flv"] = "视频", [".webm"] = "视频", [".ts"] = "视频",

        [".zip"] = "压缩包", [".rar"] = "压缩包", [".7z"] = "压缩包", [".tar"] = "压缩包",
        [".gz"] = "压缩包", [".iso"] = "压缩包",

        [".exe"] = "程序", [".msi"] = "程序", [".bat"] = "程序", [".cmd"] = "程序",
        [".ps1"] = "程序", [".vbs"] = "程序", [".jar"] = "程序",
        [".apk"] = "程序", [".appx"] = "程序", [".msix"] = "程序",
    };

    private static string FileTypeGroup(AppEntry app)
    {
        var path = app.Path;
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (Directory.Exists(path)) return "文件夹";

            var ext = Path.GetExtension(path).ToLowerInvariant();
            // 快捷方式交给词库按名字归类，别被当成普通文件
            if (ext is ".lnk" or ".url") return null;
            if (!File.Exists(path)) return null;
            if (ExtGroups.TryGetValue(ext, out var group)) return group;
            return "其他文件";
        }
        catch
        {
            return null;
        }
    }

    private static IEnumerable<string> Candidates(AppEntry app)
    {
        var name = (app.Name ?? "").Trim();
        if (name.Length > 0) yield return name;

        foreach (var p in new[] { app.Path, app.LaunchTarget })
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            string leaf;
            try { leaf = Path.GetFileNameWithoutExtension(p); }
            catch { continue; }
            if (string.IsNullOrWhiteSpace(leaf)) continue;
            yield return leaf;
        }
    }

    /// <summary>实际生效的分组：手工归类 > 词库；被删掉的组一律回"未分组"</summary>
    public static string GroupOf(Settings cfg, AppEntry app)
    {
        var id = app.Identity;
        if (!string.IsNullOrEmpty(id) && cfg.GroupOverrides != null && cfg.GroupOverrides.TryGetValue(id, out var manual))
        {
            if (!string.IsNullOrWhiteSpace(manual)) return manual;
        }

        var auto = AutoGroup(app);
        if (IsRemoved(cfg, auto)) return Ungrouped;
        return auto;
    }

    public static bool IsRemoved(Settings cfg, string group)
    {
        if (string.IsNullOrWhiteSpace(group) || cfg.RemovedGroups == null) return false;
        return cfg.RemovedGroups.Any(x => string.Equals(x, group, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>手工归类；group 传 null/空表示"恢复自动判定"</summary>
    public static void SetGroup(Settings cfg, AppEntry app, string group)
    {
        cfg.GroupOverrides ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var id = app.Identity;
        if (string.IsNullOrEmpty(id)) return;

        if (string.IsNullOrWhiteSpace(group))
        {
            cfg.GroupOverrides.Remove(id);
            return;
        }
        cfg.GroupOverrides[id] = group.Trim();
        EnsureGroup(cfg, group.Trim());
    }

    public static void EnsureGroup(Settings cfg, string group)
    {
        cfg.Groups ??= new List<string>();
        if (string.IsNullOrWhiteSpace(group)) return;
        var g = group.Trim();
        if (string.Equals(g, AppScanner.GroupSystem, StringComparison.OrdinalIgnoreCase)) return;
        if (string.Equals(g, Ungrouped, StringComparison.OrdinalIgnoreCase)) return;

        // 手工新建同名组 = 把它从"已删除"里捞回来
        if (cfg.RemovedGroups != null)
            cfg.RemovedGroups.RemoveAll(x => string.Equals(x, g, StringComparison.OrdinalIgnoreCase));

        if (!cfg.Groups.Any(x => string.Equals(x, g, StringComparison.OrdinalIgnoreCase)))
            cfg.Groups.Add(g);
    }

    /// <summary>删除分组：记住"已删除"（防止词库又把它生出来），组内图标一律落到「未分组」</summary>
    public static void RemoveGroup(Settings cfg, string group)
    {
        if (string.IsNullOrWhiteSpace(group)) return;
        var g = group.Trim();
        if (string.Equals(g, AppScanner.GroupSystem, StringComparison.OrdinalIgnoreCase)) return;   // 系统工具不可删
        if (string.Equals(g, Ungrouped, StringComparison.OrdinalIgnoreCase)) return;               // 未分组不可删

        cfg.Groups?.RemoveAll(x => string.Equals(x, g, StringComparison.OrdinalIgnoreCase));
        cfg.RemovedGroups ??= new List<string>();
        if (!IsRemoved(cfg, g)) cfg.RemovedGroups.Add(g);

        if (cfg.GroupOverrides != null)
        {
            // 不能直接把 override 删掉了事：删掉会掉回词库自动判定，
            // 于是"游戏"里的图标跑到"影音"、"学习"里，把别的分组也搅乱。
            // 这里显式钉成「未分组」——只影响本组成员，其他分组纹丝不动。
            foreach (var key in cfg.GroupOverrides
                         .Where(kv => string.Equals(kv.Value, g, StringComparison.OrdinalIgnoreCase))
                         .Select(kv => kv.Key).ToList())
                cfg.GroupOverrides[key] = Ungrouped;
        }
    }

    /// <summary>「系统工具」也是一个可以挪位置的胶囊：保证它在分组顺序表里有个位置（默认排在最前）</summary>
    public static void EnsureSystemChip(Settings cfg)
    {
        cfg.Groups ??= new List<string>();
        if (cfg.Groups.Any(x => string.Equals(x, AppScanner.GroupSystem, StringComparison.OrdinalIgnoreCase)))
            return;
        cfg.Groups.Insert(0, AppScanner.GroupSystem);
    }

    /// <summary>把某组挪到 before 组前面；before 为 null 表示挪到最后</summary>
    public static void MoveGroup(Settings cfg, string group, string before)
    {
        cfg.Groups ??= new List<string>();
        // 拖到自己身上：保持原样（否则先删后找不到锚点，会被当成"挪到最后"）
        if (before != null && string.Equals(before, group, StringComparison.OrdinalIgnoreCase)) return;

        var from = cfg.Groups.FindIndex(x => string.Equals(x, group, StringComparison.OrdinalIgnoreCase));
        if (from < 0) return;
        var name = cfg.Groups[from];
        cfg.Groups.RemoveAt(from);

        if (before == null)
        {
            cfg.Groups.Add(name);
            return;
        }
        var to = cfg.Groups.FindIndex(x => string.Equals(x, before, StringComparison.OrdinalIgnoreCase));
        if (to < 0) cfg.Groups.Add(name);
        else cfg.Groups.Insert(to, name);
    }

    /// <summary>把词库自动判出来的组也登记进 cfg.Groups，保证胶囊顺序稳定</summary>
    public static void SyncGroups(Settings cfg)
    {
        cfg.Groups ??= new List<string>();
        foreach (var app in cfg.Apps)
        {
            var g = AutoGroup(app);
            if (g == Ungrouped || g == AppScanner.GroupSystem) continue;
            if (IsRemoved(cfg, g)) continue;
            EnsureGroup(cfg, g);
        }
        // 手工归到自定义组的也要登记
        foreach (var g in (cfg.GroupOverrides ?? new Dictionary<string, string>()).Values) EnsureGroup(cfg, g);
    }
}
