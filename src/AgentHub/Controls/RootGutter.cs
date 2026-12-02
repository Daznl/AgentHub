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
/// Draws one row's share of the project roots (see <see cref="ProjectRoots"/>): every root running through the row, the
/// curve where a root branches off its parent, and the row's markers. Each project has one colour (the Timeline's branch
/// colours); projects draw thick, tasks thinner, sub-tasks thinnest, and a root carrying on past its tick only to feed
/// what grows under it is drawn faint.
/// </summary>
public sealed class RootGutter : FrameworkElement
{
    public const double LaneWidth = 16;
    private const double LeftPad = 10;
    private const double RightPad = 8;

    private static readonly Brush Hole = Frozen(Color.FromRgb(0x0A, 0x11, 0x1B));
    private static readonly Brush TickBrush = Frozen(Color.FromRgb(0x06, 0x0B, 0x12));
    private static readonly Pen TickPen = FrozenPen(TickBrush, 1.8);

    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(RootRow), typeof(RootGutter), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LanesProperty = DependencyProperty.Register(
        nameof(Lanes), typeof(int), typeof(RootGutter),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public RootRow? Row
    {
        get => (RootRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    /// <summary>Lanes in the whole layout, so every row's gutter has the same width and the text lines up.</summary>
    public int Lanes
    {
        get => (int)GetValue(LanesProperty);
        set => SetValue(LanesProperty, value);
    }

    public static double WidthFor(int lanes) => LeftPad + LaneWidth * Math.Max(0, lanes - 1) + RightPad + 6;

    /// <summary>A project's colour by its <see cref="RootRow.ColourIndex"/>: the Timeline's branch colours, trunk grey left out.</summary>
    public static Brush ProjectBrush(int colourIndex) => TimelineGutter.LaneBrush(colourIndex + 1);

    public static double X(int lane) => LeftPad + lane * LaneWidth;

    protected override Size MeasureOverride(Size availableSize) => new(WidthFor(Lanes), 0);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (Row is not { } row || ActualHeight <= 0) return;
        var h = ActualHeight;
        var y = Math.Round(h / 2);

        // The twig from the row's node out to its box, under the roots it crosses.
        if (row.Node is not null && row.Kind is RootRowKind.Start or RootRowKind.End)
        {
            var twig = new Pen(Faint(ProjectBrush(row.ColourIndex), row.Kind == RootRowKind.Start ? 0.7 : 0.35), row.Kind == RootRowKind.Start ? 1.5 : 1);
            twig.Freeze();
            dc.DrawLine(twig, new Point(X(row.Lane), y), new Point(ActualWidth, y));
        }

        // Lines next, markers over them.
        foreach (var line in row.Lines)
        {
            var pen = PenFor(line);
            var x = X(line.Lane);
            var top = line.FromTop ? 0 : y;
            var bottom = line.ToBottom ? h : y;
            if (line.ForkFrom >= 0)
            {
                // Out of the parent's root above, bending down into this node: a root branching sideways.
                var px = X(line.ForkFrom);
                var fork = new StreamGeometry();
                using (var g = fork.Open())
                {
                    g.BeginFigure(new Point(px, 0), false, false);
                    g.BezierTo(new Point(px, y * 0.85), new Point(px + (x - px) * 0.25, y), new Point(x, y), true, true);
                }
                fork.Freeze();
                dc.DrawGeometry(null, pen, fork);
            }
            if (bottom > top) dc.DrawLine(pen, new Point(x, top), new Point(x, bottom));
        }

        foreach (var line in row.Lines)
        {
            var x = X(line.Lane);
            var brush = ProjectBrush(line.ColourIndex);
            var c = new Point(x, y);
            switch (line.Marker)
            {
                case RootMarker.Project:
                    dc.DrawEllipse(Hole, new Pen(brush, 3), c, 6.5, 6.5);
                    dc.DrawEllipse(brush, null, c, 2.5, 2.5);
                    break;
                case RootMarker.Task:
                    var r = line.Depth <= 1 ? 4.5 : 3.5;
                    dc.DrawEllipse(Hole, new Pen(brush, 2), c, r, r);
                    break;
                case RootMarker.Done:
                    dc.DrawEllipse(brush, null, c, 6.5, 6.5);
                    var tick = new StreamGeometry();
                    using (var g = tick.Open())
                    {
                        g.BeginFigure(new Point(x - 3.2, y + 0.2), false, false);
                        g.LineTo(new Point(x - 0.9, y + 2.6), true, true);
                        g.LineTo(new Point(x + 3.4, y - 2.6), true, true);
                    }
                    tick.Freeze();
                    dc.DrawGeometry(null, TickPen, tick);
                    break;
                case RootMarker.Cap:
                    dc.DrawEllipse(Faint(brush), null, c, 2.2, 2.2);
                    break;
                case RootMarker.Open:
                    var arrow = new StreamGeometry();
                    using (var g = arrow.Open())
                    {
                        g.BeginFigure(new Point(x - 4, y - 2), true, true);
                        g.LineTo(new Point(x + 4, y - 2), true, true);
                        g.LineTo(new Point(x, y + 4), true, true);
                    }
                    arrow.Freeze();
                    dc.DrawGeometry(brush, null, arrow);
                    break;
            }
        }
    }

    private static Pen PenFor(RootLine line)
    {
        var brush = ProjectBrush(line.ColourIndex);
        var width = line.Depth switch { 0 => 3.0, 1 => 2.0, _ => 1.5 };
        var pen = new Pen(line.AfterDone ? Faint(brush) : brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (line.AfterDone) pen.DashStyle = new DashStyle([2, 2], 0);
        pen.Freeze();
        return pen;
    }

    private static Brush Faint(Brush brush, double opacity = 0.4)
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
