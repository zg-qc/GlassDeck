using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GlassDeck.Core;

public enum UpdateFailKind
{
    None,
    BadSource,             // 更新源没填 / 格式不认识
    ManifestMissing,       // 源里没有 update.json（404）
    ManifestInvalid,       // 清单读不出来
    NoPackageUrl,          // 清单里没给包地址
    SourceUnreachable,     // 连不上源（网络/代理/DNS）
    HttpError,             // 源返回非 200
    DownloadFailed,        // 下载中断 / 所有镜像都失败
    HashMismatch,          // 包和清单里的 sha256 不符
    InsufficientSpace,     // 磁盘不够
    NoWritePermission,     // 程序目录不可写
    ExtractFailed,         // 解压失败
    UpdaterMissing,        // 缺 GlassDeck.Updater.exe
    UpdaterLaunchFailed,   // 更新器起不来
    PackageIncomplete      // 包里没有 GlassDeck.exe
}

/// <summary>更新链路上的失败：kind 决定提示，hint 是"用户该做什么"。</summary>
public class UpdateException : Exception
{
    public UpdateFailKind Kind { get; }
    public string Hint { get; }

    public UpdateException(UpdateFailKind kind, string message, string hint)
        : base(message)
    {
        Kind = kind;
        Hint = hint;
    }

    /// <summary>拼成给用户看的正文：发生了什么 + 你需要做什么</summary>
    public string UserText() => Hint.Length == 0
        ? Message
        : Message + "\n\n需要你做的：" + Hint;
}

public class UpdateCheck
{
    public bool HasUpdate;
    public string Current = "";
    public UpdateManifest Manifest;
    public UpdateFailKind Kind = UpdateFailKind.None;
    public string Detail = "";
    public string Hint = "";

    public bool Ok => Kind == UpdateFailKind.None;

    public string UserText()
    {
        if (Ok) return "";
        return Detail + (Hint.Length == 0 ? "" : "\n\n需要你做的：" + Hint);
    }
}

public class StageResult
{
    public string Version = "";
    public string StageDir = "";
    public string ZipPath = "";
}

