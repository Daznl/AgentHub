namespace AgentHub.Services.Projects;

/// <summary>Where a project, task or sub-task stands; the colour its box is filled with.</summary>
public enum TaskState
{
    /// <summary>Green: can be worked on now.</summary>
    Active,
    /// <summary>Red: waits on another task, or on something the tree does not name.</summary>
    Waiting,
    /// <summary>Purple: postponed by hand, itself or a task above it.</summary>
    OnHold,
    /// <summary>Gold: done, and so is everything under it.</summary>
    Complete,
}

/// <summary>
/// The rules of done. A task with sub-tasks is never ticked by hand on its own: it is complete when all of them are,
/// finished when the last one was. Ticking it ticks everything open under it; opening it again opens the sub-tasks that
/// finished with it, so the earlier gold stays. Every change ends with <see cref="Derive"/>, which carries this up the tree.
/// </summary>
public static class PlanStates
{
    /// <summary>Ticks the node and everything open under it at <paramref name="at"/>; what was already done keeps its date.</summary>
    public static void Finish(PlanNode node, DateTimeOffset at)
    {
        foreach (var n in node.SelfAndDescendants()) n.Done ??= at;
    }

    /// <summary>
    /// Opens the node again, and down the tree the sub-tasks that finished at the same moment as it (the ones whose ticking
    /// completed it). Sub-tasks done earlier stay done. <see cref="Derive"/> then opens its parents.
    /// </summary>
    public static void Reopen(PlanNode node)
    {
        if (node.Done is not { } when) return;
        node.Done = null;
        if (node.Children.Count == 0) return;
        var last = node.Children.Where(c => c.Done == when).ToList();
        // A hand-edited date can leave none at that moment: the one finished last made it complete.
        if (last.Count == 0 && node.Children.All(c => c.IsDone)) last = [node.Children.MaxBy(c => c.Done)!];
        foreach (var child in last) Reopen(child);
    }

    /// <summary>
    /// Gives every node with sub-tasks its done date from them: the last one's when all are done, none otherwise. A new
    /// sub-task under a complete task so opens it, and its parents above it. True when anything changed.
    /// </summary>
    public static bool Derive(PlanNode node)
    {
        if (node.Children.Count == 0) return false;
        var changed = false;
        foreach (var child in node.Children) changed |= Derive(child);
        var done = node.Children.All(c => c.IsDone) ? node.Children.Max(c => c.Done) : null;
        if (done == node.Done) return changed;
        node.Done = done;
        return true;
    }

    /// <summary>
    /// Files from before task states could tick a task while its sub-tasks stayed open: ticking it meant they were done
    /// too, so they take its date. Run on reading a file, before <see cref="Derive"/>.
    /// </summary>
    public static void Upgrade(PlanNode node)
    {
        foreach (var child in node.Children)
        {
            if (node.Done is { } done) child.Done ??= done;
            Upgrade(child);
        }
    }
}

/// <summary>
/// The state of every node across all projects, worked out once per drawing. Complete when done; otherwise on hold when it
/// or a task above it is; otherwise dependent when it waits by hand or on an unfinished node; otherwise a node without
/// sub-tasks is active, and one with them is active when any open sub-task is, else dependent when any waits, else on hold.
/// </summary>
public sealed class StateMap
{
    public static readonly StateMap Empty = new([]);

    private readonly Dictionary<string, PlanNode> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlanNode> _parents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlanNode> _projects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskState> _states = new(StringComparer.Ordinal);

    public StateMap(IEnumerable<PlanNode> projects)
    {
        foreach (var project in projects)
            foreach (var node in project.SelfAndDescendants())
            {
                _nodes.TryAdd(node.Id, node);
                _projects.TryAdd(node.Id, project);
                foreach (var child in node.Children) _parents.TryAdd(child.Id, node);
            }
    }

    public PlanNode? Node(string id) => _nodes.GetValueOrDefault(id);
    public PlanNode? Parent(PlanNode node) => _parents.GetValueOrDefault(node.Id);
    public PlanNode? ProjectOf(PlanNode node) => _projects.GetValueOrDefault(node.Id);

    public TaskState Of(PlanNode node)
    {
        if (_states.TryGetValue(node.Id, out var known)) return known;
        TaskState state;
        if (node.IsDone) state = TaskState.Complete;
        else if (Held(node)) state = TaskState.OnHold;
        else if (Blocked(node)) state = TaskState.Waiting;
        else if (node.Children.Count == 0) state = TaskState.Active;
        else
        {
            // Anything that can move makes it active; else anything waiting makes it dependent; else it is all on hold.
            var open = node.Children.Select(Of).Where(s => s != TaskState.Complete).ToList();
            state = open.Count == 0 || open.Contains(TaskState.Active) ? TaskState.Active
                : open.Contains(TaskState.Waiting) ? TaskState.Waiting
                : TaskState.OnHold;
        }
        _states[node.Id] = state;
        return state;
    }

