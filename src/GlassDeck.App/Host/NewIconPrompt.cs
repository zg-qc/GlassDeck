using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GlassDeck.Interop;
using GlassDeck.Models;

namespace GlassDeck.Host;

/// <summary>
/// 桌面新增图标后的「放进哪个分组」提示卡。
/// 玻璃风格，贴在底部栏正上方（底栏没显示就居中）；点一个分组即归类，
/// Esc / 按自动判定 = 不给手工归类，交回词库判断。
/// </summary>
internal static class NewIconPrompt
{
    private static Window _open;

    /// <summary>退出程序时把还开着的提示卡关掉，避免卡在模态消息循环里退不出去</summary>
    public static void CloseIfOpen()
    {
        try
        {
            if (_open != null && _open.IsVisible) _open.Close();
        }
        catch { }
        _open = null;
    }

    /// <summary>返回选中的分组名；null / 空 = 按自动判定</summary>
    public static string Ask(Window dock, IReadOnlyList<AppEntry> apps, IReadOnlyList<string> groups)
    {
        if (apps == null || apps.Count == 0) return null;

        var picked = "";
        var win = Build(dock, apps, groups, p => picked = p);
        try
        {
            _open = win;
            win.ShowDialog();
        }
        finally
        {
            _open = null;
        }
        return picked;
    }

    /// <summary>只组装卡片，不显示（自检时可以量好尺寸渲染成图片）</summary>
    internal static Window Build(Window dock, IReadOnlyList<AppEntry> apps, IReadOnlyList<string> groups, Action<string> onDone)
    {
        void Done(string v, Window w)
        {
            try { onDone?.Invoke(v); } catch { }
            w.Close();
        }

        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Topmost = true,
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI")
        };

        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(54, 255, 255, 255)),
            Background = new SolidColorBrush(Color.FromArgb(247, 13, 17, 23)),
            Padding = new Thickness(20, 16, 20, 16)
        };
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 24,
            ShadowDepth = 0,
            Opacity = 0.55,
            Color = Colors.Black
        };

        var stack = new StackPanel();

        // 标题
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(new Border
        {
            Width = 3,
            Height = 13,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromRgb(0x8F, 0xE3, 0xFF)),
            Margin = new Thickness(0, 1, 8, 0)
        });
        head.Children.Add(new TextBlock
        {
            Text = apps.Count == 1 ? "桌面新增图标" : $"桌面新增 {apps.Count} 个图标",
            Foreground = Brushes.White,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold
        });
        stack.Children.Add(head);

        // 名字
        var names = new List<string>();
        foreach (var a in apps)
        {
            if (!string.IsNullOrWhiteSpace(a?.Name)) names.Add(a.Name);
        }
        if (names.Count > 0)
        {
            var line = string.Join("、", names);
            if (line.Length > 46) line = line.Substring(0, 46) + "…";
            stack.Children.Add(new TextBlock
            {
                Text = line,
                Foreground = new SolidColorBrush(Color.FromArgb(170, 255, 255, 255)),
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }

        stack.Children.Add(new TextBlock
        {
            Text = "放进哪个分组？",
            Foreground = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)),
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 8)
        });

        // 分组按钮（自动换行，分组多也不会溢出）
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        if (groups != null)
        {
            foreach (var g in groups)
            {
                var name = g;
                var b = new Button
                {
                    Content = new TextBlock
                    {
                        Text = name,
                        FontSize = 13,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 150
                    },
                    MinWidth = 84,
                    MinHeight = 32,
                    Margin = new Thickness(0, 0, 8, 8),
                    Padding = new Thickness(12, 6, 12, 6),
                    Cursor = Cursors.Hand,
                    Foreground = Brushes.White,
                    Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    ToolTip = $"放进「{name}」"
                };
                b.Click += (_, _) => Done(name, win);
                wrap.Children.Add(b);
            }
        }
        stack.Children.Add(wrap);

        // 底部：不选就走自动判定
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        };
        var auto = new Button
        {
            Content = "按自动判定",
            MinWidth = 96,
            MinHeight = 32,
            Padding = new Thickness(12, 6, 12, 6),
            Cursor = Cursors.Hand,
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(0x2A, 0x7C, 0xC4, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x4C, 0x7F, 0xB2, 0xFF)),
            BorderThickness = new Thickness(1)
        };
        auto.Click += (_, _) => Done("", win);
        footer.Children.Add(auto);
        stack.Children.Add(footer);

        stack.Children.Add(new TextBlock
        {
            Text = "不选就交回自动判定；之后在图标上右键「移入分组…」也能改",
            Foreground = new SolidColorBrush(Color.FromArgb(130, 255, 255, 255)),
            FontSize = 11.5,
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        card.Child = stack;
        win.Content = card;

        win.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Done("", win);
        };

        win.Loaded += (_, _) => PlaceAboveDock(win, dock);

        return win;
    }

    /// <summary>贴在底栏上方居中；底栏没显示 / 屏幕上方放不下时退回居中或改到栏下方</summary>
    private static void PlaceAboveDock(Window win, Window dock)
    {
        try
        {
            if (dock == null || !dock.IsVisible) { ScreenCenter.Apply(win, null); return; }

            var hwnd = new WindowInteropHelper(dock).Handle;
            var r = default(Native.RECT);
            if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out r)) { ScreenCenter.Apply(win, null); return; }

            var dpi = VisualTreeHelper.GetDpi(dock);
            var sx = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
            var sy = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;

            var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
            var wa = screen.WorkingArea;
            var waLeft = wa.Left / sx;
            var waTop = wa.Top / sy;
            var waRight = wa.Right / sx;

            var dockLeft = r.Left / sx;
            var dockTop = r.Top / sy;
            var dockRight = r.Right / sx;
            var dockBottom = r.Bottom / sy;

            var left = dockLeft + ((dockRight - dockLeft) - win.ActualWidth) / 2;
            var top = dockTop - win.ActualHeight - 12;

            if (top < waTop + 6) top = dockBottom + 12;                       // 上方放不下 → 改到栏下面
            if (left < waLeft + 6) left = waLeft + 6;
            if (left + win.ActualWidth > waRight - 6) left = waRight - 6 - win.ActualWidth;

            win.Left = left;
            win.Top = top;
        }
        catch
        {
            ScreenCenter.Apply(win, null);
        }
    }
}