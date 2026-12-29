using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassDeck.Host;

/// <summary>
/// 玻璃风确认 / 提示弹窗，替代系统 MessageBox（系统框是直角白底，跟整体不搭）。
/// 纯代码搭，位置贴父窗口居中，不会跑到副屏。
/// </summary>
internal static class GlassDialog
{
    /// <summary>自检钩子：弹窗 Loaded 后回调（窗口, 正文滚动区），平时为 null</summary>
    internal static Action<Window, ScrollViewer> Shown;

    public static bool Confirm(Window owner, string title, string message,
                               string okText = "确定", string cancelText = "取消")
        => Show(owner, title, message, true, okText, cancelText);

    public static void Info(Window owner, string title, string message)
        => Show(owner, title, message, false, "知道了", null);

    /// <summary>
    /// 细的深色滚动条：系统默认滚动条在深色卡片上偏亮、还占 17px，
    /// 这里换成 10px 宽、圆角半透明拇指。Track 不能用代码工厂搭，所以整段走 XAML 解析；
    /// 解析失败就返回 null，退回系统默认样子，不影响功能。
    /// </summary>
    private static Style SlimScrollBarStyle()
    {
        const string xaml = @"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
  <Setter Property='Width' Value='10'/>
  <Setter Property='Background' Value='Transparent'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='ScrollBar'>
        <Track x:Name='PART_Track' IsDirectionReversed='True'
               Orientation='{TemplateBinding Orientation}'
               Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}'
               Value='{TemplateBinding Value}' ViewportSize='{TemplateBinding ViewportSize}'>
          <Track.Thumb>
            <Thumb x:Name='PART_Thumb' MinHeight='26'>
              <Thumb.Template>
                <ControlTemplate TargetType='Thumb'>
                  <Border CornerRadius='3' Margin='2,0' Background='#96CDE0F0'/>
                </ControlTemplate>
              </Thumb.Template>
            </Thumb>
          </Track.Thumb>
        </Track>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";

        try { return (Style)System.Windows.Markup.XamlReader.Parse(xaml); }
        catch (Exception ex)
        {
            try { GlassDeck.Core.ConfigStore.Log("更新弹窗：自定义滚动条样式没搭起来，用系统默认（" + ex.Message + "）"); } catch { }
            return null;
        }
    }

    private static bool Show(Window owner, string title, string message, bool confirm,
                             string okText, string cancelText)
    {
        // 固定比例：宽度按 440 起步，高度只用屏幕的六成，多出来的内容靠滑块翻，
        // 这样更新说明再长也不会把弹窗撑出屏幕
        var work = ScreenCenter.WorkArea(owner != null && owner.IsVisible ? owner : null);
        var width = Math.Min(440, Math.Max(300, work.Width - 80));
        var scrollMax = Math.Clamp(work.Height * 0.55, 160, 620);
        var winMaxHeight = Math.Max(260, work.Height - 80);

        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Width = width,
            MaxHeight = winMaxHeight,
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

        var body = new TextBlock
        {
            Text = message,
            Foreground = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)),
            FontSize = 12.5,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap
        };

        // 内容多就限高加滑块；内容少时 ScrollViewer 自己贴着文字高度，不会留一片空白
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = scrollMax,
            Focusable = false,
            Content = body
        };
        var barStyle = SlimScrollBarStyle();
        if (barStyle != null) scroll.Resources.Add(typeof(ScrollBar), barStyle);
        stack.Children.Add(scroll);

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
            ScreenCenter.Apply(win, owner != null && owner.IsVisible ? owner : null);
            ok?.Focus();
            // 自检用：窗口量好尺寸后回调一次，可以核对高度是否被限制在屏幕内
            try { Shown?.Invoke(win, scroll); } catch { }
        };

        win.ShowDialog();

        return result;
    }
}
