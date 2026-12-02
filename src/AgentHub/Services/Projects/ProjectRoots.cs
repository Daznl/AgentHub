namespace AgentHub.Services.Projects;

public enum RootRowKind
{
    /// <summary>A month begins: a heading across the rows.</summary>
    Month,
    /// <summary>A project, task or sub-task branches off: the editable row.</summary>
    Start,
    /// <summary>It was ticked off: where its root gets its tick.</summary>
    End,
    /// <summary>The last row: where open work is now.</summary>
    Now,
}

public enum RootMarker
{
    None,
    /// <summary>A project's root begins: a large ring.</summary>
    Project,
    /// <summary>A task begins: a dot.</summary>
    Task,
    /// <summary>Ticked off: a filled disc with a tick.</summary>
    Done,
    /// <summary>The root stops after its last branch ended: a small cap.</summary>
    Cap,
    /// <summary>Still open at the Now row: an arrow head pointing on.</summary>
    Open,
}

/// <summary>One root's share of one row: a line in <see cref="Lane"/>, and maybe a node, a fork from the parent, an end.</summary>
public sealed record RootLine(
    int Lane,
    int ColourIndex,
    int Depth,
    bool FromTop,
    bool ToBottom,
    int ForkFrom,
    RootMarker Marker,
    bool AfterDone);

public sealed class RootRow
{
    public required RootRowKind Kind { get; init; }
    public required DateTimeOffset Time { get; init; }
    public PlanNode? Node { get; init; }
    public PlanNode? Project { get; init; }
    public PlanNode? Parent { get; init; }
    public int Depth { get; init; }
    public int Lane { get; set; }
    public int ColourIndex { get; init; }
    public bool HasChildren { get; init; }
    public bool Collapsed { get; init; }
    /// <summary>Collapsed only: every node under it, and how many of those are done.</summary>
    public int HiddenCount { get; init; }
    public int HiddenDone { get; init; }
    /// <summary>End rows only: how many others were ticked off at the same moment in the same project, sharing this row.</summary>
    public int AlsoDone { get; init; }
    /// <summary>The first row of its day, so the date shows beside it.</summary>
    public bool FirstOfDay { get; set; }
    public List<RootLine> Lines { get; } = [];
}

public sealed record RootOptions(
    IReadOnlySet<string> Collapsed,
    bool IncludeArchived = false,
    string? OnlyProject = null,
    DateTimeOffset? Now = null);

public sealed record RootLayout(IReadOnlyList<RootRow> Rows, int Lanes);

/// <summary>
/// Lays the projects out as roots on a time line, oldest at the top, now at the bottom. Every project, task and sub-task
/// is a root in its own lane: it branches off its parent's lane at the row it was created, gets a tick at the row it was
/// done, and keeps going while anything under it is still growing. Lanes are reused once a root has ended, like the
/// branches of a Git graph. Collapsing a node hides the rows under it but not the shape of its root.
/// </summary>
public static class ProjectRoots
{
    private static readonly DateTimeOffset Forever = DateTimeOffset.MaxValue;

    private sealed class Item
    {
        public required PlanNode Node;
        public required PlanNode Project;
        public PlanNode? Parent;
        public Item? ParentItem;
        public int Depth;
        public int Order;
        public int Colour;
        public DateTimeOffset Start;
        public DateTimeOffset? End;
        public DateTimeOffset LineEnd;
        public int StartRow = -1;
        public int EndRow = -1;
        public int LastRow = -1;
        public int Lane = -1;
    }

    public static RootLayout Build(IEnumerable<PlanNode> projects, RootOptions options)
    {
        var now = options.Now ?? DateTimeOffset.Now;
        var items = new List<Item>();
        var colour = 0;
        foreach (var project in projects.OrderBy(p => p.Created).ThenBy(p => p.Id, StringComparer.Ordinal))
        {
            // Colours follow every project, shown or not, so a project keeps its colour whatever the filter.
            var c = colour++;
            if (project.Archived && !options.IncludeArchived) continue;
            if (options.OnlyProject is { } only && project.Id != only) continue;
            Visit(project, project, null, null, 0, c, options.Collapsed, items);
        }

        var rows = new List<RootRow>();
        var events = new List<(DateTimeOffset Time, int Kind, int Order, Item Item)>();
        foreach (var item in items)
        {
            events.Add((item.Start, 0, item.Order, item));
            if (item.End is { } end) events.Add((end, 1, -item.Order, item));
        }
        events.Sort((a, b) =>
        {
            var c = a.Time.CompareTo(b.Time);
            if (c != 0) return c;
            c = a.Kind.CompareTo(b.Kind);
            return c != 0 ? c : a.Order.CompareTo(b.Order);
        });

        if (events.Count == 0) return new RootLayout(rows, 0);

        (int Year, int Month)? month = null;
        void MonthRow(DateTimeOffset time)
        {
            var local = time.ToLocalTime();
            if (month == (local.Year, local.Month)) return;
            month = (local.Year, local.Month);
            rows.Add(new RootRow { Kind = RootRowKind.Month, Time = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, local.Offset) });
        }