    /// <summary>On hold by hand, or under a task that is.</summary>
    public bool Held(PlanNode node)
    {
        for (PlanNode? n = node; n is not null; n = Parent(n))
            if (n.OnHold) return true;
        return false;
    }

    /// <summary>Waits itself, or sits under a task that does: its sub-tasks cannot start either (they get no arrows of their own).</summary>
    public bool Blocked(PlanNode node)
    {
        for (PlanNode? n = node; n is not null; n = Parent(n))
            if (WaitsItself(n)) return true;
        return false;
    }

    /// <summary>Waits by hand, or on a node that is not finished yet. Links to deleted nodes are ignored.</summary>
    public bool WaitsItself(PlanNode node) => !node.IsDone && (node.Waiting || Targets(node).Any(t => !t.IsDone));

    /// <summary>The nodes this one waits on that still exist.</summary>
    public IEnumerable<PlanNode> Targets(PlanNode node) =>
        (node.WaitsOn ?? []).Distinct(StringComparer.Ordinal).Select(Node).OfType<PlanNode>();

    /// <summary>Every link between two existing nodes, the waiting one first.</summary>
    public IEnumerable<(PlanNode From, PlanNode To)> Links() =>
        _nodes.Values.SelectMany(n => Targets(n).Select(t => (n, t)));

    /// <summary>Why <paramref name="from"/> cannot wait on <paramref name="to"/>, or null when it can.</summary>
    public string? CannotLink(PlanNode from, PlanNode to)
    {
        if (from.Id == to.Id) return "A task cannot wait on itself.";
        if (from.WaitsOn?.Contains(to.Id) == true) return "It already waits on that.";
        if (IsUnder(to, from)) return "It cannot wait on one of its own sub-tasks: it already needs them done.";
        if (IsUnder(from, to)) return "It cannot wait on a task it is part of: that one needs it done first.";
        if (Needs(to, from)) return "That task already waits on this one, so neither could ever finish.";
        return null;
    }

    private bool IsUnder(PlanNode node, PlanNode ancestor)
    {
        for (var p = Parent(node); p is not null; p = Parent(p))
            if (p.Id == ancestor.Id) return true;
        return false;
    }

    /// <summary>Whether <paramref name="node"/> cannot finish before <paramref name="other"/>: through its sub-tasks and what they wait on.</summary>
    private bool Needs(PlanNode node, PlanNode other)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<PlanNode>([node]);
        while (stack.TryPop(out var n))
        {
            if (!seen.Add(n.Id)) continue;
            if (n.Id == other.Id) return true;
            foreach (var c in n.Children) stack.Push(c);
            foreach (var t in Targets(n)) stack.Push(t);
        }
        return false;
    }
}

/// <summary>Moving a task on the time line: dragging it up or down its column changes when it started.</summary>
public static class PlanMoves
{
    /// <summary>
    /// Moves the node and everything under it by the same amount so that it starts at <paramref name="when"/>, never before
    /// its parent (a task cannot start before what it is part of). Done dates stay: they record when the work was finished.
    /// Returns the start it got.
    /// </summary>
    public static DateTimeOffset Move(PlanNode node, PlanNode? parent, DateTimeOffset when)
    {
        if (parent is not null && when < parent.Created) when = parent.Created;
        var by = when - node.Created;
        foreach (var n in node.SelfAndDescendants()) n.Created += by;
        return when;
    }

    /// <summary>
    /// The start a box dropped on <paramref name="row"/> gets: that row's time, a second later when it came from above (so it
    /// lands after what is there) or a second earlier when it came from below (so it lands before).
    /// Without the time line a row mixes unrelated days, so the time is the column's own: its box on that row, or the last one above.
    /// </summary>
    public static DateTimeOffset DropTime(RootLayout layout, int row, int lane, bool fromAbove)
    {
        var time = layout.Rows[row].Time;
        if (!layout.Timeline)
            for (var r = row; r >= 0; r--)
                if (layout.Rows[r].Cells[lane] is { IsPass: false } cell) { time = cell.Time; break; }
        return time.AddSeconds(fromAbove ? 1 : -1);
    }
}

