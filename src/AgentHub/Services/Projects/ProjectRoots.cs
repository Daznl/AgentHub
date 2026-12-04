namespace AgentHub.Services.Projects;

/// <summary>What the tree draws in one ancestor's column of a cell.</summary>
public enum GuideKind
{
    /// <summary>Nothing: that ancestor has no more children below.</summary>
    None,
    /// <summary>│ An ancestor's line passing on to a later child.</summary>
    Through,
    /// <summary>├ The parent's line, branching to this node and going on to a later sibling.</summary>
    Tee,
    /// <summary>└ The parent's line, branching to this node, its last child.</summary>
    Elbow,
}

/// <summary>
/// One project's share of one row: a node (project, task or sub-task) with its box, or, on a row where the project has
/// nothing, the lines passing down to its next node (<see cref="Node"/> null, <see cref="Guides"/> only
/// <see cref="GuideKind.Through"/> and <see cref="GuideKind.None"/>).
/// </summary>
public sealed class RootCell
{
    public PlanNode? Node { get; init; }
    public required PlanNode Project { get; init; }
    public PlanNode? Parent { get; init; }
    /// <summary>When it started, or, when an earlier node of its project's outline started later, that one's time.</summary>
    public DateTimeOffset Time { get; init; }
    /// <summary>0 for a project, 1 for its tasks, and so on: the column its node sits in.</summary>
    public int Depth { get; init; }
    public int ColourIndex { get; init; }
    /// <summary>Its node's state, the colour its box is filled with (Active on a pass cell).</summary>
    public TaskState State { get; init; }
    public bool HasChildren { get; init; }
    public bool Collapsed { get; init; }
    /// <summary>Collapsed only: every node under it, and how many of those are done.</summary>
    public int HiddenCount { get; init; }
    public int HiddenDone { get; init; }
    /// <summary>Its children follow below, so its line goes on down from its node.</summary>
    public bool ChildrenBelow { get; init; }
    /// <summary>One entry per ancestor column, 0 to <see cref="Depth"/> − 1.</summary>
    public IReadOnlyList<GuideKind> Guides { get; init; } = [];
    public bool IsPass => Node is null;
}

/// <summary>One row of the window: a cell per project column (null where that project has not started or has ended).</summary>
public sealed class RootRow
{
    public required IReadOnlyList<RootCell?> Cells { get; init; }
    /// <summary>The earliest start among the row's nodes.</summary>
    public DateTimeOffset Time { get; init; }
    /// <summary>The first row of its day: the day shows beside it.</summary>
    public bool FirstOfDay { get; init; }
}

/// <summary>A project's column: its colour and how many tree columns it needs (its deepest shown level + 1).</summary>
public sealed record ProjectLane(PlanNode Project, int ColourIndex, int Columns);

/// <param name="HiddenStates">Projects in these states are left out (not when one project is picked with <paramref name="OnlyProject"/>).</param>
/// <param name="Timeline">True: every node on the day it started, the dates down the left. False: each project's outline packed from the top row, no dates.</param>
public sealed record RootOptions(IReadOnlySet<string> Collapsed, bool IncludeArchived = false, string? OnlyProject = null, IReadOnlySet<TaskState>? HiddenStates = null, bool Timeline = true);

public sealed record RootLayout(IReadOnlyList<RootRow> Rows, IReadOnlyList<ProjectLane> Lanes)
{
    /// <summary>The state of every node of every project, shown or not, and the links between them.</summary>
    public StateMap States { get; init; } = StateMap.Empty;

    /// <summary>Laid out on the time line (dates down the left); false when each project's outline is packed from the top.</summary>
    public bool Timeline { get; init; } = true;

    private Dictionary<string, (int Row, int Lane)>? _where;

