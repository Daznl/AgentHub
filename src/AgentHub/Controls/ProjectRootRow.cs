using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AgentHub.Services.Projects;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Cursors = System.Windows.Input.Cursors;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragDrop = System.Windows.DragDrop;

namespace AgentHub.Controls;

/// <summary>What a row asks the Projects window to do.</summary>
public interface IProjectRowHost
{
    /// <summary>The selected node's id, or null.</summary>
    string? SelectedNode { get; }
    void Select(PlanNode project, PlanNode node);
    /// <summary>Double-click on a box: select it and start renaming it.</summary>
    void Edit(PlanNode project, PlanNode node);
    void ToggleCollapsed(PlanNode node);
    void SetDone(PlanNode project, PlanNode node, bool done);
    void AddUnder(PlanNode project, PlanNode node);
    /// <summary>Waits on…: the next box clicked is the one this node waits on.</summary>
    void StartLink(PlanNode project, PlanNode node);
    /// <summary>Waiting on something the tree does not name, on or off.</summary>
    void SetWaiting(PlanNode project, PlanNode node, bool waiting);
    /// <summary>Postponed: on hold, with everything open under it, on or off.</summary>
    void SetOnHold(PlanNode project, PlanNode node, bool onHold);
    /// <summary>Stops it waiting: its links and the hand-set wait go.</summary>
    void ClearWaits(PlanNode project, PlanNode node);
}

/// <summary>One item of the list: the row, the layout it belongs to (for the columns' widths), and who handles its buttons.</summary>
public sealed record RootRowView(RootRow Row, RootLayout Layout, IProjectRowHost Host);

/// <summary>
/// One row of the Projects window, built from its <see cref="RootRowView"/>: the date on the left, then a column per
/// project, each holding that project's node for the row (lines, and its box on the end of a twig: tick box, title, when
/// it was done, open or close what is under it, add under it) or the lines passing down to its next node. The date column
/// stays put while the columns scroll sideways (<see cref="ShiftProperty"/>).
/// </summary>
public sealed class ProjectRootRow : Border
{
    public const double DateWidth = 112;
    public const double RowHeight = 42;
    /// <summary>The widest a box gets; a longer title is cut short (the whole of it is in the tooltip).</summary>
    public const double BoxWidth = 290;
    /// <summary>Room right of each column's boxes, where the arrows between waiting tasks run.</summary>
    public const double LaneGap = 30;
    /// <summary>A box's height inside its row.</summary>
    public const double BoxHeight = 28;
    /// <summary>What a dragged box carries: "project id|node id|where in the box it was picked up (x)".</summary>
    public const string DragFormat = "AgentHub.PlanNode";

    private static readonly Brush Muted = Freeze("#7E8CA6"), Dim = Freeze("#5F6F89");
    private static readonly Brush DateText = Freeze("#9AA8BE"), DayRule = Freeze("#16212F"), Back = Freeze("#0A111B");
    private static readonly Brush BadgeBack = Freeze("#2E000000");

