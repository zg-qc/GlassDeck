using System.IO;
using System.Text.Json;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 配置存储：原子写入 + 两级回滚（.last-good / .previous）。
/// 数据目录放在 D 盘（D:\GlassDeck\userdata），不写 C 盘的用户目录；
/// 老版本留在 %LOCALAPPDATA%\GlassDeck 的数据会在首次启动时整目录搬过来。
/// </summary>
public static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>老位置（C 盘），只用于迁移与兜底</summary>
    private static string LegacyRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassDeck");

    public static string RootDir { get; } = ResolveRoot();

    private static string ResolveRoot()
    {
        // 1) 显式指定优先（便携/测试用）
        var env = Environment.GetEnvironmentVariable("GLASSDECK_DATA");
        if (!string.IsNullOrWhiteSpace(env)) return env;

        // 2) 默认 D:\GlassDeck\userdata；没有 D 盘就退回用户目录，保证还能跑
        var dDir = @"D:\GlassDeck\userdata";
        if (Directory.Exists(@"D:\")) return dDir;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassDeck");
    }

    public static string ConfigPath => Path.Combine(RootDir, "layout.json");
    public static string LastGoodPath => ConfigPath + ".last-good";
    public static string PreviousPath => ConfigPath + ".previous";
    public static string LogPath => Path.Combine(RootDir, "session.log");
    public static string IconCacheDir => Path.Combine(RootDir, "icons-cache");
    public static string UpdateCacheDir => Path.Combine(RootDir, "update");

    public static void EnsureFolders()
    {
        Directory.CreateDirectory(RootDir);
        Directory.CreateDirectory(IconCacheDir);
        Directory.CreateDirectory(UpdateCacheDir);
        TryMigrateFromLegacy();
    }

    /// <summary>把 C 盘老数据整目录搬到新位置，只搬一次；失败不影响启动</summary>
    private static void TryMigrateFromLegacy()
    {
        try
        {
            if (string.Equals(RootDir, LegacyRoot, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(ConfigPath)) return;
            if (!File.Exists(Path.Combine(LegacyRoot, "layout.json"))) return;

            foreach (var dir in new[] { LegacyRoot })
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(dir, file);
                    var dst = Path.Combine(RootDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    try { File.Copy(file, dst, false); } catch { }
                }
            }
            Log("已把数据目录从 C 盘迁移到 " + RootDir);

            // 迁移成功后把 C 盘目录改名，留一个 .migrated 后缀，用户确认无碍可自行删除
            try
            {
                var bak = LegacyRoot + ".migrated-from-C";
                if (Directory.Exists(bak)) Directory.Delete(bak, true);
                Directory.Move(LegacyRoot, bak);
            }
            catch { }
        }
        catch (Exception ex)
        {
            Log("迁移数据目录失败：" + ex.Message);
        }
    }

    public static Settings Load()
    {
        EnsureFolders();
        foreach (var path in new[] { ConfigPath, LastGoodPath, PreviousPath })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var json = File.ReadAllText(path);
                var s = JsonSerializer.Deserialize<Settings>(json, JsonOpts);
                if (s is { FormatVersion: > 0 })
                {
                    if (path != ConfigPath) Log($"配置损坏，已从 {Path.GetFileName(path)} 恢复");
                    Normalize(s);
                    return s;
                }
            }
            catch (Exception ex)
            {
                Log($"读取 {Path.GetFileName(path)} 失败：{ex.Message}");
            }
        }
        var fresh = new Settings();
        Normalize(fresh);
        return fresh;
    }

    public static void Save(Settings settings)
    {
        try
        {
            EnsureFolders();
            var json = JsonSerializer.Serialize(settings, JsonOpts);
            var tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, json);
            // 校验可反序列化后再替换，避免写坏
            _ = JsonSerializer.Deserialize<Settings>(File.ReadAllText(tmp), JsonOpts);
            if (File.Exists(ConfigPath))
            {
                File.Copy(ConfigPath, PreviousPath, true);
                File.Copy(ConfigPath, LastGoodPath, true);
            }
            File.Move(tmp, ConfigPath, true);
        }
        catch (Exception ex)
        {
            Log("保存配置失败：" + ex.Message);
        }
    }

    private static void Normalize(Settings s)
    {
        s.Apps ??= new List<AppEntry>();
        s.Dock ??= new DockSettings();
        s.Panel ??= new PanelSettings();
        s.Placement ??= new PlacementSettings();
        s.Update ??= new UpdateSettings();
        s.Startup ??= new StartupSettings();
        s.Desktop ??= new DesktopLayerSettings();
        s.Desktop.Boxes ??= new Dictionary<string, DesktopBox>();
        s.Desktop.Orders ??= new Dictionary<string, List<string>>();
        if (string.IsNullOrWhiteSpace(s.Desktop.SortMode)) s.Desktop.SortMode = "name";
        if (s.Desktop.IconPx < 32 || s.Desktop.IconPx > 72) s.Desktop.IconPx = 44;
        if (s.Dock.IconSize < 20) s.Dock.IconSize = 34;
        if (s.Dock.MaxPinned < 5) s.Dock.MaxPinned = 20;
        if (s.Panel.IconPx < 32 || s.Panel.IconPx > 96) s.Panel.IconPx = 48;
        // v4：Dock.OpacityPercent 语义从"玻璃不透明度"改为"背景可见度"（0 = 全透明）
        // 老版本存的 64 这类值是"不透明度"，直接当可见度会突然变透，统一按满可见迁移
        if (s.FormatVersion < 4)
        {
            s.Dock.OpacityPercent = 100;
            s.FormatVersion = 4;
        }
        // v5：更新源默认值从本地 dist 目录改成 GitHub Releases，老配置里的旧默认值顺手换掉
        if (s.FormatVersion < 5)
        {
            var src = (s.Update.Source ?? "").Trim().TrimEnd('\\', '/');
            if (src.Length == 0 ||
                string.Equals(src, @"D:\GlassDeck\dist", StringComparison.OrdinalIgnoreCase) ||
                src.EndsWith(@"\GlassDeck\dist", StringComparison.OrdinalIgnoreCase))
                s.Update.Source = new UpdateSettings().Source;
            s.FormatVersion = 5;
        }
    }

    public static void Log(string message)
    {
        try
        {
            EnsureFolders();
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}";
            File.AppendAllText(LogPath, line);
        }
        catch { /* 日志失败不影响主流程 */ }
    }
}
