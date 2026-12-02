using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentHub.Services.Projects;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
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

/// <summary>One item of the roots list: the row, the lanes of the whole layout, and who handles its buttons.</summary>
public sealed record RootRowView(RootRow Row, int Lanes, IProjectRowHost Host)
{
    public PlanNode? Node => Row.Node;
}

/// <summary>
/// One row of the Projects window, built from its <see cref="RootRowView"/>: the date and time on the left, the roots, then
/// the row's own content. A start row is the editable one (open or close what is under it, tick it off, add under it); a
/// done row records when it was ticked off; month rows head each month; the Now row ends the list.
/// </summary>
public sealed class ProjectRootRow : Border
{
    public const double DateWidth = 112;

    private static readonly Brush Muted = Freeze("#7E8CA6"), Dim = Freeze("#5F6F89"), Text = Freeze("#E6EDF7"), DoneGreen = Freeze("#6EE7B7");
    private static readonly Brush Accent = Freeze("#2FD4F5"), Rule = Freeze("#1E2C40"), DateText = Freeze("#9AA8BE");

    public ProjectRootRow()
    {
        DataContextChanged += (_, _) => Build();
    }

    public static double HeightOf(RootRowKind kind) => kind switch
    {
        RootRowKind.Month => 34,
        RootRowKind.End => 26,
        _ => 34,
    };

    private void Build()
    {
        Child = null;
        if (DataContext is not RootRowView view) return;
        var row = view.Row;
        Height = HeightOf(row.Kind);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(DateWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var gutter = new RootGutter { Row = row, Lanes = Math.Max(1, view.Lanes) };
        Grid.SetColumn(gutter, 1);
        grid.Children.Add(gutter);

        switch (row.Kind)
        {
            case RootRowKind.Month:
                // The month in the date column and a rule across the content: a divider the roots run straight through.
                grid.Children.Add(new TextBlock
                {
                    Text = row.Time.ToLocalTime().ToString("MMM yyyy", CultureInfo.CurrentCulture).ToUpper(CultureInfo.CurrentCulture),
                    Foreground = Accent, FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 6, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                grid.Children.Add(Content(new Border { Height = 1, Background = Rule, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 8, 0) }));
                break;

            case RootRowKind.Now:
                AddDate(grid, "Now", null, Accent);
                var open = view.Row.Lines.Count(l => l.Marker == RootMarker.Open);
                var now = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), FontSize = 12 };
                now.Inlines.Add(new System.Windows.Documents.Run("Now") { Foreground = Accent, FontWeight = FontWeights.SemiBold });
                now.Inlines.Add(new System.Windows.Documents.Run(open == 0 ? "  ·  nothing open" : $"  ·  {open} still growing") { Foreground = Muted });
                Grid.SetColumn(now, 2);
                grid.Children.Add(now);
                break;

            case RootRowKind.End:
                AddDate(grid, row.FirstOfDay ? Day(row.Time) : null, Time(row.Time), DateText);
                grid.Children.Add(Content(EndContent(row)));
                break;

            case RootRowKind.Start:
                AddDate(grid, row.FirstOfDay ? Day(row.Time) : null, Time(row.Time), DateText);
                grid.Children.Add(Content(StartContent(view)));
                break;
        }
        Child = grid;
    }

    private static UIElement Content(UIElement element)
    {
        Grid.SetColumn(element, 2);
        return element;
    }

    private static void AddDate(Grid grid, string? day, string? time, Brush dayBrush)
    {
        var panel = new DockPanel { Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, LastChildFill = false };
        if (time is not null)
        {
            var t = new TextBlock { Text = time, Foreground = Dim, FontSize = 11, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas") };
            DockPanel.SetDock(t, Dock.Right);
            panel.Children.Add(t);
        }
        if (day is not null)
            panel.Children.Add(new TextBlock { Text = day, Foreground = dayBrush, FontSize = 11, FontWeight = FontWeights.SemiBold });
        grid.Children.Add(panel);
    }

    private static string Day(DateTimeOffset t)
    {
        var local = t.ToLocalTime();
        return local.Year == DateTime.Now.Year ? local.ToString("ddd d MMM", CultureInfo.CurrentCulture) : local.ToString("d MMM yy", CultureInfo.CurrentCulture);
    }

    private static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    private static UIElement StartContent(RootRowView view)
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

        var text = new TextBlock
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
        };
        panel.Children.Add(text);

        if (row.Depth == 0 && node.Archived)
            panel.Children.Add(Badge("archived", Muted));
        // The folder's name, unless the project is already called that.
        if (row.Depth == 0 && !string.IsNullOrWhiteSpace(node.Folder)
            && System.IO.Path.GetFileName(node.Folder.TrimEnd('\\', '/')) is { Length: > 0 } folderName
            && !string.Equals(folderName, node.Title.Trim(), StringComparison.OrdinalIgnoreCase))
            panel.Children.Add(new TextBlock
            {
                Text = "  " + folderName,
                Foreground = Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, ToolTip = node.Folder,
            });
        if (!string.IsNullOrWhiteSpace(node.Notes))
            panel.Children.Add(new TextBlock { Text = "  ✎", Foreground = Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, ToolTip = node.Notes });
        if (row.Collapsed)
            panel.Children.Add(Badge($"+{row.HiddenCount} hidden · {row.HiddenDone} done", Muted));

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
        var colour = RootGutter.ProjectBrush(row.ColourIndex);
        var edge = colour.Clone();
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

    private static readonly Brush ProjectBox = Freeze("#16202F"), TaskBox = Freeze("#111A27"), DoneBox = Freeze("#0D141E");

    private static UIElement EndContent(RootRow row)
    {
        var node = row.Node!;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
        panel.Children.Add(new TextBlock { Text = "✓ ", Foreground = DoneGreen, FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock
        {
            Text = node.Title.Length == 0 ? "(untitled)" : node.Title,
            Foreground = DoneGreen, Opacity = 0.85, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520,
        });
        if (row.AlsoDone > 0)
            panel.Children.Add(new TextBlock { Text = $"  with {row.AlsoDone} more", Foreground = DoneGreen, Opacity = 0.6, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        if (node.Done is { } done)
            panel.Children.Add(new TextBlock { Text = "  after " + Span(done - node.Created), Foreground = Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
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

    private static UIElement Badge(string text, Brush foreground) => new Border
    {
        Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(6, 0, 6, 1), CornerRadius = new CornerRadius(4),
        Background = Freeze("#16202F"), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, Foreground = foreground, FontSize = 10, FontWeight = FontWeights.SemiBold },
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
