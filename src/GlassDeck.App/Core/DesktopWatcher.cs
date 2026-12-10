using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using GlassDeck.Models;

namespace GlassDeck.Core;

/// <summary>
/// 监听桌面两个目录（当前用户桌面 + 公共桌面）。
/// 只负责"文件系统里真的多了 / 少了 / 改了名"这件事，攒 900ms 一次性交给主线程，
/// 免得复制一批文件时弹一串提示；判断该不该进面板、该怎么改配置由上层做。
/// </summary>
public sealed class DesktopWatcher : IDisposable
{
    /// <summary>一批桌面变动（已经过垃圾文件名过滤）</summary>
    public sealed class Batch
    {
        public List<string> Created { get; } = new();
        public List<string> Removed { get; } = new();
        public List<(string Old, string New)> Renamed { get; } = new();
        public bool IsEmpty => Created.Count == 0 && Removed.Count == 0 && Renamed.Count == 0;
    }

    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly object _gate = new();
    private readonly HashSet<string> _created = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _removed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _renamed = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer;
    private readonly string[] _dirs;
    private bool _disposed;

    /// <summary>去抖后的一批变动，回调在 UI 线程</summary>
    public event Action<Batch> Changed;

    /// <param name="dirs">要监听的目录；留空 = 真实的两个桌面目录（自检时可以传临时目录）</param>
    public DesktopWatcher(IEnumerable<string> dirs = null)
    {
        _dirs = (dirs != null ? dirs.Where(d => !string.IsNullOrWhiteSpace(d)) : Directories()).ToArray();
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(900)
        };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Flush();
        };
    }

    public void Start()
    {
        foreach (var dir in _dirs) Attach(dir);
    }

    public static IEnumerable<string> Directories()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var all = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        if (!string.IsNullOrWhiteSpace(user)) yield return user;
        if (!string.IsNullOrWhiteSpace(all) && !string.Equals(all, user, StringComparison.OrdinalIgnoreCase))
            yield return all;
    }

    private void Attach(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;

            var w = new FileSystemWatcher(dir)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024
            };
            w.Created += (_, e) => Enqueue(created: e.FullPath);
            w.Deleted += (_, e) => Enqueue(removed: e.FullPath);
            w.Renamed += (_, e) => Enqueue(renamed: (e.OldFullPath, e.FullPath));
            w.Error += (_, e) =>
            {
                try { ConfigStore.Log("桌面监听错误：" + e.GetException().Message); } catch { }
            };
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
            ConfigStore.Log("桌面监听：已挂上 " + dir);
        }
        catch (Exception ex)
        {
            ConfigStore.Log($"桌面监听挂不上 {dir}：{ex.Message}");
        }
    }

    private void Enqueue(string created = null, string removed = null,
                         (string Old, string New)? renamed = null)
    {
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(created)) _created.Add(created);
            if (!string.IsNullOrEmpty(removed)) _removed.Add(removed);
            if (renamed.HasValue)
            {
                _renamed[renamed.Value.Old] = renamed.Value.New;
                _created.Remove(renamed.Value.New);      // 改名不是"新加"
                _removed.Remove(renamed.Value.Old);
            }
        }

        // 事件回调在别的线程，定时器必须在 UI 线程上重启
        try
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed) return;
                _timer.Stop();
                _timer.Start();
            }), DispatcherPriority.Background);
        }
        catch { }
    }

    private void Flush()
    {
        Batch batch;
        lock (_gate)
        {
            batch = new Batch();

            foreach (var p in _created)
            {
                if (AppScanner.IsJunkName(p)) continue;
                batch.Created.Add(p);
            }

            foreach (var p in _removed)
            {
                if (AppScanner.IsJunkName(p)) continue;
                // 删完又立刻出现（覆盖保存 / 回收站还原）：当成新增处理
                if (File.Exists(p) || Directory.Exists(p)) batch.Created.Add(p);
                else batch.Removed.Add(p);
            }

            foreach (var kv in _renamed)
            {
                if (AppScanner.IsJunkName(kv.Value))
                {
                    batch.Removed.Add(kv.Key);
                    continue;
                }
                batch.Renamed.Add((kv.Key, kv.Value));
            }

            _created.Clear();
            _removed.Clear();
            _renamed.Clear();
        }

        // 改名的新路径 & 旧路径，不要同时出现在"新增 / 删除"里
        var renameNew = new HashSet<string>(batch.Renamed.Select(r => r.New), StringComparer.OrdinalIgnoreCase);
        var renameOld = new HashSet<string>(batch.Renamed.Select(r => r.Old), StringComparer.OrdinalIgnoreCase);
        batch.Created.RemoveAll(p => renameNew.Contains(p));
        batch.Removed.RemoveAll(p => renameOld.Contains(p));

        // 去重（同一路径可能被两次事件命中）
        Dedupe(batch.Created);
        Dedupe(batch.Removed);

        if (!batch.IsEmpty) Changed?.Invoke(batch);
    }

    private static void Dedupe(List<string> list)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keep = new List<string>(list.Count);
        foreach (var p in list)
        {
            if (seen.Add(p)) keep.Add(p);
        }
        list.Clear();
        list.AddRange(keep);
    }

    /// <summary>
    /// 老配置没有 SourcePath：用桌面上仍然存在的文件补上（先按路径精确匹配，再按文件名匹配）。
    /// 只补字段，不新增、不删除任何条目——用户手动从面板删掉的图标不会因为这一步又冒出来。
    /// </summary>
    public static int BackfillSourcePaths(Settings cfg)
    {
        if (cfg?.Apps == null) return 0;

        var files = new List<string>();
        foreach (var dir in Directories())
        {
            try { files.AddRange(Directory.EnumerateFileSystemEntries(dir)); } catch { }
        }
        if (files.Count == 0) return 0;

        var byName = new Dictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var g in files.GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.CurrentCultureIgnoreCase))
        {
            if (g.Count() == 1) byName[g.Key] = g.First();      // 同名两个文件就不猜了
        }

        var filled = 0;
        foreach (var a in cfg.Apps)
        {
            if (a == null) continue;
            if (!string.Equals(a.Source, "desktop", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(a.SourcePath)) continue;

            var hit = files.FirstOrDefault(f =>
                          string.Equals(f, a.Path, StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(f, a.LaunchTarget, StringComparison.OrdinalIgnoreCase));
            if (hit == null && !string.IsNullOrWhiteSpace(a.Name)) byName.TryGetValue(a.Name, out hit);
            if (hit == null) continue;

            a.SourcePath = hit;
            filled++;
        }
        return filled;
    }

    public void Dispose()
    {
        _disposed = true;
        try { _timer.Stop(); } catch { }
        foreach (var w in _watchers)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            catch { }
        }
        _watchers.Clear();
    }
}