    /// <summary>The row and column holding a node, or null when it is not shown.</summary>
    public (int Row, int Lane)? Find(string nodeId)
    {
        if (_where is null)
        {
            _where = new(StringComparer.Ordinal);
            for (var r = 0; r < Rows.Count; r++)
                for (var l = 0; l < Rows[r].Cells.Count; l++)
                    if (Rows[r].Cells[l]?.Node is { } n) _where.TryAdd(n.Id, (r, l));
        }
        return _where.TryGetValue(nodeId, out var at) ? at : null;
    }

    /// <summary>Where a node shows: its own box, or, inside a closed one, the nearest box above it. Null when its project is hidden.</summary>
    public (int Row, int Lane, RootCell Cell)? FindShown(PlanNode node)
    {
        for (PlanNode? n = node; n is not null; n = States.Parent(n))
            if (Find(n.Id) is { } at) return (at.Row, at.Lane, Rows[at.Row].Cells[at.Lane]!);
        return null;
    }
}

/// <summary>
/// Lays the projects out side by side on one time line: every project has its own column, oldest project on the left, and
/// the dates run down the left, oldest at the top. Inside its column a project is an outline: each task directly under
/// its parent, each followed straight away by its own sub-tasks, lines from a parent down to each child (├, └ for the
/// last), so nothing ever crosses. Each node sits on the day it started; projects busy on the same day share that day's
/// rows. Closing a node hides everything under it. With <see cref="RootOptions.Timeline"/> off the dates are ignored:
/// each project's outline starts on the top row, one node a row, so a new project never pushes the others down.
/// </summary>
public static class ProjectRoots
{
    public static RootLayout Build(IEnumerable<PlanNode> projects, RootOptions options)
    {
        var all = projects.ToList();
        var states = new StateMap(all);
        return Build(all, options, states) with { States = states, Timeline = options.Timeline };
    }

    private static RootLayout Build(List<PlanNode> projects, RootOptions options, StateMap states)
    {
        var lanes = new List<ProjectLane>();
        var outlines = new List<List<RootCell>>();
        var colour = 0;
        foreach (var project in projects.OrderBy(p => p.Created).ThenBy(p => p.Id, StringComparer.Ordinal))
        {
            // Colours follow every project, shown or not, so a project keeps its colour whatever the filter.
            var c = colour++;
            if (project.Archived && !options.IncludeArchived) continue;
            if (options.OnlyProject is { } only && project.Id != only) continue;
            if (options.OnlyProject is null && options.HiddenStates?.Contains(states.Of(project)) == true) continue;
            var cells = new List<RootCell>();
            Visit(project, project, null, [], c, options.Collapsed, states, cells);
            // The outline's order wins over the dates: a node never sits above the one before it in its column.
            var floor = DateTimeOffset.MinValue;
            for (var i = 0; i < cells.Count; i++)
            {
                if (cells[i].Time < floor) cells[i] = With(cells[i], floor);
                floor = cells[i].Time;
            }
            lanes.Add(new ProjectLane(project, c, cells.Max(x => x.Depth) + 1));
            outlines.Add(cells);
        }

        if (!options.Timeline) return Packed(outlines, lanes);

        // Each day takes as many rows as its busiest project needs; every project fills that day's rows from the top.
        var slots = new List<(DateOnly Day, int Lane, int Index)>();
        for (var l = 0; l < outlines.Count; l++)
            for (var i = 0; i < outlines[l].Count; i++)
                slots.Add((Day(outlines[l][i].Time), l, i));
        var grid = new List<RootCell?[]>();
        var firstOfDay = new List<bool>();
        var at = new List<int>[outlines.Count];
        for (var l = 0; l < outlines.Count; l++) at[l] = [];
        foreach (var day in slots.GroupBy(s => s.Day).OrderBy(g => g.Key))
        {
            var start = grid.Count;
            var height = day.GroupBy(s => s.Lane).Max(g => g.Count());
            for (var k = 0; k < height; k++)
            {
                grid.Add(new RootCell?[outlines.Count]);
                firstOfDay.Add(k == 0);
            }
            foreach (var lane in day.GroupBy(s => s.Lane))
            {
                var k = 0;
                foreach (var s in lane.OrderBy(s => s.Index))
                {
                    grid[start + k][s.Lane] = outlines[s.Lane][s.Index];
                    at[s.Lane].Add(start + k);
                    k++;
                }
            }
        }

        // Between two nodes of a column, the lines that reach the lower one pass through the rows in between.
        for (var l = 0; l < outlines.Count; l++)
            for (var i = 1; i < at[l].Count; i++)
            {
                var next = outlines[l][i];
                var pass = new RootCell
                {
                    Project = next.Project,
                    ColourIndex = next.ColourIndex,
                    Depth = next.Guides.Count,
                    Guides = next.Guides.Select(g => g == GuideKind.None ? GuideKind.None : GuideKind.Through).ToArray(),
                };
                for (var r = at[l][i - 1] + 1; r < at[l][i]; r++) grid[r][l] = pass;
            }

        var rows = grid.Select((cells, r) => new RootRow
        {
            Cells = cells,
            Time = cells.Where(c => c is { IsPass: false }).Min(c => c!.Time),
            FirstOfDay = firstOfDay[r],
        }).ToList();
        return new RootLayout(rows, lanes);
    }

