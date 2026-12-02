using System.Windows;
using System.Windows.Media;
using AgentHub.Services.Projects;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AgentHub.Controls;

/// <summary>
/// Draws one cell of a project's column (see <see cref="ProjectRoots"/>): the ancestors' lines passing by, the
/// parent's line branching into the cell's node (├ or └), the node, its line on down to its children, and the twig out
/// to its box. Every line stays in its own column, so nothing crosses. One colour per project (the Timeline's branch
/// colours); the project's own line is thickest.
/// </summary>
public sealed class RootGutter : FrameworkElement
{
    public const double ColumnWidth = 21;
    private const double LeftPad = 12;
    private const double RightPad = 10;
    private const double Corner = 5;

    private static readonly Brush Hole = Frozen(Color.FromRgb(0x0A, 0x11, 0x1B));
    private static readonly Pen TickPen = FrozenPen(Frozen(Color.FromRgb(0x06, 0x0B, 0x12)), 1.8);

    public static readonly DependencyProperty CellProperty = DependencyProperty.Register(
        nameof(Cell), typeof(RootCell), typeof(RootGutter), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(RootGutter),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public RootCell? Cell
    {
        get => (RootCell?)GetValue(CellProperty);
        set => SetValue(CellProperty, value);
    }

    /// <summary>Tree columns this gutter spans: a node's depth + 1, so its box sits indented under its parent.</summary>
    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public static double WidthFor(int columns) => LeftPad + ColumnWidth * Math.Max(0, columns - 1) + RightPad;

    /// <summary>A project's colour by its <see cref="RootCell.ColourIndex"/>: the Timeline's branch colours, trunk grey left out.</summary>
    public static Brush ProjectBrush(int colourIndex) => TimelineGutter.LaneBrush(colourIndex + 1);

    public static double X(int column) => LeftPad + column * ColumnWidth;

    protected override Size MeasureOverride(Size availableSize) => new(WidthFor(Columns), 0);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (Cell is not { } row || ActualHeight <= 0) return;
        var h = ActualHeight;
        var y = Math.Round(h / 2);
        var brush = ProjectBrush(row.ColourIndex);
        if (row.Node is not { } node)
        {
            // A row where this project has nothing: its lines pass on down to its next node.
            for (var k = 0; k < row.Guides.Count; k++)
                if (row.Guides[k] != GuideKind.None) dc.DrawLine(PenFor(brush, k), new Point(X(k), 0), new Point(X(k), h));
            return;
        }
        var x = X(row.Depth);

        // The twig out to the box: nothing else runs right of the node, so it crosses nothing.
        dc.DrawLine(FrozenPen(Faint(brush, node.IsDone ? 0.35 : 0.6), 1.5), new Point(x, y), new Point(ActualWidth, y));

        for (var k = 0; k < row.Guides.Count; k++)
        {
            var pen = PenFor(brush, k);
            var gx = X(k);
            switch (row.Guides[k])
            {
                case GuideKind.Through:
                    dc.DrawLine(pen, new Point(gx, 0), new Point(gx, h));
                    break;
                case GuideKind.Tee:
                    dc.DrawLine(pen, new Point(gx, 0), new Point(gx, h));
                    dc.DrawGeometry(null, PenFor(brush, k + 1), Branch(gx, x, y, fromAbove: false));
                    break;
                case GuideKind.Elbow:
                    dc.DrawGeometry(null, pen, Branch(gx, x, y, fromAbove: true));
                    break;
            }
        }
        if (row.ChildrenBelow) dc.DrawLine(PenFor(brush, row.Depth), new Point(x, y), new Point(x, h));

        var c = new Point(x, y);
        if (node.IsDone)
        {
            var r = row.Depth == 0 ? 7.5 : 6.5;
            dc.DrawEllipse(brush, null, c, r, r);
            var tick = new StreamGeometry();
            using (var g = tick.Open())
            {
                g.BeginFigure(new Point(x - 3.2, y + 0.2), false, false);
                g.LineTo(new Point(x - 0.9, y + 2.6), true, true);
                g.LineTo(new Point(x + 3.4, y - 2.6), true, true);
            }
            tick.Freeze();
            dc.DrawGeometry(null, TickPen, tick);
        }
        else if (row.Depth == 0)
        {
            dc.DrawEllipse(Hole, FrozenPen(brush, 3), c, 6.5, 6.5);
            dc.DrawEllipse(brush, null, c, 2.5, 2.5);
        }
        else
        {
            var r = row.Depth == 1 ? 4.5 : 3.5;
            dc.DrawEllipse(Hole, FrozenPen(brush, 2), c, r, r);
        }
    }

    /// <summary>From the parent's column into the node: across from the line (├), or down and round the corner (└).</summary>
    private static Geometry Branch(double fromX, double toX, double y, bool fromAbove)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            if (fromAbove)
            {
                ctx.BeginFigure(new Point(fromX, 0), false, false);
                ctx.LineTo(new Point(fromX, y - Corner), true, true);
                ctx.QuadraticBezierTo(new Point(fromX, y), new Point(fromX + Corner, y), true, true);
            }
            else ctx.BeginFigure(new Point(fromX, y), false, false);
            ctx.LineTo(new Point(toX, y), true, true);
        }
        g.Freeze();
        return g;
    }

    /// <summary>A column's line: the project's thickest, tasks thinner, sub-tasks thinnest.</summary>
    private static Pen PenFor(Brush brush, int column) => FrozenPen(brush, column switch { 0 => 2.5, 1 => 2.0, _ => 1.5 });

    private static Brush Faint(Brush brush, double opacity)
    {
        var b = brush.Clone();
        b.Opacity = opacity;
        b.Freeze();
        return b;
    }

    private static Brush Frozen(Color colour)
    {
        var b = new SolidColorBrush(colour);
        b.Freeze();
        return b;
    }

    private static Pen FrozenPen(Brush brush, double width)
    {
        var p = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        p.Freeze();
        return p;
    }
}
