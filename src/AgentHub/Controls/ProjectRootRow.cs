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
    public const double RowHeight = 34;
    /// <summary>The widest a box gets; a longer title is cut short (the whole of it is in the tooltip).</summary>
    public const double BoxWidth = 290;
    public const double LaneGap = 14;

    private static readonly Brush Muted = Freeze("#7E8CA6"), Dim = Freeze("#5F6F89"), Text = Freeze("#E6EDF7"), DoneGreen = Freeze("#6EE7B7");
    private static readonly Brush DateText = Freeze("#9AA8BE"), DayRule = Freeze("#16212F"), Back = Freeze("#0A111B");
    private static readonly Brush ProjectBox = Freeze("#16202F"), TaskBox = Freeze("#111A27"), DoneBox = Freeze("#0D141E"), BadgeBack = Freeze("#16202F");
    private static readonly Brush SelectedBox = Freeze("#122236");

    /// <summary>How far the columns are scrolled sideways; the date column moves back by as much so it stays in view. Inherited from the list.</summary>
    public static readonly DependencyProperty ShiftProperty = DependencyProperty.RegisterAttached(
        "Shift", typeof(double), typeof(ProjectRootRow),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.Inherits, (d, e) => { if (d is ProjectRootRow row) row._dateShift.X = (double)e.NewValue; }));

    public static void SetShift(DependencyObject d, double value) => d.SetValue(ShiftProperty, value);
    public static double GetShift(DependencyObject d) => (double)d.GetValue(ShiftProperty);

    public static double LaneWidth(ProjectLane lane) => RootGutter.WidthFor(lane.Columns) + BoxWidth + LaneGap;

    private readonly TranslateTransform _dateShift = new();
    private readonly List<(string Id, Border Box, PlanNode Node, int Depth)> _boxes = [];

    public ProjectRootRow()
    {
        DataContextChanged += (_, _) => Build();
    }

    /// <summary>Shows which box is selected without building the row again.</summary>
    public void ShowSelected(string? nodeId)
    {
        foreach (var (id, box, node, depth) in _boxes) Paint(box, node, depth, id == nodeId);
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
                box.MaxWidth = Math.Max(80, LaneWidth(lane) - RootGutter.WidthFor(cell.Depth + 1) - LaneGap);
                dock.Children.Add(box);
            }
            else dock.Children.Add(new Border());
            Grid.SetColumn(dock, l + 1);
            grid.Children.Add(dock);
        }

        var date = DatePanel(row.FirstOfDay ? Day(row.Time) : null, Time(row.Time));
        date.RenderTransform = _dateShift;
        _dateShift.X = GetShift(this);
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
        var panel = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
        var title = Short(node.Title);

        var check = new CheckBox { IsChecked = node.IsDone, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = node.IsDone ? "Done: untick to open it again" : "Tick off: done now" };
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
        var add = Tool("＋", cell.Depth == 0 ? "Add a task to this project" : "Add a sub-task under this", () => host.AddUnder(project, node));
        System.Windows.Automation.AutomationProperties.SetName(add, "Add under: " + title);
        Right(add);
        if (cell.HasChildren)
        {
            var toggle = Tool(cell.Collapsed ? "▸" : "▾", cell.Collapsed ? "Open: show what is under it" : "Close: hide what is under it", () => host.ToggleCollapsed(node));
            System.Windows.Automation.AutomationProperties.SetName(toggle, (cell.Collapsed ? "Open: " : "Close: ") + title);
            Right(toggle);
        }
        if (cell.Collapsed) Right(Badge($"+{cell.HiddenCount} · {cell.HiddenDone} done", $"{cell.HiddenCount} hidden under it, {cell.HiddenDone} of them done"));
        if (!string.IsNullOrWhiteSpace(node.Notes))
            Right(new TextBlock { Text = "✎", Margin = new Thickness(6, 0, 2, 0), Foreground = Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, ToolTip = node.Notes });
        if (cell.Depth == 0 && node.Archived) Right(Badge("archived", null));
        if (node.Done is { } done)
            Right(new TextBlock
            {
                Text = $"✓ {DoneDay(done)}", Margin = new Thickness(8, 0, 2, 0), Foreground = DoneGreen, Opacity = 0.8, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"Done {done.ToLocalTime():yyyy-MM-dd HH:mm}, after {Span(done - node.Created)}",
            });

        var started = $"Started {node.Created.ToLocalTime():yyyy-MM-dd HH:mm}";
        panel.Children.Add(new TextBlock
        {
            Text = node.Title.Length == 0 ? "(untitled)" : node.Title,
            FontSize = cell.Depth == 0 ? 14 : 13,
            FontWeight = cell.Depth == 0 ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = node.IsDone ? Dim : Text,
            TextDecorations = node.IsDone ? TextDecorations.Strikethrough : null,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = node.Title + "\n" + started + (cell.Depth == 0 && !string.IsNullOrWhiteSpace(node.Folder) ? "\n" + node.Folder : "")
                      + (string.IsNullOrWhiteSpace(node.Notes) ? "" : "\n\n" + node.Notes),
        });

        var box = new Border
        {
            Child = panel,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 0, 4, 0),
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
        };
        box.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) host.Edit(project, node);
            else host.Select(project, node);
            e.Handled = true;
        };
        _boxes.Add((node.Id, box, node, cell.Depth));
        box.Tag = cell.ColourIndex;
        return box;
    }

    /// <summary>The project's colour on its edge, quieter once done; the accent when selected.</summary>
    private static void Paint(Border box, PlanNode node, int depth, bool selected)
    {
        if (selected)
        {
            box.SetResourceReference(BorderBrushProperty, "AccentBrush");
            box.BorderThickness = new Thickness(2);
            box.Background = SelectedBox;
            return;
        }
        var edge = RootGutter.ProjectBrush((int)box.Tag).Clone();
        edge.Opacity = node.IsDone ? 0.35 : depth == 0 ? 0.9 : 0.6;
        edge.Freeze();
        box.BorderBrush = edge;
        box.BorderThickness = new Thickness(depth == 0 ? 1.5 : 1);
        box.Background = node.IsDone ? DoneBox : depth == 0 ? ProjectBox : TaskBox;
    }

    /// <summary>The names over the columns: each project in its colour, with what is open and done in it.</summary>
    public static FrameworkElement Header(RootLayout layout, Action<PlanNode> select)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var lane in layout.Lanes)
        {
            var p = lane.Project;
            var under = p.SelfAndDescendants().Skip(1).ToList();
            var name = new TextBlock
            {
                Text = p.Title.Length == 0 ? "(untitled)" : p.Title, FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = RootGutter.ProjectBrush(lane.ColourIndex), TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var counts = new TextBlock
            {
                Text = $"{under.Count(n => !n.IsDone)} open · {under.Count(n => n.IsDone)} done{(p.Archived ? " · archived" : "")}",
                FontSize = 10, Foreground = Muted, Margin = new Thickness(0, 1, 0, 0),
            };
            var cell = new Border
            {
                Width = LaneWidth(lane), Padding = new Thickness(RootGutter.X(0) - 4, 4, LaneGap, 6), Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = new StackPanel { Children = { name, counts } },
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

    private static UIElement Badge(string text, string? tip) => new Border
    {
        Margin = new Thickness(8, 0, 2, 0), Padding = new Thickness(6, 0, 6, 1), CornerRadius = new CornerRadius(4),
        Background = BadgeBack, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip,
        Child = new TextBlock { Text = text, Foreground = Muted, FontSize = 10, FontWeight = FontWeights.SemiBold },
    };

    private static Button Tool(string content, string tip, Action click)
    {
        var b = new Button { Content = content, ToolTip = tip, Width = 22, Height = 22, Padding = new Thickness(0), Margin = new Thickness(0), FontSize = 12, Focusable = false };
        b.SetResourceReference(StyleProperty, "RowTool");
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
