using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassDeck.Host;

/// <summary>
/// 玻璃风确认 / 提示弹窗，替代系统 MessageBox（系统框是直角白底，跟整体不搭）。
/// 纯代码搭，位置贴父窗口居中，不会跑到副屏。
/// </summary>
internal static class GlassDialog
{
    public static bool Confirm(Window owner, string title, string message,
                               string okText = "确定", string cancelText = "取消")
        => Show(owner, title, message, true, okText, cancelText);

    public static void Info(Window owner, string title, string message)
        => Show(owner, title, message, false, "知道了", null);

    private static bool Show(Window owner, string title, string message, bool confirm,
                             string okText, string cancelText)
    {
        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Topmost = true,
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI")
        };
        if (owner != null && owner.IsVisible) win.Owner = owner;

        var result = false;

        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)),
            Background = new SolidColorBrush(Color.FromArgb(248, 13, 17, 23)),
            Padding = new Thickness(22, 18, 22, 18)
        };
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 22, ShadowDepth = 0, Opacity = 0.5, Color = Colors.Black
        };

        var stack = new StackPanel();

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(new Border
        {
            Width = 3, Height = 12, CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromRgb(0x8F, 0xE3, 0xFF)),
            Margin = new Thickness(0, 1, 8, 0)
        });
        head.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = Brushes.White,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold
        });
        stack.Children.Add(head);

        stack.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)),
            FontSize = 12.5,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };

        Button ok = null;

        Button MakeButton(string text, bool accent)
        {
            var b = new Button
            {
                Content = text,
                Width = 84,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(0, 7, 0, 7),
                Foreground = Brushes.White,
                Background = accent
                    ? new SolidColorBrush(Color.FromArgb(0x3D, 0x7C, 0xC4, 0xFF))
                    : new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
                BorderBrush = accent
                    ? new SolidColorBrush(Color.FromArgb(0x4C, 0x7F, 0xB2, 0xFF))
                    : new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            buttons.Children.Add(b);
            return b;
        }

        if (confirm)
        {
            var cancel = MakeButton(cancelText, false);
            cancel.Click += (_, _) => win.Close();
            ok = MakeButton(okText, true);
        }
        else
        {
            ok = MakeButton(okText, true);
        }

        ok.Click += (_, _) => { result = true; win.Close(); };

        stack.Children.Add(buttons);
        card.Child = stack;
        win.Content = card;

        win.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { result = true; win.Close(); }
            else if (e.Key == Key.Escape) win.Close();
        };

        win.Loaded += (_, _) =>
        {
            try
            {
                if (owner != null && owner.IsVisible)
                {
                    var cx = owner.Left + owner.Width / 2 - win.ActualWidth / 2;
                    var cy = owner.Top + owner.Height / 2 - win.ActualHeight / 2;
                    win.Left = cx;
                    win.Top = cy;
                }
                else
                {
                    var wa = SystemParameters.WorkArea;
                    win.Left = wa.Left + (wa.Width - win.ActualWidth) / 2;
                    win.Top = wa.Top + (wa.Height - win.ActualHeight) / 2;
                }
            }
            catch { }
            ok?.Focus();
        };

        win.ShowDialog();

        return result;
    }
}
