using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassDeck.Host;

/// <summary>
/// 极简文本输入框（新建分组用）。不用 XAML，纯代码搭，
/// 位置跟父窗口对齐，避免多屏时被系统摆到副屏。
/// </summary>
internal static class TextPrompt
{
    public static string Ask(Window owner, string title, string hint, string initial = null, int selectCount = -1)
    {
        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Width = 380,
            Height = 168,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Topmost = true,
            Owner = owner
        };

        string result = null;

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            Background = new SolidColorBrush(Color.FromArgb(240, 18, 22, 27)),
            Padding = new Thickness(20, 16, 20, 16)
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = Brushes.White,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        stack.Children.Add(new TextBlock
        {
            Text = hint,
            Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var input = new TextBox
        {
            FontSize = 13,
            Padding = new Thickness(8, 6, 8, 6),
            Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            BorderThickness = new Thickness(0)
        };
        stack.Children.Add(input);
        if (!string.IsNullOrEmpty(initial))
        {
            input.Text = initial;
            // selectCount > 0 时只选中前面这一段（改名时只选主名、把后缀留在选区外，直接打字不会把后缀冲掉）
            if (selectCount <= 0 || selectCount >= initial.Length) input.SelectAll();
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var ok = new Button { Content = "确定", Width = 72, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", Width = 72 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        stack.Children.Add(buttons);

        card.Child = stack;
        win.Content = card;

        ok.Click += (_, _) => { result = input.Text?.Trim(); win.Close(); };
        cancel.Click += (_, _) => win.Close();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { result = input.Text?.Trim(); win.Close(); }
            else if (e.Key == Key.Escape) win.Close();
        };

        win.Loaded += (_, _) =>
        {
            // 贴父窗口中心，别跑副屏
            try
            {
                var w = (int)win.Width;
                var h = (int)win.Height;
                var cx = owner.Left + owner.Width / 2 - w / 2.0;
                var cy = owner.Top + owner.Height / 2 - h / 2.0;
                win.Left = cx;
                win.Top = cy;
            }
            catch { }
            input.Focus();
            if (selectCount > 0 && selectCount < input.Text.Length) input.Select(0, selectCount);
            else input.SelectAll();
        };

        win.ShowDialog();
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }
}