    /// <summary>How far the columns are scrolled sideways; the date column moves back by as much so it stays in view. Inherited from the list.</summary>
    public static readonly DependencyProperty ShiftProperty = DependencyProperty.RegisterAttached(
        "Shift", typeof(double), typeof(ProjectRootRow),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.Inherits, (d, _) => { if (d is ProjectRootRow row) row.Place(); }));

    /// <summary>How big the rows are drawn: 1 is full size, less zooms out so more of the year fits. Inherited from the list.</summary>
    public static readonly DependencyProperty ZoomProperty = DependencyProperty.RegisterAttached(
        "Zoom", typeof(double), typeof(ProjectRootRow),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.Inherits, (d, _) => { if (d is ProjectRootRow row) row.Place(); }));

    public static void SetZoom(DependencyObject d, double value) => d.SetValue(ZoomProperty, value);
    public static double GetZoom(DependencyObject d) => (double)d.GetValue(ZoomProperty);

    public static void SetShift(DependencyObject d, double value) => d.SetValue(ShiftProperty, value);
    public static double GetShift(DependencyObject d) => (double)d.GetValue(ShiftProperty);

    public static double LaneWidth(ProjectLane lane) => RootGutter.WidthFor(lane.Columns) + BoxWidth + LaneGap;

    /// <summary>Where a box at <paramref name="depth"/> starts and ends inside its column: every box of a column ends at the same edge.</summary>
    public static double BoxLeft(int depth) => RootGutter.WidthFor(depth + 1);
    public static double BoxRight(ProjectLane lane) => LaneWidth(lane) - LaneGap;

    private readonly TranslateTransform _dateShift = new();
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly List<(string Id, Border Box, RootCell Cell)> _boxes = [];

    public ProjectRootRow()
    {
        LayoutTransform = _scale;
        DataContextChanged += (_, _) => Build();
    }

    /// <summary>Applies the zoom, and keeps the date column in view: the sideways scroll is in zoomed pixels, the shift inside the row is not.</summary>
    private void Place()
    {
        var zoom = GetZoom(this);
        _scale.ScaleX = _scale.ScaleY = zoom;
        _dateShift.X = GetShift(this) / zoom;
    }

    /// <summary>Shows which box is selected without building the row again.</summary>
    public void ShowSelected(string? nodeId)
    {
        foreach (var (id, box, cell) in _boxes) Paint(box, cell, id == nodeId);
    }

    private void Build()
    {
        Child = null;
        _boxes.Clear();
        if (DataContext is not RootRowView view) return;
        var row = view.Row;
        Height = RowHeight;
        // A faint rule above each new day, across every column.
        BorderBrush = DayRule;
        BorderThickness = new Thickness(0, row.FirstOfDay ? 1 : 0, 0, 0);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(DateWidth) });
        foreach (var lane in view.Layout.Lanes) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LaneWidth(lane)) });

        for (var l = 0; l < row.Cells.Count; l++)
        {
            if (row.Cells[l] is not { } cell) continue;
            var lane = view.Layout.Lanes[l];
            var dock = new DockPanel { LastChildFill = true };
            var gutter = new RootGutter { Cell = cell, Columns = cell.IsPass ? Math.Max(1, cell.Depth) : cell.Depth + 1 };
            DockPanel.SetDock(gutter, Dock.Left);
            dock.Children.Add(gutter);
            if (!cell.IsPass)
            {
                var box = NodeBox(view, cell);
                box.Width = Math.Max(80, BoxRight(lane) - BoxLeft(cell.Depth));
                dock.Children.Add(box);
            }
            else dock.Children.Add(new Border());
            Grid.SetColumn(dock, l + 1);
            grid.Children.Add(dock);
        }

        var date = DatePanel(row.FirstOfDay ? Day(row.Time) : null, Time(row.Time));
        date.RenderTransform = _dateShift;
        Place();
        Panel.SetZIndex(date, 1);
        grid.Children.Add(date);
        Child = grid;
        ShowSelected(view.Host.SelectedNode);
    }

    private static Border DatePanel(string? day, string time)
    {
        var panel = new DockPanel { Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, LastChildFill = false };
        var t = new TextBlock { Text = time, Foreground = Dim, FontSize = 11, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas") };
        DockPanel.SetDock(t, Dock.Right);
        panel.Children.Add(t);
        if (day is not null)
            panel.Children.Add(new TextBlock { Text = day, Foreground = DateText, FontSize = 11, FontWeight = FontWeights.SemiBold });
        return new Border { Background = Back, Child = panel };
    }

    private static string Day(DateTimeOffset t)
    {
        var local = t.ToLocalTime();
        return local.Year == DateTime.Now.Year ? local.ToString("ddd d MMM", CultureInfo.CurrentCulture) : local.ToString("d MMM yy", CultureInfo.CurrentCulture);
    }

    private static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string DoneDay(DateTimeOffset t)
    {
        var local = t.ToLocalTime();
        return local.Year == DateTime.Now.Year ? local.ToString("d MMM", CultureInfo.CurrentCulture) : local.ToString("d MMM yy", CultureInfo.CurrentCulture);
    }

    private Border NodeBox(RootRowView view, RootCell cell)
    {
        var node = cell.Node!;
        var project = cell.Project;
        var host = view.Host;
        var states = view.Layout.States;
        var ink = TaskPaint.Ink(cell.State, cell.Depth == 0, cell.HasChildren);
        var panel = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
        var title = Short(node.Title);

        var check = new CheckBox
        {
            IsChecked = node.IsDone, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = node.IsDone ? "Complete: untick to open it again" : node.Children.Count > 0 ? "Tick off: done now, with everything under it" : "Tick off: done now",
        };
        check.SetResourceReference(StyleProperty, "BoxCheck");
        System.Windows.Automation.AutomationProperties.SetName(check, "Done: " + title);
        check.Click += (_, _) => host.SetDone(project, node, check.IsChecked == true);
        DockPanel.SetDock(check, Dock.Left);
        panel.Children.Add(check);

        // Right-hand pieces, outermost first.
        void Right(UIElement e)
        {
            DockPanel.SetDock(e, Dock.Right);
            panel.Children.Add(e);
        }
        var add = Tool("＋", cell.Depth == 0 ? "Add a task to this project" : "Add a sub-task under this", ink, () => host.AddUnder(project, node));
        System.Windows.Automation.AutomationProperties.SetName(add, "Add under: " + title);
        Right(add);
        if (cell.HasChildren)
        {
            var toggle = Tool(cell.Collapsed ? "▸" : "▾", cell.Collapsed ? "Open: show what is under it" : "Close: hide what is under it", ink, () => host.ToggleCollapsed(node));
            System.Windows.Automation.AutomationProperties.SetName(toggle, (cell.Collapsed ? "Open: " : "Close: ") + title);
            Right(toggle);
        }
        if (cell.Collapsed) Right(Badge($"+{cell.HiddenCount} · {cell.HiddenDone} done", $"{cell.HiddenCount} hidden under it, {cell.HiddenDone} of them done", ink));
        if (!string.IsNullOrWhiteSpace(node.Notes))
            Right(new TextBlock { Text = "✎", Margin = new Thickness(6, 0, 2, 0), Foreground = ink, Opacity = 0.75, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, ToolTip = node.Notes });
        if (cell.Depth == 0 && node.Archived) Right(Badge("archived", null, ink));
        var waitsOn = states.Targets(node).ToList();
        var holding = waitsOn.Count(t => !t.IsDone);
        if (!node.IsDone && node.OnHold) Right(Badge("on hold", "Postponed: on hold with everything open under it. H or right-click takes it off hold.", ink));
        else if (!node.IsDone && (node.Waiting || holding > 0))
            Right(Badge(node.Waiting ? "waiting" : $"waits on {holding}", WaitText(node, waitsOn), ink));
        if (node.Done is { } done)
            Right(new TextBlock
            {
                Text = $"✓ {DoneDay(done)}", Margin = new Thickness(8, 0, 2, 0), Foreground = ink, Opacity = 0.8, FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"Done {done.ToLocalTime():yyyy-MM-dd HH:mm}, after {Span(done - node.Created)}",
            });

        var started = $"Started {node.Created.ToLocalTime():yyyy-MM-dd HH:mm}";
        panel.Children.Add(new TextBlock
        {
            Text = node.Title.Length == 0 ? "(untitled)" : node.Title,
            FontSize = cell.Depth == 0 ? 14 : 13,
            FontWeight = cell.Depth == 0 ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = ink,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = node.Title + "\n" + started + " · " + TaskPaint.Name(cell.State)
                      + (cell.Depth == 0 && !string.IsNullOrWhiteSpace(node.Folder) ? "\n" + node.Folder : "")
                      + (string.IsNullOrWhiteSpace(node.Notes) ? "" : "\n\n" + node.Notes),
        });

        var box = new Border
        {
            Child = panel,
            CornerRadius = new CornerRadius(6),
            Height = BoxHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ContextMenu = Menu(host, project, node, states, waitsOn),
        };
        Point? pressed = null;
        box.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) host.Edit(project, node);
            else host.Select(project, node);
            pressed = e.ClickCount == 1 ? e.GetPosition(box) : null;
            e.Handled = true;
        };
        box.MouseLeftButtonUp += (_, _) => pressed = null;
        // Drag a task up or down to move it on the time line, sideways to change its level or project. A project stays put.
        if (cell.Depth > 0)
            box.MouseMove += (_, e) =>
            {
                if (pressed is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
                var at = e.GetPosition(box);
                if (Math.Abs(at.Y - from.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(at.X - from.X) < SystemParameters.MinimumHorizontalDragDistance) return;
                pressed = null;
                DragDrop.DoDragDrop(box, new DataObject(DragFormat, $"{project.Id}|{node.Id}|{from.X.ToString(CultureInfo.InvariantCulture)}"), DragDropEffects.Move);
            };
        _boxes.Add((node.Id, box, cell));
        return box;
    }

    private static string WaitText(PlanNode node, IReadOnlyList<PlanNode> waitsOn)
    {
        var lines = new List<string>();
        if (node.Waiting) lines.Add("Waiting on something outside the tree");
        foreach (var t in waitsOn) lines.Add((t.IsDone ? "✓ " : "⇠ ") + "Waits on “" + Short(t.Title) + "”" + (t.IsDone ? " (complete)" : ""));
        return string.Join("\n", lines);
    }

    private static ContextMenu Menu(IProjectRowHost host, PlanNode project, PlanNode node, StateMap states, IReadOnlyList<PlanNode> waitsOn)
    {
        var menu = new ContextMenu();
        var link = new MenuItem { Header = "Waits on… (W)", ToolTip = "Then click the task it waits on: an arrow shows the wait" };
        link.Click += (_, _) => host.StartLink(project, node);
        menu.Items.Add(link);
        var waiting = new MenuItem { Header = "Waiting on something else", IsCheckable = true, IsChecked = node.Waiting, ToolTip = "Dependent on something the tree does not name: a person, a supplier" };
        waiting.Click += (_, _) => host.SetWaiting(project, node, waiting.IsChecked);
        menu.Items.Add(waiting);
        var hold = new MenuItem { Header = "On hold (H)", IsCheckable = true, IsChecked = node.OnHold, ToolTip = "Postponed: purple, with everything open under it, until taken off hold" };
        hold.Click += (_, _) => host.SetOnHold(project, node, hold.IsChecked);
        menu.Items.Add(hold);
        if (node.Waiting || waitsOn.Count > 0)
        {
            var clear = new MenuItem { Header = "Stop waiting" };
            clear.Click += (_, _) => host.ClearWaits(project, node);
            menu.Items.Add(clear);
        }
        return menu;
    }

    /// <summary>
    /// Filled with its state's metal. Only the project's own box has an edge in its colour (the lines beside the
    /// tasks carry it below); a task has none. The accent edge when selected, the padding giving back what the edge
    /// takes so the title does not jump.
    /// </summary>
    private static void Paint(Border box, RootCell cell, bool selected)
    {
        box.Background = TaskPaint.Fill(cell.State, cell.Depth == 0, cell.HasChildren);
        double edge;
        if (selected)
        {
            box.SetResourceReference(BorderBrushProperty, "AccentBrush");
            edge = 3;
        }
        else
        {
            box.BorderBrush = RootGutter.ProjectBrush(cell.ColourIndex);
            edge = cell.Depth == 0 ? 3 : 0;
        }
        box.BorderThickness = new Thickness(edge);
        box.Padding = new Thickness(11 - edge, 0, 7 - edge, 0);
    }

    /// <summary>The names over the columns: each project in its colour, its own state, and how many of its tasks stand where.</summary>
    public static FrameworkElement Header(RootLayout layout, Action<PlanNode> select)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var lane in layout.Lanes)
        {
            var p = lane.Project;
            var state = layout.States.Of(p);
            var under = p.SelfAndDescendants().Skip(1).Select(layout.States.Of).ToList();
            var chip = new Border
            {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = TaskPaint.Fill(state, isProject: true, hasChildren: p.Children.Count > 0), BorderBrush = RootGutter.ProjectBrush(lane.ColourIndex), BorderThickness = new Thickness(1.5),
                ToolTip = "The project is " + TaskPaint.Name(state),
            };
            var name = new TextBlock
            {
                Text = p.Title.Length == 0 ? "(untitled)" : p.Title, FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = RootGutter.ProjectBrush(lane.ColourIndex), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            var title = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(chip, Dock.Left);
            title.Children.Add(chip);
            title.Children.Add(name);
            var counts = new TextBlock
            {
                Text = $"{under.Count(s => s == TaskState.Active)} active · {under.Count(s => s == TaskState.Waiting)} dependent · {under.Count(s => s == TaskState.OnHold)} on hold · {under.Count(s => s == TaskState.Complete)} complete{(p.Archived ? " · archived" : "")}",
                FontSize = 10, Foreground = Muted, Margin = new Thickness(19, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var cell = new Border
            {
                Width = LaneWidth(lane), Padding = new Thickness(RootGutter.X(0) - 4, 4, LaneGap, 6), Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new StackPanel { Children = { title, counts } },
                ToolTip = p.Title + (string.IsNullOrWhiteSpace(p.Folder) ? "" : "\n" + p.Folder) + "\nClick to select the project",
            };
            cell.MouseLeftButtonDown += (_, e) => { select(p); e.Handled = true; };
            panel.Children.Add(cell);
        }
        return panel;
    }

    /// <summary>How long something took, in the largest unit that reads well.</summary>
    public static string Span(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalMinutes < 1) return "under a minute";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} h";
        if (span.TotalDays < 60) return $"{(int)span.TotalDays} d";
        return $"{(int)(span.TotalDays / 30.4)} months";
    }

    private static UIElement Badge(string text, string? tip, Brush ink) => new Border
    {
        Margin = new Thickness(8, 0, 2, 0), Padding = new Thickness(6, 0, 6, 1), CornerRadius = new CornerRadius(4),
        Background = BadgeBack, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip,
        Child = new TextBlock { Text = text, Foreground = ink, FontSize = 10, FontWeight = FontWeights.SemiBold },
    };

    private static Button Tool(string content, string tip, Brush ink, Action click)
    {
        var b = new Button { Content = content, ToolTip = tip, Width = 22, Height = 22, Padding = new Thickness(0), Margin = new Thickness(0), FontSize = 12, FontWeight = FontWeights.Bold, Focusable = false };
        b.SetResourceReference(StyleProperty, "RowTool");
        b.Foreground = ink;
        b.Click += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private static string Short(string text, int max = 60) => text.Length > max ? text[..max] + "…" : text;

    private static SolidColorBrush Freeze(string hex)
    {
        var brush = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
