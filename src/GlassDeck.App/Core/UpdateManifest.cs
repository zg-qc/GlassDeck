using System.Text.Json;

namespace GlassDeck.Core;

public class UpdateFile
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

/// <summary>
/// update.json 的模型。兼容第一版清单（只有 version / packageUrl / sha256），
/// 新清单用 urls[] 放多镜像，未来要做增量时用 files[]。
/// </summary>
public class UpdateManifest
{
    public string Version { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public string Notes { get; set; } = "";
    public string MinimumVersion { get; set; } = "";
    public bool Mandatory { get; set; }

    /// <summary>包地址（多个镜像，按顺序回落）</summary>
    public List<string> Urls { get; set; } = new();
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";

    /// <summary>逐文件哈希（暂未用于增量，仅用作发布端自检）</summary>
    public List<UpdateFile> Files { get; set; } = new();

    /// <summary>清单原始文本，更新时原样放进暂存目录，方便事后排查</summary>
    public string RawJson { get; set; } = "";

    /// <summary>清单自身的地址（本机路径或 http），用于把清单里的相对包地址解析成绝对地址</summary>
    public string BaseLocation { get; set; } = "";

    /// <summary>解析失败返回 null（版本号缺失或格式不对都算失败）</summary>
    public static UpdateManifest Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch { return null; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var root = doc.RootElement;

            var m = new UpdateManifest { RawJson = json };
            m.Version = Str(root, "version");
            m.PublishedAt = Str(root, "publishedAt");
            m.Notes = PlainNotes(Str(root, "notes"));
            m.MinimumVersion = Str(root, "minimumVersion");
            m.Mandatory = Bool(root, "mandatory");

            m.Sha256 = Str(root, "sha256");
            m.Size = Long(root, "size");

            // package 也可以写成对象：{ "urls": [...], "size": ..., "sha256": ... }
            if (root.TryGetProperty("package", out var pkg) && pkg.ValueKind == JsonValueKind.Object)
            {
                if (m.Sha256.Length == 0) m.Sha256 = Str(pkg, "sha256");
                if (m.Size <= 0) m.Size = Long(pkg, "size");
                AddUrls(m.Urls, pkg, "urls");
                var one = Str(pkg, "url");
                if (one.Length > 0) m.Urls.Add(one);
            }

            AddUrls(m.Urls, root, "urls");
            var single = Str(root, "packageUrl");   // 旧版字段
            if (single.Length > 0) m.Urls.Add(single);

            // 去重 + 去空
            var clean = new List<string>();
            foreach (var u in m.Urls)
            {
                var t = (u ?? "").Trim();
                if (t.Length == 0) continue;
                if (clean.Contains(t)) continue;
                clean.Add(t);
            }
            m.Urls = clean;

            if (root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in files.EnumerateArray())
                {
                    if (f.ValueKind != JsonValueKind.Object) continue;
                    var path = Str(f, "path");
                    if (path.Length == 0) continue;
                    m.Files.Add(new UpdateFile
                    {
                        Path = path,
                        Size = Long(f, "size"),
                        Sha256 = Str(f, "sha256")
                    });
                }
            }

            if (!SemVer.Parse(m.Version).Any()) return null;
            return m;
        }
    }

    /// <summary>
    /// 发布说明是从 Releases 正文抄来的 Markdown，弹窗里没法渲染 #、**、- 这些符号，
    /// 直接显示会满屏星号。这里统一压成纯文本：标题去井号、列表换成「· 」、去掉强调标记。
    /// </summary>
    private static string PlainNotes(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";

        var sb = new System.Text.StringBuilder();
        foreach (var raw in s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.TrimEnd();
            var t = line.TrimStart();

            if (t.StartsWith("#"))
            {
                t = t.TrimStart('#').Trim();
                if (t.Length == 0) { sb.AppendLine(); continue; }
            }
            else if (t.StartsWith("- ") || t.StartsWith("* ") || t.StartsWith("+ "))
            {
                t = "· " + t.Substring(2).Trim();
            }

            t = t.Replace("**", "").Replace("__", "").Replace("`", "").Replace("~~", "").TrimEnd();
            sb.AppendLine(t);
        }

        // 连续空行压成一个，末尾空行去掉
        var text = sb.ToString();
        while (text.Contains("\n\n\n")) text = text.Replace("\n\n\n", "\n\n");
        return text.Trim();
    }

    private static string Str(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return "";
        return v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";
    }

    private static long Long(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt64(out var n) ? n : 0;
        if (v.ValueKind == JsonValueKind.String) return long.TryParse(v.GetString(), out var n) ? n : 0;
        return 0;
    }

    private static bool Bool(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return false;
        return v.ValueKind == JsonValueKind.True;
    }

    private static void AddUrls(List<string> into, JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var arr)) return;
        if (arr.ValueKind == JsonValueKind.String)
        {
            into.Add(arr.GetString() ?? "");
            return;
        }
        if (arr.ValueKind != JsonValueKind.Array) return;
        foreach (var item in arr.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String) into.Add(item.GetString() ?? "");
    }
}
