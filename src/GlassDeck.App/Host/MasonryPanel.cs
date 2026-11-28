using System.Windows;
using System.Windows.Controls;

namespace GlassDeck.Host;

/// <summary>
/// 按列堆叠的图标区排版：矮的地方先被后面来的图标补上。
/// 普通磁贴占 1 列 1 行，文件夹框占 3 列 N 行，后面剩下的图标会往空出来的位置填，
/// 不会再出现"框右边空一大片"的情况。
/// </summary>
public class MasonryPanel : Panel
{
    public static readonly DependencyProperty CellWidthProperty = DependencyProperty.Register(
        nameof(CellWidth), typeof(double), typeof(MasonryPanel),
        new FrameworkPropertyMetadata(96.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty CellHeightProperty = DependencyProperty.Register(
        nameof(CellHeight), typeof(double), typeof(MasonryPanel),
        new FrameworkPropertyMetadata(96.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public double CellWidth
    {
        get => (double)GetValue(CellWidthProperty);
        set => SetValue(CellWidthProperty, value);
    }

    public double CellHeight
    {
        get => (double)GetValue(CellHeightProperty);
        set => SetValue(CellHeightProperty, value);
    }

    // ---- 子元素占几列 / 几行 ----
    public static readonly DependencyProperty ColsProperty = DependencyProperty.RegisterAttached(
        "Cols", typeof(int), typeof(MasonryPanel), new FrameworkPropertyMetadata(1));

    public static readonly DependencyProperty SlotsProperty = DependencyProperty.RegisterAttached(
        "Slots", typeof(int), typeof(MasonryPanel), new FrameworkPropertyMetadata(1));

    public static void SetCols(UIElement element, int value) => element.SetValue(ColsProperty, value);
    public static int GetCols(UIElement element) => (int)element.GetValue(ColsProperty);

    public static void SetSlots(UIElement element, int value) => element.SetValue(SlotsProperty, value);
    public static int GetSlots(UIElement element) => (int)element.GetValue(SlotsProperty);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width;
        var cellW = CellWidth > 1 ? CellWidth : 96;
        var cellH = CellHeight > 1 ? CellHeight : 96;
        var cols = Math.Max(1, (int)Math.Floor(width / cellW));

        foreach (UIElement child in Children)
        {
            child.Measure(new Size(cellW * Math.Min(cols, GetCols(child)), cellH * Math.Max(1, GetSlots(child))));
        }

        var sky = Layout(cols, out _);
        var height = 0;
        foreach (var h in sky) height = Math.Max(height, h);
        return new Size(cols * cellW, height * cellH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cellW = CellWidth > 1 ? CellWidth : 96;
        var cellH = CellHeight > 1 ? CellHeight : 96;
        var cols = Math.Max(1, (int)Math.Floor(finalSize.Width / cellW));

        var sky = Layout(cols, out var rects);
        var index = 0;
        foreach (UIElement child in Children)
        {
            var r = rects[index++];
            child.Arrange(new Rect(r.X * cellW, r.Y * cellH,
                Math.Max(cellW, r.Width * cellW), Math.Max(cellH, r.Height * cellH)));
        }

        var height = 0;
        foreach (var h in sky) height = Math.Max(height, h);
        return new Size(cols * cellW, height * cellH);
    }

    /// <summary>把每个子元素摆进列里，返回每列的累计行高</summary>
    private int[] Layout(int cols, out List<Int32Rect> rects)
    {
        rects = new List<Int32Rect>(Children.Count);
        var sky = new int[cols];

        foreach (UIElement child in Children)
        {
            var w = Math.Min(cols, Math.Max(1, GetCols(child)));
            var h = Math.Max(1, GetSlots(child));

            var best = -1;
            var bestTop = int.MaxValue;
            var bestUneven = -1;
            var bestUnevenTop = int.MaxValue;

            for (var i = 0; i + w <= cols; i++)
            {
                var top = 0;
                var even = true;
                for (var j = i; j < i + w; j++)
                {
                    if (sky[j] > top) top = sky[j];
                    if (sky[j] != sky[i]) even = false;
                }

                if (even)
                {
                    if (top < bestTop) { bestTop = top; best = i; }
                }
                else if (top < bestUnevenTop)
                {
                    bestUnevenTop = top;
                    bestUneven = i;
                }
            }

            if (best < 0 && bestUneven >= 0)
            {
                best = bestUneven;
                bestTop = bestUnevenTop;
            }
            if (best < 0)
            {
                best = 0;
                bestTop = 0;
                for (var j = 0; j < cols; j++) bestTop = Math.Max(bestTop, sky[j]);
            }

            rects.Add(new Int32Rect(best, bestTop, w, h));
            for (var j = best; j < best + w && j < cols; j++) sky[j] = bestTop + h;
        }

        return sky;
    }
}
