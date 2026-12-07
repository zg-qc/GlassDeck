using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace GlassDeck.Core;

/// <summary>
/// 访问 GitHub 时的 DNS 兜底。
///
/// 背景：国内加速器/代理软件经常把 C:\Windows\System32\drivers\etc\hosts 改成
/// "127.0.0.1 github.com" 这类记录，软件一退出，DNS 就指向本机，更新检查必然"积极拒绝"。
/// 这里给 SocketsHttpHandler 换一条连接路径：先按正常 DNS 解析，只用公网地址；
/// 解析失败、只拿到回环/内网地址、或者连不上，就改用内置的 GitHub 真实 IP 逐个试。
/// TLS 仍然按原域名做 SNI 与证书校验，所以不会比正常访问更不安全。
/// </summary>
public static class GitHubNet
{
    /// <summary>内置的 GitHub 各站点 IP（2026-12 实测可用，按优先级排列）</summary>
    private static readonly Dictionary<string, string[]> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        // 20.247.x 与 140.82.114.x 在国内容易被重置/超时，排在后面兜底
        ["github.com"] = new[] { "140.82.112.3", "140.82.113.3", "20.247.166.64", "140.82.114.3" },
        ["api.github.com"] = new[] { "20.205.243.168", "20.205.243.166" },
        ["uploads.github.com"] = new[] { "20.205.243.161" },
        ["codeload.github.com"] = new[] { "20.205.243.165" },
        ["objects.githubusercontent.com"] = new[] { "185.199.108.133", "185.199.109.133", "185.199.110.133", "185.199.111.133" },
        ["release-assets.githubusercontent.com"] = new[] { "185.199.108.133", "185.199.109.133", "185.199.110.133", "185.199.111.133" },
        ["raw.githubusercontent.com"] = new[] { "185.199.108.133", "185.199.109.133", "185.199.110.133", "185.199.111.133" },
        ["gist.githubusercontent.com"] = new[] { "185.199.108.133", "185.199.109.133" },
        ["avatars.githubusercontent.com"] = new[] { "185.199.108.133", "185.199.109.133" }
    };

    private static readonly object LogLock = new();
    private static readonly HashSet<string> Logged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>默认的连接超时（整体，够把所有候选 IP 试一遍）</summary>
    private static readonly TimeSpan PerIpTimeout = TimeSpan.FromSeconds(3);

    /// <summary>同一个域名连续重试时轮换起始 IP：某个 IP 连上了却被重置，下一次换一个</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Rotation =
        new(StringComparer.OrdinalIgnoreCase);

    public static SocketsHttpHandler CreateHandler()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(16),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        handler.ConnectCallback = ConnectAsync;
        return handler;
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext ctx, CancellationToken ct)
    {
        var host = ctx.DnsEndPoint.Host;
        var port = ctx.DnsEndPoint.Port;

        IPAddress[] usable = Array.Empty<IPAddress>();
        string dnsNote = "";
        try
        {
            var all = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            usable = all.Where(Usable).Distinct().ToArray();
            if (usable.Length == 0 && all.Length > 0)
                dnsNote = "DNS 只返回了不可用地址（" + string.Join("、", all.Select(a => a.ToString())) + "）";
        }
        catch (Exception ex)
        {
            dnsNote = "DNS 解析失败（" + ex.Message + "）";
        }

        var candidates = new List<IPAddress>(usable);
        var fromFallback = new HashSet<IPAddress>();
        if (Known.TryGetValue(host, out var fallbacks))
        {
            foreach (var s in fallbacks)
            {
                if (!IPAddress.TryParse(s, out var ip)) continue;
                if (candidates.Contains(ip)) continue;
                candidates.Add(ip);
                fromFallback.Add(ip);
            }
        }

        if (candidates.Count == 0)
            throw new IOException($"连不上 {host}：没有可用地址，也没有内置的 IP 兜底。");

        var failed = new List<string>();
        // 每次重连都换一个起点：某个 IP 能连上但 TLS 被重置时，下一轮自然会落到别的 IP
        var offset = Rotation.AddOrUpdate(host, 0, (_, v) => v + 1) % candidates.Count;
        var ordered = candidates.Skip(offset).Concat(candidates.Take(offset));
        foreach (var ip in ordered)
        {
            Socket? sock = null;
            try
            {
                sock = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(PerIpTimeout);
                await sock.ConnectAsync(new IPEndPoint(ip, port), timeout.Token).ConfigureAwait(false);

                Note(host, fromFallback.Contains(ip)
                    ? $"DNS 兜底 → {ip}" + (dnsNote.Length > 0 ? "（" + dnsNote + "）" : "")
                    : $"DNS 正常 → {ip}");
                return new NetworkStream(sock, ownsSocket: true);
            }
            catch (Exception ex)
            {
                failed.Add(ip + "（" + ex.GetType().Name + "）");
                try { sock?.Dispose(); } catch { /* 连接失败时的释放不用管 */ }
            }
        }

        throw new IOException($"连不上 {host}，试过：{string.Join("、", failed)}");
    }

    /// <summary>只认公网地址：回环（127.0.0.1 / ::1）、内网段、链路本地一律不算</summary>
    private static bool Usable(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return false;
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return false;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0 || b[0] == 127 || b[0] >= 224) return false;   // 本网/回环/组播与保留
            if (b[0] == 169 && b[1] == 254) return false;                // 链路本地
            if (b[0] == 10) return false;                                 // 10/8
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;    // 172.16/12
            if (b[0] == 192 && b[1] == 168) return false;                 // 192.168/16
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return false;
            return true;
        }

        return false;
    }

    /// <summary>同一个域名只记一次日志，免得每次下载都刷屏</summary>
    private static void Note(string host, string detail)
    {
        lock (LogLock)
        {
            if (!Logged.Add(host + "|" + detail)) return;
        }
        ConfigStore.Log("网络：" + host + " " + detail);
    }
}