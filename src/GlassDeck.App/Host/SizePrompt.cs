using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassDeck.Host;

/// <summary>
/// 文件夹大小输入框：中间的 × 直接画死在界面上，用户只填左右两个数字。
/// 纯代码搭，跟 TextPrompt 同一套皮，位置贴父窗口中心（多屏时不会被系统丢到副屏）。
/// </summary>
internal static class SizePrompt
{
    public static (int Cols, int Rows)? Ask(Window owner, int cols, int rows)
    {
        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Width = 380,
            Height = 172,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Topmost = true,
            Owner = owner
        };

        (int Cols, int Rows)? result = null;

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
            Text = "文件夹大小",
            Foreground = Brushes.White,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });

        // 左列数 × 右行数，"×"是固定标签，不是可编辑字符
        var line = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var colsBox = NumBox(cols);
        var rowsBox = NumBox(rows);
        line.Children.Add(colsBox);
        line.Children.Add(new TextBlock
        {
            Text = "×",
            Foreground = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)),
            FontSize = 20,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 12, 0)
        });
        line.Children.Add(rowsBox);
        stack.Children.Add(line);

        stack.Children.Add(new TextBlock
        {
            Text = "左边填列数、右边填行数（1–6）；行填 0 = 按成员数自动算",
            Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        };
        var ok = new Button { Content = "确定", Width = 72, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", Width = 72 };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        stack.Children.Add(buttons);

        card.Child = stack;
        win.Content = card;

        void Commit()
        {
            var c = Clamp(ParseOr(colsBox.Text, 3), 1, 6);
            var r = Clamp(ParseOr(rowsBox.Text, 0), 0, 6);
            result = (c, r);
            win.Close();
        }

        ok.Click += (_, _) => Commit();
        cancel.Click += (_, _) => win.Close();
        foreach (var box in new[] { colsBox, rowsBox })
        {
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) Commit();
                else if (e.Key == Key.Escape) win.Close();
            };
        }

        win.Loaded += (_, _) =>
        {
            try
            {
                var w = (int)win.Width;
                var h = (int)win.Height;
                win.Left = owner.Left + owner.Width / 2 - w / 2.0;
                win.Top = owner.Top + owner.Height / 2 - h / 2.0;
            }
            catch { }
            colsBox.Focus();
            colsBox.SelectAll();
        };

        win.ShowDialog();
        return result;
    }

    private static int ParseOr(string s, int fallback)
    {
        if (string.IsNullOrWhiteSpace(s)) return fallback;
        int v;
        return int.TryParse(s.Trim(), out v) ? v : fallback;
    }

    private static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

    /// <summary>只吃数字的小输入框</summary>
    private static TextBox NumBox(int value)
    {
        var box = new TextBox
        {
            FontSize = 15,
            TextAlignment = TextAlignment.Center,
            Width = 84,
            Padding = new Thickness(4, 6, 4, 6),
            Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Text = value.ToString()
        };
        box.PreviewTextInput += (_, e) =>
        {
            foreach (var ch in e.Text) if (!char.IsDigit(ch)) { e.Handled = true; break; }
        };
        DataObject.AddPastingHandler(box, (_, e) =>
        {
            var s = (e.DataObject.GetData(typeof(string)) as string) ?? "";
            foreach (var ch in s) if (!char.IsDigit(ch)) { e.CancelCommand(); return; }
        });
        return box;
    }
}
