using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentHub.Services.Projects;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace AgentHub.Controls;

/// <summary>What a row asks the Projects window to do.</summary>
public interface IProjectRowHost
{
    void ToggleCollapsed(PlanNode node);
    void SetDone(PlanNode project, PlanNode node, bool done);
    void AddUnder(PlanNode project, PlanNode node);
}

/// <summary>One item of the outline list: the row, the columns of the whole outline, and who handles its buttons.</summary>
public sealed record RootRowView(RootRow Row, int Columns, IProjectRowHost Host)
{
    public PlanNode? Node => Row.Node;
}

/// <summary>
/// One row of the Projects window, built from its <see cref="RootRowView"/>: the date and time it started on the left, the
/// outline's lines, then its box on the end of a twig: tick box, title, when it was done, open or close what is under
/// it, add under it. A gap row is the space between two projects.
/// </summary>
public sealed class ProjectRootRow : Border
{
    public const double DateWidth = 112;
    public const double NodeHeight = 34, GapHeight = 18;

    private static readonly Brush Muted = Freeze("#7E8CA6"), Dim = Freeze("#5F6F89"), Text = Freeze("#E6EDF7"), DoneGreen = Freeze("#6EE7B7");
    private static readonly Brush DateText = Freeze("#9AA8BE");
    private static readonly Brush ProjectBox = Freeze("#16202F"), TaskBox = Freeze("#111A27"), DoneBox = Freeze("#0D141E"), BadgeBack = Freeze("#16202F");

    public ProjectRootRow()
    {
        DataContextChanged += (_, _) => Build();
    }

    private void Build()
    {
        Child = null;
        if (DataContext is not RootRowView view) return;
        var row = view.Row;
        Height = row.Kind == RootRowKind.Gap ? GapHeight : NodeHeight;
        if (row.Kind == RootRowKind.Gap) return;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(DateWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        AddDate(grid, row.FirstOfDay ? Day(row.Time) : null, Time(row.Time));
        // The gutter is as wide as this row's depth, so each box sits indented under its parent, like a folder tree.
        var gutter = new RootGutter { Row = row, Columns = row.Depth + 1 };
        Grid.SetColumn(gutter, 1);
        grid.Children.Add(gutter);
        var box = NodeBox(view);
        Grid.SetColumn(box, 2);
        grid.Children.Add(box);
        Child = grid;
    }

    private static void AddDate(Grid grid, string? day, string time)
    {
        var panel = new DockPanel { Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, LastChildFill = false };
        var t = new TextBlock { Text = time, Foreground = Dim, FontSize = 11, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas") };
        DockPanel.SetDock(t, Dock.Right);
        panel.Children.Add(t);
        if (day is not null)
            panel.Children.Add(new TextBlock { Text = day, Foreground = DateText, FontSize = 11, FontWeight = FontWeights.SemiBold });
        grid.Children.Add(panel);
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

    private static Border NodeBox(RootRowView view)
    {
        var row = view.Row;
        var node = row.Node!;
        var project = row.Project!;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var title = Short(node.Title);

        var check = new CheckBox { IsChecked = node.IsDone, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = node.IsDone ? "Done: untick to open it again" : "Tick off: done now" };
        System.Windows.Automation.AutomationProperties.SetName(check, "Done: " + title);
        check.Click += (_, _) => view.Host.SetDone(project, node, check.IsChecked == true);
        panel.Children.Add(check);

        panel.Children.Add(new TextBlock
        {
            Text = node.Title.Length == 0 ? "(untitled)" : node.Title,
            FontSize = row.Depth == 0 ? 14 : 13,
            FontWeight = row.Depth == 0 ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = node.IsDone ? Dim : Text,
            TextDecorations = node.IsDone ? TextDecorations.Strikethrough : null,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 560,
            ToolTip = string.IsNullOrWhiteSpace(node.Notes) ? null : node.Notes,
        });

        if (node.Done is { } done)
            panel.Children.Add(new TextBlock
            {
                Text = $"  ✓ {DoneDay(done)}", Foreground = DoneGreen, Opacity = 0.8, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"Done {done.ToLocalTime():yyyy-MM-dd HH:mm}, after {Span(done - node.Created)}",
            });
        if (row.Depth == 0 && node.Archived)
            panel.Children.Add(Badge("archived"));
        // The folder's name, unless the project is already called that.
        if (row.Depth == 0 && !string.IsNullOrWhiteSpace(node.Folder)
            && System.IO.Path.GetFileName(node.Folder.TrimEnd('\\', '/')) is { Length: > 0 } folderName
            && !string.Equals(folderName, node.Title.Trim(), StringComparison.OrdinalIgnoreCase))
            panel.Children.Add(new TextBlock { Text = "  " + folderName, Foreground = Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, ToolTip = node.Folder });
        if (!string.IsNullOrWhiteSpace(node.Notes))
            panel.Children.Add(new TextBlock { Text = "  ✎", Foreground = Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, ToolTip = node.Notes });
        if (row.Collapsed)
            panel.Children.Add(Badge($"+{row.HiddenCount} hidden · {row.HiddenDone} done"));

        if (row.HasChildren)
        {
            var toggle = Tool(row.Collapsed ? "▸" : "▾", row.Collapsed ? "Open: show what is under it" : "Close: hide what is under it", () => view.Host.ToggleCollapsed(node));
            toggle.Margin = new Thickness(6, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetName(toggle, (row.Collapsed ? "Open: " : "Close: ") + title);
            panel.Children.Add(toggle);
        }
        var add = Tool("＋", row.Depth == 0 ? "Add a task to this project" : "Add a sub-task under this", () => view.Host.AddUnder(project, node));
        add.Margin = new Thickness(row.HasChildren ? 0 : 6, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(add, "Add under: " + title);
        panel.Children.Add(add);

        // A box on the end of its twig: the project's colour on its edge, quieter once done.
        var edge = RootGutter.ProjectBrush(row.ColourIndex).Clone();
        edge.Opacity = node.IsDone ? 0.35 : row.Depth == 0 ? 0.9 : 0.6;
        edge.Freeze();
        return new Border
        {
            Child = panel,
            BorderBrush = edge,
            BorderThickness = new Thickness(row.Depth == 0 ? 1.5 : 1),
            CornerRadius = new CornerRadius(6),
            Background = node.IsDone ? DoneBox : row.Depth == 0 ? ProjectBox : TaskBox,
            Padding = new Thickness(8, 0, 4, 0),
            Height = 28,
            Margin = new Thickness(0, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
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

    private static UIElement Badge(string text) => new Border
    {
        Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(6, 0, 6, 1), CornerRadius = new CornerRadius(4),
        Background = BadgeBack, VerticalAlignment = VerticalAlignment.Center,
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
