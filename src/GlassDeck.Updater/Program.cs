using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace GlassDeck.Updater;

/// <summary>
/// 独立的文件替换器。主程序退出后由它把暂存目录的文件盖到程序目录，
/// 成功则启动新版本；任何一步失败就把备份原样放回去并重启旧版本。
/// 全过程状态写进 journal.json，更新器自己中途崩了，下次用 --repair 回滚。
/// </summary>
internal static class Program
{
    private static string _appDir;
    private static string _stageDir;
    private static string _dataDir;
    private static string _launchExe;
    private static string _from = "";
    private static string _to = "";
    private static string _launchArgs = "";
    private static bool _repair;
    private static bool _appTouched;

    private static string JournalPath => Path.Combine(_dataDir, "update", "journal.json");
    private static string ResultPath => Path.Combine(_dataDir, "update-result.json");
    private static string LogPath => Path.Combine(_dataDir, "updater.log");
    private static string BackupDir => Path.Combine(_appDir, ".update-backup");

    private static int Main(string[] args)
    {
        try
        {
            if (!ParseArgs(args))
            {
                Log("参数不完整，退出：" + string.Join(" ", args));
                return 2;
            }

            Directory.CreateDirectory(_dataDir);
            Log($"启动 repair={_repair} {_from} -> {_to}");

            if (_repair) return RunRepair();

            WaitForMainExit();
            WaitForWritable();

            var plan = Remember("backup");
            WriteJournal("apply", plan);
            _appTouched = true;
            Apply();
            WriteJournal("done", plan);

            WriteResult(true, $"已更新到 {_to}（原版本 {_from}）。", "");
            Log("更新完成，启动新版本");
            LaunchApp();
            Cleanup();
            return 0;
        }
        catch (Exception ex)
        {
            Log("更新失败：" + ex);

            // 备份阶段就失败：程序目录一个字节都没动，直接说清楚，别吓唬人
            if (!_appTouched)
            {
                try { if (Directory.Exists(BackupDir)) Directory.Delete(BackupDir, true); } catch { }
                WriteResult(false,
                    $"更新到 {_to} 失败，程序文件没有被改动。\n原因：{ex.Message}",
                    "先关掉所有 GlassDeck 窗口（托盘右键「退出」）再点一次“检查更新”；" +
                    "如果是杀毒软件在扫描程序目录，等它扫完或把安装目录加进白名单；" +
                    "仍然不行就从 Releases 页下载安装包覆盖安装，配置和图标缓存都不会丢。");
                LaunchApp();
                return 1;
            }

            var restored = TryRestore();
            WriteResult(false,
                restored
                    ? $"更新到 {_to} 失败，已恢复到 {_from}。\n原因：{ex.Message}"
                    : $"更新到 {_to} 失败，而且自动回滚也没能完成。\n原因：{ex.Message}",
                restored
                    ? "没有数据丢失，配置和图标缓存都在。重新打开 GlassDeck 可以继续正常使用；" +
                      "想再更新就再点一次“检查更新”，或者从 Releases 页下载安装包覆盖安装。"
                    : "程序目录可能处于半更新状态。请从 Releases 页下载安装包覆盖安装一次，配置不会丢。");
            LaunchApp();
            return 1;
        }
    }

    // ---------------- 参数 ----------------

    private static bool ParseArgs(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : "";
            switch (key)
            {
                case "--pid": Next(); break;            // 实际等待时从命令行再读一次
                case "--app": _appDir = Next(); break;
                case "--stage": _stageDir = Next(); break;
                case "--data": _dataDir = Next(); break;
                case "--launch": _launchExe = Next(); break;
                case "--launch-args": _launchArgs = Next(); break;
                case "--from": _from = Next(); break;
                case "--to": _to = Next(); break;
                case "--repair": _repair = true; break;
            }
        }

