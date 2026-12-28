using System.Drawing;
using System.Windows.Forms;

namespace GlassDeck.Core;

/// <summary>托盘：常驻但不做任何轮询，只在用户点击时响应。</summary>
public sealed class TrayHost : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _autoItem;
    private readonly ToolStripMenuItem _dockItem;

    public TrayHost(Action toggleDock, Action refresh, Action settings, Action checkUpdate, Action exit)
    {
        var icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
        _autoItem = new ToolStripMenuItem("开机自启", null, (_, _) => { })
        {
            CheckOnClick = true,
            Checked = AutoStart.IsEnabled
        };
        _autoItem.Click += (_, _) =>
        {
            AutoStart.Set(_autoItem.Checked);
            if (App.Cfg != null)
            {
                App.Cfg.Startup.Enabled = _autoItem.Checked;
                App.Cfg.Startup.UserSet = true;     // 用户表过态了，下次启动就照这个来，缺了就补
                ConfigStore.Save(App.Cfg);
            }
        };

        _dockItem = new ToolStripMenuItem("隐藏 Dock", null, (_, _) => toggleDock());

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("显示 / 隐藏 Dock", null, (_, _) => toggleDock()));
        menu.Items.Add(new ToolStripMenuItem("刷新应用列表", null, (_, _) => refresh()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_autoItem);
        menu.Items.Add(new ToolStripMenuItem("设置", null, (_, _) => settings()));
        menu.Items.Add(new ToolStripMenuItem("检查更新", null, (_, _) => checkUpdate()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("退出", null, (_, _) => exit()));

        _icon = new NotifyIcon
        {
            Icon = icon,
            Text = "GlassDeck",
            Visible = true,
            ContextMenuStrip = menu
        };
        _icon.DoubleClick += (_, _) => toggleDock();
    }

    public void SetDockVisible(bool visible)
    {
        _dockItem.Text = visible ? "隐藏 Dock" : "显示 Dock";
    }

    /// <summary>托盘气泡提示（不抢焦点，用完不弹窗）</summary>
    public void Notify(string title, string text)
    {
        try { _icon.ShowBalloonTip(6000, title, text, ToolTipIcon.Info); } catch { }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
