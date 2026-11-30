namespace GlassDeck.Core;

/// <summary>
/// 版本号比较。必须是逐段数字比大小：字符串比大小会把 "1.10.0" 判成小于 "1.9.0"，
/// 这是旧实现的一个真 bug（用户升级到 1.10 反而提示"已是最新"）。
/// 约定：允许前导 v、允许 1~4 段、忽略后面的 -beta/+build 之类后缀。
/// </summary>
public static class SemVer
{
    /// <summary>取数字段；非法返回 null</summary>
    public static int[] Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        // 去掉 -beta.1 / +build 这类后缀
        var cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0) s = s[..cut];

        var parts = s.Split('.');
        if (parts.Length == 0 || parts.Length > 4) return null;

        var nums = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var p = parts[i].Trim();
            if (p.Length == 0 || p.Length > 9) return null;
            foreach (var c in p)
                if (c < '0' || c > '9') return null;
            nums[i] = int.Parse(p);
        }
        return nums;
    }

    /// <summary>a &gt; b 返回正数，相等返回 0，a &lt; b 返回负数。非法版本号退回字符串比较。</summary>
    public static int Compare(string a, string b)
    {
        var pa = Parse(a);
        var pb = Parse(b);
        if (pa == null || pb == null)
            return string.CompareOrdinal((a ?? "").Trim(), (b ?? "").Trim());

        var len = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < len; i++)
        {
            var x = i < pa.Length ? pa[i] : 0;
            var y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x > y ? 1 : -1;
        }
        return 0;
    }

    /// <summary>1.0.0.0 → 1.0.0（最少保留三段，避免显示成"当前 1"）</summary>
    public static string Normalize(string text)
    {
        var p = Parse(text);
        if (p == null) return (text ?? "").Trim();
        var last = p.Length - 1;
        while (last > 2 && p[last] == 0) last--;
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i <= last; i++)
        {
            if (i > 0) sb.Append('.');
            sb.Append(p[i]);
        }
        return sb.ToString();
    }
}