        if (string.IsNullOrWhiteSpace(_dataDir)) return false;
        if (string.IsNullOrWhiteSpace(_appDir) || string.IsNullOrWhiteSpace(_launchExe)) return false;
        if (!_repair && string.IsNullOrWhiteSpace(_stageDir)) return false;
        return true;
    }

    private static string FindArg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return "";
    }

    /// <summary>等主程序退出。用 pid 直接等，比 sleep 猜更准。</summary>
    private static void WaitForMainExit()
    {
        var pid = int.TryParse(FindArg("--pid"), out var p) ? p : 0;
        if (pid <= 0)
        {
            Thread.Sleep(1500);
            return;
        }

        try
        {
            var proc = Process.GetProcessById(pid);
            if (!proc.WaitForExit(45000))
            {
                Log("主程序 45 秒未退出，尝试结束它");
                try { proc.Kill(true); proc.WaitForExit(5000); } catch { }
            }
        }
        catch (ArgumentException) { /* 已经退出了 */ }
        catch (Exception ex) { Log("等主程序退出时出错：" + ex.Message); }
        Thread.Sleep(300);
    }

    /// <summary>
    /// 等文件锁真正放开：逐个打开“将被覆盖的文件”并试创建新文件，
    /// 全部通过才动手，避免备份到一半失败导致状态不明。
    /// </summary>
    private static void WaitForWritable()
    {
        var files = Directory.Exists(_stageDir) ? StageFiles().ToList() : new List<string>();

        for (var i = 0; i < 60; i++)
        {
            try
            {
                foreach (var src in files)
                {
                    var dst = Path.Combine(_appDir, Path.GetRelativePath(_stageDir, src));
                    var dir = Path.GetDirectoryName(dst) ?? _appDir;

                    if (File.Exists(dst))
                    {
                        using var fs = new FileStream(dst, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    }
                    else
                    {
                        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                        var probe = Path.Combine(dir, ".updater-write-test");
                        File.WriteAllText(probe, "ok");
                        File.Delete(probe);
                    }
                }

                var exe = Path.Combine(_appDir, "GlassDeck.exe");
                if (File.Exists(exe))
                {
                    using var fs = new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
                else
                {
                    var probe = Path.Combine(_appDir, ".updater-write-test");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                }
                return;
            }
            catch
            {
                Thread.Sleep(500);
            }
        }
        throw new IOException("程序目录里的文件一直被占用，无法替换。可能有另一个 GlassDeck 实例，或杀毒软件正在扫描。");
    }

    // ---------------- 记录 → 备份 → 覆盖 ----------------

    private sealed class Plan
    {
        public List<string> BackedUp { get; } = new();
        public List<string> Created { get; } = new();
        public int Total { get; set; }
    }

    private static IEnumerable<string> StageFiles()
    {
        if (!Directory.Exists(_stageDir)) throw new IOException("暂存目录不存在：" + _stageDir);
        foreach (var f in Directory.GetFiles(_stageDir, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(f);
            if (name == "ready.json" || name == "update.json") continue;   // 清单/标记文件不装进程序目录
            yield return f;
        }
    }

    /// <summary>先记下"哪些会被覆盖、哪些是新增"，并把会被覆盖的文件备份出来</summary>
    private static Plan Remember(string journalState)
    {
        var plan = new Plan();
        var files = StageFiles().ToList();
        plan.Total = files.Count;
        if (plan.Total == 0) throw new IOException("暂存目录里没有可安装的文件");

        if (Directory.Exists(BackupDir)) Directory.Delete(BackupDir, true);

        foreach (var src in files)
        {
            var rel = Path.GetRelativePath(_stageDir, src);
            var dst = Path.Combine(_appDir, rel);
            if (File.Exists(dst))
            {
                var bak = Path.Combine(BackupDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(bak) ?? BackupDir);
                File.Copy(dst, bak, true);
                plan.BackedUp.Add(rel);
            }
            else
            {
                plan.Created.Add(rel);
            }
        }

        WriteJournal(journalState, plan);
        Log($"备份 {plan.BackedUp.Count} 个、新增 {plan.Created.Count} 个，共 {plan.Total} 个文件");
        return plan;
    }

    private static void Apply()
    {
        foreach (var src in StageFiles())
        {
            var rel = Path.GetRelativePath(_stageDir, src);
            var dst = Path.Combine(_appDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst) ?? _appDir);
            File.Copy(src, dst, true);
        }

        if (!File.Exists(Path.Combine(_appDir, "GlassDeck.exe")))
            throw new IOException("替换后程序目录里没有 GlassDeck.exe");
    }

    /// <summary>按 journal 记录回滚：恢复备份、删掉新增文件</summary>
    private static bool TryRestore()
    {
        try
        {
            var plan = ReadJournal();
            if (plan == null) return false;

            foreach (var rel in plan.BackedUp)
            {
                var bak = Path.Combine(BackupDir, rel);
                if (!File.Exists(bak)) continue;
                var dst = Path.Combine(_appDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst) ?? _appDir);
                File.Copy(bak, dst, true);
            }
            foreach (var rel in plan.Created)
            {
                var dst = Path.Combine(_appDir, rel);
                if (File.Exists(dst)) File.Delete(dst);
            }

            WriteJournal("rolledback", plan);
            try { if (Directory.Exists(BackupDir)) Directory.Delete(BackupDir, true); } catch { }
            Log("已回滚到更新前的版本");
            return true;
        }
        catch (Exception ex)
        {
            Log("回滚失败：" + ex);
            return false;
        }
    }

    // ---------------- 修复入口 ----------------

    private static int RunRepair()
    {
        try
        {
            WaitForMainExit();
            WaitForWritable();

            var plan = ReadJournal();
            if (plan == null)
            {
                WriteResult(true, "没有需要修复的更新记录。", "");
                LaunchApp();
                return 0;
            }

            var ok = TryRestore();
            WriteResult(ok,
                ok ? $"上次更新没有完成，已恢复到 {_from}。" : "上次更新没有完成，自动恢复也失败了。",
                ok ? "程序已回到更新前的状态，可以继续使用；想再更新就再点一次“检查更新”。"
                   : "请从 Releases 页下载安装包覆盖安装一次，配置和图标缓存都不会丢。");
            LaunchApp();
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Log("修复失败：" + ex);
            WriteResult(false, "修复失败：" + ex.Message,
                "请从 Releases 页下载安装包覆盖安装一次。");
            LaunchApp();
            return 1;
        }
    }

    // ---------------- journal / result / 日志 ----------------

    private static void WriteJournal(string state, Plan plan)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(JournalPath) ?? _dataDir);
            File.WriteAllText(JournalPath, JsonSerializer.Serialize(new
            {
                state,
                version = _to,
                from = _from,
                total = plan.Total,
                backedUp = plan.BackedUp,
                created = plan.Created,
                at = DateTime.Now.ToString("s")
            }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
        catch (Exception ex) { Log("写 journal 失败：" + ex.Message); }
    }

    private static Plan ReadJournal()
    {
        try
        {
            if (!File.Exists(JournalPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(JournalPath, Encoding.UTF8));
            var root = doc.RootElement;
            var plan = new Plan();
            if (root.TryGetProperty("total", out var t) && t.TryGetInt32(out var total)) plan.Total = total;
            if (root.TryGetProperty("backedUp", out var b) && b.ValueKind == JsonValueKind.Array)
                foreach (var e in b.EnumerateArray()) plan.BackedUp.Add(e.GetString() ?? "");
            if (root.TryGetProperty("created", out var c) && c.ValueKind == JsonValueKind.Array)
                foreach (var e in c.EnumerateArray()) plan.Created.Add(e.GetString() ?? "");
            return plan;
        }
        catch (Exception ex)
        {
            Log("读 journal 失败：" + ex.Message);
            return null;
        }
    }

    private static void WriteResult(bool success, string message, string hint)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ResultPath) ?? _dataDir);
            File.WriteAllText(ResultPath, JsonSerializer.Serialize(new
            {
                state = success ? "success" : "failed",
                from = _from,
                to = _to,
                message,
                hint,
                at = DateTime.Now.ToString("s")
            }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
        catch (Exception ex) { Log("写结果失败：" + ex.Message); }
    }

    private static void LaunchApp()
    {
        try
        {
            if (!File.Exists(_launchExe))
            {
                Log("找不到主程序：" + _launchExe);
                return;
            }
            Process.Start(new ProcessStartInfo
            {
                FileName = _launchExe,
                Arguments = _launchArgs ?? "",
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(_launchExe) ?? _appDir
            });
        }
        catch (Exception ex) { Log("启动主程序失败：" + ex.Message); }
    }

    /// <summary>成功后清掉备份与本次暂存目录（journal 留着，state=done，主程序据此判断无需修复）</summary>
    private static void Cleanup()
    {
        try { if (Directory.Exists(BackupDir)) Directory.Delete(BackupDir, true); } catch { }
        try { if (Directory.Exists(_stageDir)) Directory.Delete(_stageDir, true); } catch { }
    }

    private static void Log(string message)
    {
        try
        {
            if (string.IsNullOrEmpty(_dataDir)) return;
            Directory.CreateDirectory(_dataDir);
            File.AppendAllText(LogPath,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}", Encoding.UTF8);
        }
        catch { }
    }
}
