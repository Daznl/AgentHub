namespace AgentHub.Services.Projects;

public enum RootRowKind
{
    /// <summary>A project, task or sub-task: the row with its box.</summary>
    Node,
    /// <summary>Space between two projects.</summary>
    Gap,
}

/// <summary>What the tree draws in one ancestor's column of a row.</summary>
public enum GuideKind
{
    /// <summary>Nothing: that ancestor has no more children below.</summary>
    None,
    /// <summary>│ An ancestor's line passing on to a later child.</summary>
    Through,
    /// <summary>├ The parent's line, branching to this row and going on to a later sibling.</summary>
    Tee,
    /// <summary>└ The parent's line, branching to this row, its last child.</summary>
    Elbow,
}

public sealed class RootRow
{
    public required RootRowKind Kind { get; init; }
    public PlanNode? Node { get; init; }
    public PlanNode? Project { get; init; }
    public PlanNode? Parent { get; init; }
    public DateTimeOffset Time { get; init; }
    /// <summary>0 for a project, 1 for its tasks, and so on: the column its node sits in.</summary>
    public int Depth { get; init; }
    public int ColourIndex { get; init; }
    public bool HasChildren { get; init; }
    public bool Collapsed { get; init; }
    /// <summary>Collapsed only: every node under it, and how many of those are done.</summary>
    public int HiddenCount { get; init; }
    public int HiddenDone { get; init; }
    /// <summary>Its children follow below, so its line goes on down from its node.</summary>
    public bool ChildrenBelow { get; init; }
    /// <summary>One entry per ancestor column, 0 to <see cref="Depth"/> − 1.</summary>
    public IReadOnlyList<GuideKind> Guides { get; init; } = [];
    /// <summary>Its date differs from the row above, so the date shows beside it.</summary>
    public bool FirstOfDay { get; set; }
}

public sealed record RootOptions(IReadOnlySet<string> Collapsed, bool IncludeArchived = false, string? OnlyProject = null);

public sealed record RootLayout(IReadOnlyList<RootRow> Rows, int Columns);

/// <summary>
/// Lays the projects out as an outline, each in its own block: a project, then each of its tasks in the order they were
/// started, each followed straight away by its own sub-tasks, so no project or task ever crosses another. Lines run from a
/// parent down its column to each child (├, and └ for the last); the date on the left is when each one started. Projects
/// follow one another, oldest first, with a gap between. Closing a node hides everything under it.
/// </summary>
public static class ProjectRoots
{
    public static RootLayout Build(IEnumerable<PlanNode> projects, RootOptions options)
    {
        var rows = new List<RootRow>();
        var colour = 0;
        foreach (var project in projects.OrderBy(p => p.Created).ThenBy(p => p.Id, StringComparer.Ordinal))
        {
            // Colours follow every project, shown or not, so a project keeps its colour whatever the filter.
            var c = colour++;
            if (project.Archived && !options.IncludeArchived) continue;
            if (options.OnlyProject is { } only && project.Id != only) continue;
            if (rows.Count > 0) rows.Add(new RootRow { Kind = RootRowKind.Gap });
            Visit(project, project, null, [], c, options.Collapsed, rows);
        }

        DateOnly? day = null;
        foreach (var row in rows)
        {
            if (row.Kind != RootRowKind.Node) { day = null; continue; }
            var d = DateOnly.FromDateTime(row.Time.ToLocalTime().DateTime);
            row.FirstOfDay = day != d;
            day = d;
        }
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Depth) + 1;
        return new RootLayout(rows, columns);
    }

    /// <summary>Children in the order they were started; the list order breaks ties.</summary>
    public static IEnumerable<PlanNode> Ordered(PlanNode node) =>
        node.Children.Select((c, i) => (c, i)).OrderBy(p => p.c.Created).ThenBy(p => p.i).Select(p => p.c);

    /// <param name="more">For each ancestor column: whether that ancestor has children after the path being drawn.</param>
    private static void Visit(PlanNode node, PlanNode project, PlanNode? parent, List<bool> more, int colour, IReadOnlySet<string> collapsed, List<RootRow> rows)
    {
        var depth = more.Count;
        var closed = node.Children.Count > 0 && collapsed.Contains(node.Id);
        var guides = new GuideKind[depth];
        for (var k = 0; k < depth; k++)
            guides[k] = k == depth - 1 ? (more[k] ? GuideKind.Tee : GuideKind.Elbow) : more[k] ? GuideKind.Through : GuideKind.None;
        rows.Add(new RootRow
        {
            Kind = RootRowKind.Node,
            Node = node,
            Project = project,
            Parent = parent,
            Time = node.Created,
            Depth = depth,
            ColourIndex = colour,
            HasChildren = node.Children.Count > 0,
            Collapsed = closed,
            HiddenCount = closed ? node.SelfAndDescendants().Count() - 1 : 0,
            HiddenDone = closed ? node.SelfAndDescendants().Skip(1).Count(d => d.IsDone) : 0,
            ChildrenBelow = node.Children.Count > 0 && !closed,
            Guides = guides,
        });
        if (closed) return;
        var children = Ordered(node).ToList();
        for (var i = 0; i < children.Count; i++)
            Visit(children[i], project, node, [.. more, i < children.Count - 1], colour, collapsed, rows);
    }
}