    /// <summary>Without the time line: row k holds each project's k-th node, so every column starts at the top with no gaps.</summary>
    private static RootLayout Packed(List<List<RootCell>> outlines, List<ProjectLane> lanes)
    {
        var height = outlines.Count == 0 ? 0 : outlines.Max(o => o.Count);
        var rows = Enumerable.Range(0, height).Select(r =>
        {
            var cells = outlines.Select(o => r < o.Count ? o[r] : null).ToArray();
            return new RootRow { Cells = cells, Time = cells.Where(c => c is not null).Min(c => c!.Time) };
        }).ToList();
        return new RootLayout(rows, lanes);
    }

    private static DateOnly Day(DateTimeOffset t) => DateOnly.FromDateTime(t.ToLocalTime().DateTime);

    private static RootCell With(RootCell c, DateTimeOffset time) => new()
    {
        Node = c.Node, Project = c.Project, Parent = c.Parent, Time = time, Depth = c.Depth, ColourIndex = c.ColourIndex,
        State = c.State, HasChildren = c.HasChildren, Collapsed = c.Collapsed, HiddenCount = c.HiddenCount, HiddenDone = c.HiddenDone,
        ChildrenBelow = c.ChildrenBelow, Guides = c.Guides,
    };

    /// <summary>Children in the order they were started; the list order breaks ties.</summary>
    public static IEnumerable<PlanNode> Ordered(PlanNode node) =>
        node.Children.Select((c, i) => (c, i)).OrderBy(p => p.c.Created).ThenBy(p => p.i).Select(p => p.c);

    /// <param name="more">For each ancestor column: whether that ancestor has children after the path being drawn.</param>
    private static void Visit(PlanNode node, PlanNode project, PlanNode? parent, List<bool> more, int colour, IReadOnlySet<string> collapsed, StateMap states, List<RootCell> cells)
    {
        var depth = more.Count;
        var closed = node.Children.Count > 0 && collapsed.Contains(node.Id);
        var guides = new GuideKind[depth];
        for (var k = 0; k < depth; k++)
            guides[k] = k == depth - 1 ? (more[k] ? GuideKind.Tee : GuideKind.Elbow) : more[k] ? GuideKind.Through : GuideKind.None;
        cells.Add(new RootCell
        {
            Node = node,
            Project = project,
            Parent = parent,
            Time = node.Created,
            Depth = depth,
            ColourIndex = colour,
            State = states.Of(node),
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
            Visit(children[i], project, node, [.. more, i < children.Count - 1], colour, collapsed, states, cells);
    }
}
