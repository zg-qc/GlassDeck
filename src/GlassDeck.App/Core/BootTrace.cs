using System.IO;

namespace GlassDeck.Core;

/// <summary>
/// 开机痕迹：开机自启失败最难查的地方是"进程连日志都没写出来就没了"。
/// 所以启动第一件事就往 boot.log 里写一行，切到数据目录写不了就退到用户目录。
/// </summary>
internal static class BootTrace
{
    public static void Mark(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}";
        var wrote = false;
        try
        {
            var dir = ConfigStore.RootDir;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "boot.log"), line);
            wrote = true;
        }
        catch { }

        if (!wrote)
        {
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassDeck");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "boot.log"), line);
            }
            catch { }
        }

        try { ConfigStore.Log("开机痕迹：" + message); } catch { }
    }
}