/// <summary>
/// A finished task that waited on one which is open again cannot stay finished: it is opened too (and shows dependent),
/// and so on down the chain, across projects. Runs after every change.
/// </summary>
public static class PlanCascade
{
    /// <summary>The ids of every done node in the projects.</summary>
    public static HashSet<string> DoneIds(IEnumerable<PlanNode> projects) =>
        projects.SelectMany(p => p.SelfAndDescendants()).Where(n => n.IsDone).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Opens again every done node that waits on one of <paramref name="opened"/>, then those that wait on what that opened,
    /// until nothing more opens. Each project is changed through the store, so its file is read again first and its parents
    /// follow. Returns the titles of the nodes it opened.
    /// </summary>
    public static List<string> ReopenWaiters(ProjectStore store, IEnumerable<string> opened)
    {
        var titles = new List<string>();
        // Only nodes still there and open: a deleted one holds nothing up (links to it are ignored).
        var open = OpenNow(store, opened);
        while (open.Count > 0)
        {
            var before = DoneIds(store.Projects);
            var waiters = store.Projects
                .Select(p => (p.Id, Ids: p.SelfAndDescendants().Where(n => n.IsDone && n.WaitsOn?.Any(open.Contains) == true).Select(n => n.Id).ToList()))
                .Where(x => x.Ids.Count > 0)
                .ToList();
            if (waiters.Count == 0) break;
            foreach (var (projectId, ids) in waiters)
                store.Change(projectId, p =>
                {
                    foreach (var id in ids)
                        if (p.Find(id)?.Node is { IsDone: true } n)
                        {
                            titles.Add(n.Title);
                            PlanStates.Reopen(n);
                        }
                });
            open = before;
            open.ExceptWith(DoneIds(store.Projects));
            open = OpenNow(store, open);
        }
        return titles;
    }

    private static HashSet<string> OpenNow(ProjectStore store, IEnumerable<string> ids)
    {
        var open = store.Projects.SelectMany(p => p.SelfAndDescendants()).Where(n => !n.IsDone).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        open.IntersectWith(ids);
        return open;
    }
}

/// <summary>Where a dragged task would land: its project, its new parent, its level in the column and its start.</summary>
/// <summary>Where a dragged task would land: its project, its new parent, its level in the column, its start, and the sibling it goes just before (null: after them all).</summary>
public sealed record DropPlan(PlanNode Project, PlanNode Parent, int Depth, DateTimeOffset Start, PlanNode? Before = null)
{
    /// <summary>Puts <paramref name="node"/> into <see cref="Parent"/>'s list just before <see cref="Before"/> (or last): siblings that start at the same moment keep the list's order.</summary>
    public void Place(PlanNode parent, PlanNode node)
    {
        parent.Children.Remove(node);
        var at = Before is null ? -1 : parent.Children.FindIndex(c => c.Id == Before.Id);
        if (at < 0) parent.Children.Add(node);
        else parent.Children.Insert(at, node);
    }
}

public static class PlanDrops
{
    /// <summary>
    /// Works out a drop of <paramref name="node"/> (shown on <paramref name="fromRow"/>) onto <paramref name="row"/> of column
    /// <paramref name="lane"/>, at the level the box was dragged to (<paramref name="wantedDepth"/>, 1 for a task of the
    /// project). Like an outline: the box goes after the last box above that spot (before the one there when dragged up),
    /// and can be a sub-task of that box, or a sibling of it or of any task above it, up to a task of the project, but no
    /// further left than the box just below that spot, so it lands exactly at the line, in order among its siblings. It never
    /// goes inside itself. Null when there is nothing above that spot in the column (before the project starts).
    /// </summary>
    public static DropPlan? Plan(RootLayout layout, PlanNode node, int fromRow, int row, int lane, int wantedDepth)
    {
        if (lane < 0 || lane >= layout.Lanes.Count || row < 0 || row >= layout.Rows.Count) return null;
        var moving = node.SelfAndDescendants().Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var down = row > fromRow;
        PlanNode? anchor = null;
        for (var r = down || row == fromRow ? row : row - 1; r >= 0 && anchor is null; r--)
            if (layout.Rows[r].Cells[lane]?.Node is { } n && !moving.Contains(n.Id)) anchor = n;
        if (anchor is null) return null;
        var path = new List<PlanNode>();
        for (PlanNode? n = anchor; n is not null; n = layout.States.Parent(n)) path.Insert(0, n);
        // Not further left than the box just below the spot: in the middle of a task's sub-tasks it can be one of them or go
        // deeper, never a level up (that would jump past the rest of them). Lifting it out is done below the last of them.
        RootCell? next = null;
        for (var r = down || row == fromRow ? row + 1 : row; r < layout.Rows.Count && next is null; r++)
            if (layout.Rows[r].Cells[lane] is { Node: { } n } cell && !moving.Contains(n.Id)) next = cell;
        var least = Math.Clamp(next?.Depth ?? 1, 1, path.Count);
        var depth = Math.Clamp(wantedDepth, least, path.Count);
        var parent = path[depth - 1];
        // Between the sibling above the spot and the one below it: by start, and by list order when they start together.
        var before = next is { Depth: var d } && d == depth ? next.Node : null;
        var after = depth < path.Count ? path[depth] : null;
        var start = row == fromRow ? node.Created : PlanMoves.DropTime(layout, row, lane, down);
        if (after is not null && start < after.Created) start = after.Created;
        if (before is not null && start > before.Created) start = before.Created;
        if (start < parent.Created) start = parent.Created;
        return new DropPlan(layout.Lanes[lane].Project, parent, depth, start, before);
    }
}
