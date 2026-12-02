using System.Windows;
using System.Windows.Media;
using AgentHub.Services.Projects;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AgentHub.Controls;

/// <summary>
/// The arrows between waiting tasks, drawn over the Projects list: from the task that waits to the one it waits on, red
/// while it still holds the task up, gold once either end is done (kept, so the history stays). A task inside a closed box draws from or to that box. The list
/// is virtualised (only rows on screen exist), so the arrows are worked out from the layout and the scroll position, not
/// from the boxes themselves; every box of a column ends at the same edge (<see cref="ProjectRootRow.BoxRight"/>), and
/// arrows run in the gap right of it.
/// </summary>
public sealed class WaitArrows : FrameworkElement
{
    private static readonly Brush Halo = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xC0, 0x0A, 0x11, 0x1B)));

    private RootLayout _layout = new([], []);
    private double _left, _top, _width, _height, _zoom = 1;

    public WaitArrows()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    /// <summary>Draws again for <paramref name="layout"/> at <paramref name="zoom"/>, scrolled to (<paramref name="left"/>, <paramref name="top"/>) in a viewport of the given size (all in zoomed pixels).</summary>
    public void Show(RootLayout layout, double left, double top, double width, double height, double zoom = 1)
    {
        _layout = layout;
        (_left, _top, _width, _height, _zoom) = (left, top, width, height, zoom);
        InvalidateVisual();
    }

    private (int Row, int Lane, int Depth, string Text)? _drop;
    private static readonly Brush DropBrush = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2F, 0xD4, 0xF5)));
    private static readonly Brush DropText = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x06, 0x1A, 0x22)));

    /// <summary>While a box is dragged: a line where it would land, indented to the level it would take, with where and when. Null hides it.</summary>
    public void ShowDrop((int Row, int Lane, int Depth, string Text)? drop)
    {
        if (_drop == drop) return;
        _drop = drop;
        InvalidateVisual();
    }

    private void DrawDrop(DrawingContext dc)
    {
        if (_drop is not { } d || d.Lane >= _layout.Lanes.Count || d.Row >= _layout.Rows.Count) return;
        var laneX = ProjectRootRow.DateWidth + _layout.Lanes.Take(d.Lane).Sum(ProjectRootRow.LaneWidth);
        var y = (d.Row * ProjectRootRow.RowHeight + ProjectRootRow.RowHeight / 2) * _zoom - _top;
        var x1 = (laneX + ProjectRootRow.BoxLeft(d.Depth)) * _zoom - _left;
        var x2 = (laneX + ProjectRootRow.BoxRight(_layout.Lanes[d.Lane])) * _zoom - _left;
        var pen = new Pen(DropBrush, 2) { DashStyle = DashStyles.Dash };
        pen.Freeze();
        dc.DrawLine(pen, new Point(x1, y), new Point(x2, y));
        var text = new FormattedText(d.Text, System.Globalization.CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"), 11, DropText, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var pill = new Rect(x2 - text.Width - 14, y - 9, text.Width + 12, 18);
        dc.DrawRoundedRectangle(DropBrush, null, pill, 4, 4);
        dc.DrawText(text, new Point(pill.X + 6, pill.Y + (18 - text.Height) / 2));
    }

    /// <summary>One arrow's ends, in the list's content coordinates (before scrolling), or null when either end is hidden or both share a box.</summary>
    public static (Point From, Point To, ArrowWay Way, bool Open)? Route(RootLayout layout, PlanNode from, PlanNode to)
    {
        if (layout.FindShown(from) is not { } a || layout.FindShown(to) is not { } b) return null;
        if (a.Row == b.Row && a.Lane == b.Lane) return null;
        double LaneX(int lane) => ProjectRootRow.DateWidth + layout.Lanes.Take(lane).Sum(ProjectRootRow.LaneWidth);
        double Mid(int row) => row * ProjectRootRow.RowHeight + ProjectRootRow.RowHeight / 2;
        Point Left(int row, int lane, int depth) => new(LaneX(lane) + ProjectRootRow.BoxLeft(depth), Mid(row));
        Point Right(int row, int lane) => new(LaneX(lane) + ProjectRootRow.BoxRight(layout.Lanes[lane]), Mid(row));
        // Red only while it still holds the task up; kept, in gold, once either end is done, so the history stays.
        var open = !to.IsDone && !from.IsDone;
        // Never back over either box: right end to left end across to a column on the right, left end to right end across
        // to one on the left, and within a column right end to right end, round through the gap beside it.
        return b.Lane > a.Lane ? (Right(a.Row, a.Lane), Left(b.Row, b.Lane, b.Cell.Depth), ArrowWay.Right, open)
            : b.Lane < a.Lane ? (Left(a.Row, a.Lane, a.Cell.Depth), Right(b.Row, b.Lane), ArrowWay.Left, open)
            : (Right(a.Row, a.Lane), Right(b.Row, b.Lane), ArrowWay.Round, open);
    }

    /// <summary>Which way an arrow goes: to a column on the right, to one on the left, or round within its own column.</summary>
    public enum ArrowWay { Right, Left, Round }

    protected override void OnRender(DrawingContext dc)
    {
        if (_layout.Rows.Count == 0) return;
        // Keep clear of the date column on the left, which stays in view.
        var dates = ProjectRootRow.DateWidth * _zoom;
        dc.PushClip(new RectangleGeometry(new Rect(dates, 0, Math.Max(0, _width - dates), Math.Max(0, _height))));
        var shift = new Vector(-_left, -_top);
        foreach (var (from, to) in _layout.States.Links())
        {
            if (Route(_layout, from, to) is not { } r) continue;
            var a = new Point(r.From.X * _zoom, r.From.Y * _zoom) + shift;
            var b = new Point(r.To.X * _zoom, r.To.Y * _zoom) + shift;
            // Skip arrows wholly above or below the viewport.
            if (Math.Max(a.Y, b.Y) < -40 || Math.Min(a.Y, b.Y) > _height + 40) continue;
            var reach = (22 + Math.Min(10, Math.Abs(b.Y - a.Y) / 40)) * Math.Max(0.4, _zoom);
            var c1 = new Point(r.Way == ArrowWay.Left ? a.X - reach : a.X + reach, a.Y);
            var c2 = new Point(r.Way == ArrowWay.Right ? b.X - reach : b.X + reach, b.Y);
            var curve = new StreamGeometry();
            using (var g = curve.Open())
            {
                g.BeginFigure(a, false, false);
                g.BezierTo(c1, c2, b, true, true);
            }
            curve.Freeze();
            var brush = r.Open ? TaskPaint.ArrowOpen : TaskPaint.ArrowDone;
            var pen = new Pen(brush, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.PushOpacity(r.Open ? 1 : 0.85);
            dc.DrawGeometry(null, new Pen(Halo, 5), curve);
            dc.DrawGeometry(null, pen, curve);
            dc.DrawEllipse(brush, null, a, 3 * Math.Max(0.5, _zoom), 3 * Math.Max(0.5, _zoom));
            dc.DrawGeometry(brush, null, Head(c2, b, Math.Max(0.8, _zoom)));
            dc.Pop();
        }
        DrawDrop(dc);
        dc.Pop();
    }

    /// <summary>An arrowhead at <paramref name="tip"/>, pointing along the curve's last stretch from <paramref name="towards"/>.</summary>
    private static Geometry Head(Point towards, Point tip, double scale)
    {
        var d = tip - towards;
        if (d.Length < 0.01) d = new Vector(-1, 0);
        d.Normalize();
        var n = new Vector(-d.Y, d.X);
        var back = tip - d * 9 * scale;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(tip, true, true);
            ctx.LineTo(back + n * 4.5 * scale, true, true);
            ctx.LineTo(back - n * 4.5 * scale, true, true);
        }
        g.Freeze();
        return g;
    }

    private static Brush Frozen(Brush b)
    {
        b.Freeze();
        return b;
    }
}
