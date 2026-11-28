using System.Windows;
using System.Windows.Input;

namespace GlassDeck.Host;

/// <summary>
/// 下载 / 解压进度窗。唯一的写入方是 UpdateService 的回调（后台线程），
/// 这里只负责把数值搬到 UI 线程，避免跨线程改控件。
/// </summary>
public partial class UpdateProgressWindow : Window
{
    private readonly CancellationTokenSource _cts = new();
    private bool _closedByOwner;

    public CancellationToken Token => _cts.Token;

    public UpdateProgressWindow(Window owner, string title, string subtitle)
    {
        InitializeComponent();
        HeadText.Text = title;
        SubText.Text = subtitle;

        if (owner != null && owner.IsVisible) Owner = owner;

        CancelBtn.Click += (_, _) => RequestCancel();
        // 没有右上角 ✕，只能按「取消」或 Esc：避免用户以为关掉窗口就等于中止下载
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) RequestCancel();
        };
        Loaded += (_, _) => PlaceOnOwner(owner);
    }

    private void PlaceOnOwner(Window owner)
    {
        try
        {
            if (owner != null && owner.IsVisible)
            {
                Left = owner.Left + owner.Width / 2 - ActualWidth / 2;
                Top = owner.Top + owner.Height / 2 - ActualHeight / 2;
                return;
            }
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + (wa.Width - ActualWidth) / 2;
            Top = wa.Top + (wa.Height - ActualHeight) / 2;
        }
        catch { }
    }

    private void RequestCancel()
    {
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        CancelBtn.IsEnabled = false;
        CancelBtn.Content = "正在取消…";
        SetStatus("正在停止下载…");
        ConfigStoreLog("用户取消了更新下载");
    }

    private static void ConfigStoreLog(string message)
    {
        try { Core.ConfigStore.Log(message); } catch { }
    }

    /// <summary>后台线程调用，内部转 UI 线程</summary>
    public void Report(double ratio, string detail)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => Report(ratio, detail)));
            return;
        }
        var r = double.IsNaN(ratio) ? 0 : Math.Max(0, Math.Min(1, ratio));
        Bar.Value = r;
        PercentText.Text = $"{r * 100:F0}%";
        if (!string.IsNullOrEmpty(detail)) DetailText.Text = detail;
    }

    public void SetStatus(string text)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SetStatus(text)));
            return;
        }
        DetailText.Text = text;
    }

    /// <summary>正常结束：先关窗再让调用方继续（关闭后不要再调用 Report）</summary>
    public void Finish()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(Finish));
            return;
        }
        _closedByOwner = true;
        Close();
    }

    /// <summary>下载完开始替换前把文案换成"正在退出并替换文件"</summary>
    public void ShowApplying()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(ShowApplying));
            return;
        }
        HeadText.Text = "正在安装更新";
        SubText.Text = "GlassDeck 即将退出，更新器会替换文件并自动重新启动。";
        Bar.Value = 1;
        PercentText.Text = "100%";
        CancelBtn.Visibility = Visibility.Collapsed;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (!_closedByOwner) _cts.Cancel();
    }
}
