using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace KK_CardManager;

/// <summary>拖曳排序時在節點的上緣或下緣畫一條插入線，標出放開後會插到哪裡。</summary>
public sealed class InsertionAdorner : Adorner
{
    private readonly bool _after;
    private readonly Pen _pen;
    private readonly Brush _brush;

    public InsertionAdorner(UIElement element, bool after, Brush brush) : base(element)
    {
        _after = after;
        _brush = brush;
        _pen = new Pen(brush, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        // 不擋住拖曳經過的事件
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = AdornedElement.RenderSize;
        // 畫在邊緣往內一點，才不會被上下相鄰的節點蓋住
        double y = _after ? size.Height - 1 : 1;
        const double left = 4, dot = 3.5;
        dc.DrawEllipse(null, _pen, new Point(left + dot, y), dot, dot);
        dc.DrawLine(_pen, new Point(left + dot * 2, y), new Point(size.Width - 4, y));
    }
}