/// <summary>
/// 检查 / 下载 / 校验 / 解包 一条链路。
/// 真正的文件替换交给 <c>GlassDeck.Updater.exe</c>——主程序正在运行，自己换不掉自己的 exe。
/// </summary>
public static class UpdateService
{
    private const string ManifestName = "update.json";
    private const string UpdaterName = "GlassDeck.Updater.exe";
    private const string ReadyName = "ready.json";

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    /// <summary>当前程序版本（取自程序集，不用配置里的 AppVersion，避免老的配置文件把版本号拖住）</summary>
    public static string CurrentVersion
    {
        get
        {
            try
            {
                var asm = typeof(UpdateService).Assembly;
                var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrWhiteSpace(info))
                {
                    var cut = info.IndexOfAny(new[] { '-', '+' });
                    return SemVer.Normalize(cut > 0 ? info[..cut] : info);
                }
                return SemVer.Normalize(asm.GetName().Version?.ToString() ?? "0.0.0");
            }
            catch { return "0.0.0"; }
        }
    }

    public static string AppDir
    {
        get
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path)) return Path.GetDirectoryName(path) ?? AppContext.BaseDirectory;
            return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        }
    }

    /// <summary>源可以是 目录 / update.json 路径 / http(s) 地址</summary>
    public static string ManifestLocation(string source)
    {
        var s = (source ?? "").Trim();
        if (s.Length == 0) return "";
        var isHttp = s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (isHttp)
            return s.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? s : s.TrimEnd('/') + "/" + ManifestName;
        return s.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? s
            : Path.Combine(s, ManifestName);
    }

    // ---------------- 1. 检查 ----------------

    public static UpdateCheck Check(string source)
    {
        var current = CurrentVersion;
        var result = new UpdateCheck { Current = current };

        var loc = ManifestLocation(source);
        if (loc.Length == 0)
        {
            result.Kind = UpdateFailKind.BadSource;
            result.Detail = "设置里的更新源是空的。";
            result.Hint = "打开 设置 → 更新，填一个目录或 https 地址（例如 https://github.com/zg-qc/GlassDeck/releases/latest/download）；" +
                          "先手动从 Releases 页下载新版本安装包覆盖安装也能解决。";
            return result;
        }

        string json;
        try
        {
            json = ReadManifestText(loc);
        }
        catch (UpdateException ex)
        {
            result.Kind = ex.Kind;
            result.Detail = ex.Message;
            result.Hint = ex.Hint;
            return result;
        }

        var manifest = UpdateManifest.Parse(json);
        if (manifest == null)
        {
            result.Kind = UpdateFailKind.ManifestInvalid;
            result.Detail = $"更新清单读不出来（{loc}）。version 字段缺失或不是数字版本号都会这样。";
            result.Hint = "这通常是发布端打错了清单：联系发布者重新上传 update.json；" +
                          "急用可以先去 Releases 页手动下载安装包。";
            return result;
        }

        result.Manifest = manifest;
        manifest.BaseLocation = loc;
        result.HasUpdate = SemVer.Compare(manifest.Version, current) > 0;
        if (result.HasUpdate && manifest.Urls.Count == 0)
        {
            result.Kind = UpdateFailKind.NoPackageUrl;
            result.Detail = $"发现新版本 {manifest.Version}，但清单里没有下载地址（urls/packageUrl 都为空）。";
            result.Hint = "联系发布者补上 update.json 的下载地址；或者先手动去 Releases 页下载安装包覆盖安装。";
            result.HasUpdate = false;
        }
        return result;
    }

    private static string ReadManifestText(string loc)
    {
        if (loc.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            loc.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, loc);
                req.Headers.TryAddWithoutValidation("User-Agent", "GlassDeck/" + CurrentVersion);
                req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var resp = Http.SendAsync(req, cts.Token).GetAwaiter().GetResult();
                if (resp.StatusCode == HttpStatusCode.NotFound)
                    throw new UpdateException(UpdateFailKind.ManifestMissing,
                        $"更新源里没有 {ManifestName}：{loc} 返回 404。",
                        "发布方可能还没上传这份清单。请在 Releases 页手动下载安装包覆盖安装，或稍后再点一次“检查更新”。");
                if (!resp.IsSuccessStatusCode)
                    throw new UpdateException(UpdateFailKind.HttpError,
                        $"更新源返回 HTTP {((int)resp.StatusCode)}：{loc}。",
                        "稍后重试；若一直如此，可能是发布方地址改了，把设置里的更新源换成 Releases 页给出的新地址。");
                using var reader = new StreamReader(resp.Content.ReadAsStream(), Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (UpdateException) { throw; }
            catch (TaskCanceledException)
            {
                throw new UpdateException(UpdateFailKind.SourceUnreachable,
                    $"连更新源超时（15 秒）：{loc}。",
                    "检查网络是否能打开这个地址（浏览器里试一次）；公司/校园网需要代理时先开代理；稍后重试。");
            }
            catch (HttpRequestException ex)
            {
                throw new UpdateException(UpdateFailKind.SourceUnreachable,
                    $"连不上更新源：{loc}\n（{ex.Message}）",
                    "检查网络、代理或防火墙；先用浏览器打开这个地址确认能访问，再回来重试。");
            }
        }

        if (!File.Exists(loc))
            throw new UpdateException(UpdateFailKind.ManifestMissing,
                $"更新源里没有 {ManifestName}：{loc} 不存在。",
                "如果这个源是本机目录，确认路径没写错（目录下应该有 update.json）；" +
                "如果是发布方地址，对方可能还没上传。也可以先手动下载安装包覆盖安装。");

        try
        {
            return File.ReadAllText(loc, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            throw new UpdateException(UpdateFailKind.SourceUnreachable,
                $"读不到更新清单：{loc}\n（{ex.Message}）",
                "确认这个路径存在且你有读取权限（网络位置需要先连上共享盘）。");
        }
    }

    // ---------------- 2. 下载 + 校验 + 解包 ----------------

    /// <summary>预检：能不能写程序目录、盘够不够、更新器在不在。先拦住，别下完 70MB 才报错。</summary>
    public static void Preflight(UpdateManifest manifest)
    {
        var appDir = AppDir;
        try
        {
            var probe = Path.Combine(appDir, ".glassdeck-write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch
        {
            throw new UpdateException(UpdateFailKind.NoWritePermission,
                $"程序目录不可写：{appDir}",
                "GlassDeck 装在了需要管理员权限的目录。请用安装包（右键“以管理员身份运行”）覆盖安装，" +
                "或把 GlassDeck 改装到用户目录（如 %LOCALAPPDATA%\\Programs\\GlassDeck）后再更新。");
        }

        if (!File.Exists(Path.Combine(appDir, UpdaterName)))
            throw new UpdateException(UpdateFailKind.UpdaterMissing,
                $"程序目录里缺少 {UpdaterName}。",
                "这多半是用了旧安装包或手动拷贝了不完整的文件。请用最新安装包重新安装一次（配置和图标缓存都会保留）。");

        if (manifest.Size > 0)
        {
            try
            {
                var dir = ConfigStore.UpdateCacheDir;
                Directory.CreateDirectory(dir);
                var drive = new DriveInfo(Path.GetPathRoot(dir) ?? "C:\\");
                if (drive.AvailableFreeSpace < manifest.Size * 3)
                    throw new UpdateException(UpdateFailKind.InsufficientSpace,
                        $"更新需要约 {Mb(manifest.Size * 3)} 可用空间，当前只有 {Mb(drive.AvailableFreeSpace)}。",
                        $"清理 {dir} 和回收站后重试；也可以手动下载安装包覆盖安装（不占额外空间的话先删掉旧 zip）。");
            }
            catch (UpdateException) { throw; }
            catch { /* 空间查不出来就不拦 */ }
        }
    }

    /// <summary>下载到缓存目录并校验 sha256，失败自动换下一个镜像。</summary>
    public static string Download(UpdateManifest manifest, Action<double, string> progress, CancellationToken token)
    {
        var dir = ConfigStore.UpdateCacheDir;
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, $"GlassDeck-{manifest.Version}.zip");
        var tmp = target + ".part";

        var problems = new List<string>();
        foreach (var url in manifest.Urls)
        {
            token.ThrowIfCancellationRequested();
            var full = ResolveUrl(url, manifest);
            try
            {
                Fetch(full, tmp, manifest.Size, progress, token);
                var size = new FileInfo(tmp).Length;
                if (manifest.Size > 0 && size != manifest.Size)
                    throw new UpdateException(UpdateFailKind.HashMismatch,
                        $"下载包大小不对（期望 {Mb(manifest.Size)}，实际 {Mb(size)}）：{full}",
                        "文件在传输中损坏了，已删除。请重试；若反复出现，说明发布方的包或清单不一致，需要对方重新发布。");

                if (!string.IsNullOrWhiteSpace(manifest.Sha256))
                {
                    var actual = Sha256Of(tmp);
                    if (!string.Equals(actual, manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new UpdateException(UpdateFailKind.HashMismatch,
                            $"下载包校验失败（sha256 不符）：{full}",
                            "已删除这个包，不会安装它。请重试；如果每次都失败，说明包在服务器上被改动了，联系发布者重新发布。");
                }

                if (File.Exists(target)) File.Delete(target);
                File.Move(tmp, target, true);
                ConfigStore.Log($"更新包已下载并校验：{target} {Mb(new FileInfo(target).Length)}");
                return target;
            }
            catch (OperationCanceledException)
            {
                TryDelete(tmp);
                throw;
            }
            catch (UpdateException ex)
            {
                TryDelete(tmp);
                problems.Add(ex.Message);
                if (manifest.Urls.Count == 1) throw;
            }
            catch (Exception ex)
            {
                TryDelete(tmp);
                problems.Add($"{full} → {ex.Message}");
                if (manifest.Urls.Count == 1) throw DownloadError(full, ex);
            }
        }

        throw new UpdateException(UpdateFailKind.DownloadFailed,
            "所有下载地址都失败了：\n" + string.Join("\n", problems.Select(p => "· " + p)),
            "先确认浏览器能打开包地址（GitHub 在国内可能很慢或被拦，必要时用代理）；" +
            "稍后重试；仍然失败就去 Releases 页手动下载安装包覆盖安装。");
    }

    private static UpdateException DownloadError(string url, Exception ex)
    {
        if (ex is HttpRequestException || ex is IOException)
            return new UpdateException(UpdateFailKind.DownloadFailed,
                $"下载失败：{url}\n（{ex.Message}）",
                "检查网络后重试；GitHub 下载慢可以挂代理，或改从 Releases 页手动下载安装包。");
        return new UpdateException(UpdateFailKind.DownloadFailed,
            $"下载失败：{url}\n（{ex.Message}）",
            "稍后重试，或改用安装包手动覆盖安装。");
    }

    private static void Fetch(string url, string tmp, long expectSize, Action<double, string> progress, CancellationToken token)
    {
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "GlassDeck/" + CurrentVersion);
            using var resp = Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode)
            {
                if (resp.StatusCode == HttpStatusCode.NotFound)
                    throw new UpdateException(UpdateFailKind.ManifestMissing,
                        $"更新包地址不存在（404）：{url}",
                        "清单里的下载地址和实际发布的文件对不上，需要发布者修正；也可以手动下载安装包。");
                throw new UpdateException(UpdateFailKind.HttpError,
                    $"下载被拒绝：HTTP {((int)resp.StatusCode)} {url}",
                    "稍后重试；若长期如此，可能是发布地址变了或需要登录，改用 Releases 页手动下载。");
            }

            var total = resp.Content.Headers.ContentLength ?? expectSize;
            using var stream = resp.Content.ReadAsStream(token);
            using var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920);
            CopyWithProgress(stream, file, total, progress, token);
            return;
        }

        var src = url;
        if (!File.Exists(src))
            throw new UpdateException(UpdateFailKind.DownloadFailed,
                $"本机更新包里找不到文件：{src}",
                "确认设置里的更新源目录里有这个 zip；或者改用 HTTPS / Releases 页下载。");

        using (var stream = File.OpenRead(src))
        using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
            CopyWithProgress(stream, file, new FileInfo(src).Length, progress, token);
    }

    private static void CopyWithProgress(Stream src, Stream dst, long total, Action<double, string> progress, CancellationToken token)
    {
        var buffer = new byte[81920];
        long done = 0;
        var lastReport = 0L;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var read = src.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;
            dst.Write(buffer, 0, read);
            done += read;
            // 每 1% 或每 512KB 报一次，避免刷新太频繁拖慢 UI
            if (done - lastReport >= Math.Max(512 * 1024, total / 100))
            {
                lastReport = done;
                var ratio = total > 0 ? Math.Min(1.0, (double)done / total) : 0;
                progress?.Invoke(ratio, total > 0 ? $"{Mb(done)} / {Mb(total)}" : Mb(done));
            }
        }
        if (total > 0) progress?.Invoke(1.0, $"{Mb(done)} / {Mb(total)}");
    }

    /// <summary>解包到暂存目录，防目录穿越，检查包里必须有主程序。</summary>
    public static StageResult Stage(UpdateManifest manifest, string zipPath, Action<double, string> progress)
    {
        var stageRoot = Path.Combine(ConfigStore.UpdateCacheDir, "stage-" + manifest.Version);
        try
        {
            if (Directory.Exists(stageRoot)) Directory.Delete(stageRoot, true);
            Directory.CreateDirectory(stageRoot);

            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var entries = zip.Entries;
                for (var i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    var rel = entry.FullName.Replace('/', '\\');
                    if (rel.EndsWith("\\")) continue;                      // 目录条目
                    if (rel.Contains(":") || rel.StartsWith("\\") || rel.Split('\\').Any(p => p == ".."))
                        throw new UpdateException(UpdateFailKind.ExtractFailed,
                            $"更新包里含有非法路径：{entry.FullName}",
                            "这个包不可信，已放弃安装。请从官方 Releases 页重新下载安装包。");

                    var dst = Path.Combine(stageRoot, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst) ?? stageRoot);
                    using (var input = entry.Open())
                    using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
                        input.CopyTo(output);
                    progress?.Invoke((i + 1) / (double)entries.Count, "解压中");
                }
            }

            if (!File.Exists(Path.Combine(stageRoot, "GlassDeck.exe")))
                throw new UpdateException(UpdateFailKind.PackageIncomplete,
                    "更新包里没有 GlassDeck.exe，包不完整。",
                    "已放弃安装，原程序没有改动。请从 Releases 页重新下载安装包。");

            File.WriteAllText(Path.Combine(stageRoot, ManifestName), manifest.RawJson, Encoding.UTF8);
            File.WriteAllText(Path.Combine(stageRoot, ReadyName), JsonSerializer.Serialize(new
            {
                version = manifest.Version,
                from = CurrentVersion,
                createdAt = DateTime.Now.ToString("s"),
                appDir = AppDir,
                sha256 = Sha256Of(zipPath)
            }, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);

            return new StageResult { Version = manifest.Version, StageDir = stageRoot, ZipPath = zipPath };
        }
        catch (UpdateException) { throw; }
        catch (Exception ex)
        {
            throw new UpdateException(UpdateFailKind.ExtractFailed,
                $"解压更新包失败：{ex.Message}",
                "包可能损坏了，已删除。请重试下载；若仍然失败，改用 Releases 页的安装包覆盖安装。");
        }
    }

    /// <summary>把解包好的新包整份复制到运行目录（跳过清单文件）</summary>
    private static void CopyStageTo(string stageDir, string runDir)
    {
        for (var i = 0; i < 5 && Directory.Exists(runDir); i++)
        {
            try { Directory.Delete(runDir, true); }
            catch { System.Threading.Thread.Sleep(150); }
        }
        Directory.CreateDirectory(runDir);

        foreach (var dir in Directory.GetDirectories(stageDir, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(runDir, Path.GetRelativePath(stageDir, dir)));

        foreach (var file in Directory.GetFiles(stageDir, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("ready.json", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("update.json", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(runDir, Path.GetRelativePath(stageDir, file)), true);
        }
    }

    /// <summary>
    /// 把新包整份复制到缓存目录，再从那里启动更新器。
    /// 更新器不能替换正在运行的自己；而更新器要和主程序同一套运行时文件（自包含包里带着整个运行时），
    /// 所以这里整目录复制，保证更新器在新旧两种包里都能独立启动。
    /// </summary>
    public static void LaunchUpdater(StageResult stage, string relaunchArgs)
    {
        var runDir = Path.Combine(ConfigStore.UpdateCacheDir, "run");
        var updaterRun = Path.Combine(runDir, UpdaterName);
        try
        {
            CopyStageTo(stage.StageDir, runDir);
        }
        catch (Exception ex)
        {
            throw new UpdateException(UpdateFailKind.UpdaterLaunchFailed,
                $"准备更新器失败：{ex.Message}",
                "关掉 GlassDeck 再重新打开，然后点一次“检查更新”；如果还不行，用 Releases 页的安装包覆盖安装。");
        }

        var appDir = AppDir;
        var exe = Path.Combine(appDir, "GlassDeck.exe");
        var args = new StringBuilder()
            .Append("--pid ").Append(Environment.ProcessId)
            .Append(" --app \"").Append(appDir).Append('"')
            .Append(" --stage \"").Append(stage.StageDir).Append('"')
            .Append(" --data \"").Append(ConfigStore.RootDir).Append('"')
            .Append(" --launch \"").Append(exe).Append('"')
            .Append(" --from \"").Append(CurrentVersion).Append('"')
            .Append(" --to \"").Append(stage.Version).Append('"');
        if (!string.IsNullOrWhiteSpace(relaunchArgs))
            args.Append(" --launch-args \"").Append(relaunchArgs).Append('"');

        try
        {
            ConfigStore.Log($"启动更新器：{updaterRun} {args}");
            Process.Start(new ProcessStartInfo
            {
                FileName = updaterRun,
                Arguments = args.ToString(),
                UseShellExecute = false,
                WorkingDirectory = runDir,
                CreateNoWindow = true
            });
        }
        catch (Exception ex)
        {
            throw new UpdateException(UpdateFailKind.UpdaterLaunchFailed,
                $"更新器启动失败：{ex.Message}",
                "手动重启 GlassDeck 后再点“检查更新”；仍然不行就用 Releases 页的安装包覆盖安装。");
        }
    }

    // ---------------- 3. 上次更新的结果 / 自愈 ----------------

    public static string ResultPath => Path.Combine(ConfigStore.RootDir, "update-result.json");
    public static string JournalPath => Path.Combine(ConfigStore.UpdateCacheDir, "journal.json");

    /// <summary>读上次更新结果（更新器写的），读完就删，只提示一次</summary>
    public static string TakeLastResult(out bool success)
    {
        success = false;
        try
        {
            if (!File.Exists(ResultPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(ResultPath, Encoding.UTF8));
            var root = doc.RootElement;
            var state = root.TryGetProperty("state", out var s) ? s.GetString() : "";
            var message = root.TryGetProperty("message", out var m) ? (m.GetString() ?? "") : "";
            var hint = root.TryGetProperty("hint", out var h) ? (h.GetString() ?? "") : "";
            success = string.Equals(state, "success", StringComparison.OrdinalIgnoreCase);
            File.Delete(ResultPath);
            if (success) return message;
            return message + (hint.Length > 0 ? "\n\n需要你做的：" + hint : "");
        }
        catch { return null; }
    }

    /// <summary>更新器中途挂掉留下的 journal：说明上次替换没走完，需要回滚</summary>
    public static bool HasUnfinishedUpdate()
    {
        try
        {
            if (!File.Exists(JournalPath)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(JournalPath, Encoding.UTF8));
            var state = doc.RootElement.TryGetProperty("state", out var s) ? s.GetString() : "";
            return !string.Equals(state, "done", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>让更新器以 --repair 模式回滚上次没走完的更新</summary>
    public static void LaunchRepair()
    {
        var runDir = Path.Combine(ConfigStore.UpdateCacheDir, "run");
        Directory.CreateDirectory(runDir);
        var updaterRun = Path.Combine(runDir, UpdaterName);
        if (!File.Exists(updaterRun))
        {
            var local = Path.Combine(AppDir, UpdaterName);
            if (!File.Exists(local)) return;
            File.Copy(local, updaterRun, true);
        }

        var args = new StringBuilder()
            .Append("--repair")
            .Append(" --pid ").Append(Environment.ProcessId)
            .Append(" --app \"").Append(AppDir).Append('"')
            .Append(" --data \"").Append(ConfigStore.RootDir).Append('"')
            .Append(" --launch \"").Append(Path.Combine(AppDir, "GlassDeck.exe")).Append('"')
            .Append(" --from \"").Append(CurrentVersion).Append('"');

        Process.Start(new ProcessStartInfo
        {
            FileName = updaterRun,
            Arguments = args.ToString(),
            UseShellExecute = false,
            WorkingDirectory = runDir,
            CreateNoWindow = true
        });
    }

    // ---------------- 工具 ----------------

    /// <summary>启动时清掉上次更新留下的缓存（包、解包目录、更新器副本），更新没走完时不动</summary>
    public static void CleanupCache()
    {
        try
        {
            if (HasUnfinishedUpdate()) return;
            var cache = ConfigStore.UpdateCacheDir;
            if (!Directory.Exists(cache)) return;

            foreach (var dir in Directory.GetDirectories(cache, "stage-*"))
                TryDeleteDir(dir);
            TryDeleteDir(Path.Combine(cache, "run"));
            foreach (var zip in Directory.GetFiles(cache, "*.zip"))
                TryDeleteFile(zip);
        }
        catch { }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string Mb(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024.0 / 1024.0 / 1024.0:F2} GB"
        : $"{bytes / 1024.0 / 1024.0:F1} MB";

    private static string ResolveUrl(string url, UpdateManifest manifest)
    {
        var u = (url ?? "").Trim();
        if (u.Length == 0) return u;
        if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return u;
        if (Path.IsPathRooted(u)) return u;

        var baseLoc = manifest.BaseLocation ?? "";
        if (baseLoc.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            baseLoc.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            try { return new Uri(new Uri(baseLoc), u).ToString(); } catch { return u; }
        }

        var dir = Directory.Exists(baseLoc) ? baseLoc : Path.GetDirectoryName(baseLoc);
        return string.IsNullOrEmpty(dir) ? u : Path.Combine(dir, u);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