        for (var e = 0; e < events.Count; e++)
        {
            var (time, kind, _, item) = events[e];
            MonthRow(time);
            if (kind == 1)
            {
                // Ticks at the same moment in one project (a task and its steps, done together) share one row, named
                // after the highest of them; the others get their tick on it too.
                var run = e;
                while (run + 1 < events.Count && events[run + 1] is { Kind: 1 } next && next.Time == time && ReferenceEquals(next.Item.Project, item.Project)) run++;
                var group = events.Skip(e).Take(run - e + 1).Select(x => x.Item).ToList();
                var head = group.OrderBy(i => i.Depth).ThenBy(i => i.Order).First();
                rows.Add(new RootRow
                {
                    Kind = RootRowKind.End, Time = time, Node = head.Node, Project = head.Project, Parent = head.Parent,
                    Depth = head.Depth, ColourIndex = head.Colour, HasChildren = head.Node.Children.Count > 0, AlsoDone = group.Count - 1,
                });
                foreach (var i in group) i.EndRow = rows.Count - 1;
                e = run;
                continue;
            }
            var n = item.Node;
            rows.Add(new RootRow
            {
                Kind = kind == 0 ? RootRowKind.Start : RootRowKind.End,
                Time = time,
                Node = n,
                Project = item.Project,
                Parent = item.Parent,
                Depth = item.Depth,
                ColourIndex = item.Colour,
                HasChildren = n.Children.Count > 0,
                Collapsed = kind == 0 && n.Children.Count > 0 && options.Collapsed.Contains(n.Id),
                HiddenCount = kind == 0 && options.Collapsed.Contains(n.Id) ? n.SelfAndDescendants().Count() - 1 : 0,
                HiddenDone = kind == 0 && options.Collapsed.Contains(n.Id) ? n.SelfAndDescendants().Skip(1).Count(d => d.IsDone) : 0,
            });
            if (kind == 0) item.StartRow = rows.Count - 1;
            else item.EndRow = rows.Count - 1;
        }
        var nowTime = now > events[^1].Time ? now : events[^1].Time;
        MonthRow(nowTime);
        rows.Add(new RootRow { Kind = RootRowKind.Now, Time = nowTime });

        // The last row each root reaches: the last row at or before its line's end (the Now row for open work).
        foreach (var item in items)
        {
            var last = item.StartRow;
            for (var r = item.StartRow + 1; r < rows.Count; r++)
            {
                if (rows[r].Time > item.LineEnd) break;
                last = r;
            }
            // A root ends at its own tick unless something under it still grows.
            if (item.EndRow > last) last = item.EndRow;
            item.LastRow = last;
        }

        // Lanes: each root takes the lowest free lane right of its parent's when it starts, and frees it after its last row.
        var byStart = items.Where(i => i.StartRow >= 0).ToDictionary(i => i.StartRow);
        var byNode = new Dictionary<PlanNode, Item>(ReferenceEqualityComparer.Instance);
        foreach (var item in items) byNode[item.Node] = item;
        var occupant = new List<Item?>();
        var lanes = 0;
        for (var r = 0; r < rows.Count; r++)
        {
            for (var l = 0; l < occupant.Count; l++)
                if (occupant[l] is { } o && o.LastRow < r) occupant[l] = null;
            if (byStart.TryGetValue(r, out var starting))
            {
                var from = starting.ParentItem is { } p ? p.Lane + 1 : 0;
                var lane = from;
                while (lane < occupant.Count && occupant[lane] is not null) lane++;
                while (occupant.Count <= lane) occupant.Add(null);
                occupant[lane] = starting;
                starting.Lane = lane;
                lanes = Math.Max(lanes, lane + 1);
            }
            var row = rows[r];
            if (row.Node is not null) row.Lane = byNode[row.Node].Lane;

            for (var l = 0; l < occupant.Count; l++)
            {
                if (occupant[l] is not { } o) continue;
                var marker = RootMarker.None;
                if (r == o.StartRow) marker = o.Depth == 0 ? RootMarker.Project : RootMarker.Task;
                else if (r == o.EndRow) marker = RootMarker.Done;
                else if (r == o.LastRow) marker = row.Kind == RootRowKind.Now ? RootMarker.Open : RootMarker.Cap;
                row.Lines.Add(new RootLine(
                    l, o.Colour, o.Depth,
                    FromTop: r > o.StartRow,
                    ToBottom: r < o.LastRow,
                    ForkFrom: r == o.StartRow && o.ParentItem is { } parent ? parent.Lane : -1,
                    marker,
                    AfterDone: o.EndRow >= 0 && r > o.EndRow));
            }
        }

        DateOnly? day = null;
        foreach (var row in rows)
        {
            if (row.Kind == RootRowKind.Month) continue;
            var d = DateOnly.FromDateTime(row.Time.ToLocalTime().DateTime);
            row.FirstOfDay = day != d;
            day = d;
        }
        return new RootLayout(rows, lanes);
    }

    private static void Visit(PlanNode node, PlanNode project, PlanNode? parent, Item? parentItem, int depth, int colour, IReadOnlySet<string> collapsed, List<Item> items)
    {
        // A node cannot branch off before its parent: an earlier date (typed by hand) is drawn at the parent's.
        var start = parentItem is not null && node.Created < parentItem.Start ? parentItem.Start : node.Created;
        DateTimeOffset? end = node.Done is { } d ? (d < start ? start : d) : null;
        var item = new Item
        {
            Node = node, Project = project, Parent = parent, ParentItem = parentItem, Depth = depth, Order = items.Count, Colour = colour,
            Start = start, End = end, LineEnd = LineEnd(node, start),
        };
        items.Add(item);
        if (collapsed.Contains(node.Id)) return;
        foreach (var child in node.Children) Visit(child, project, node, item, depth + 1, colour, collapsed, items);
    }

    /// <summary>When a root stops: its own tick, or later when something under it (shown or hidden) ends later or is open.</summary>
    private static DateTimeOffset LineEnd(PlanNode node, DateTimeOffset start)
    {
        var end = node.Done is { } d ? (d < start ? start : d) : Forever;
        foreach (var child in node.Children)
        {
            if (end == Forever) break;
            var childStart = child.Created < start ? start : child.Created;
            var childEnd = LineEnd(child, childStart);
            if (childEnd > end) end = childEnd;
        }
        return end;
    }
}
