using System.IO;
using System.Text.Json;
using AgentHub.Controls;
using AgentHub.Services.Projects;

namespace AgentHub.Tests;

/// <summary>Task states: active, dependent, complete; parents from their children; links between tasks.</summary>
public class PlanStatesTests : IDisposable
{
    private readonly string _root = Path.Combine(@"C:\data\agenthub\tests", "states " + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static DateTimeOffset At(int month, int day, int hour = 9) => new(2026, month, day, hour, 0, 0, TimeSpan.FromHours(8));

    private static PlanNode Project(string title) => new() { Title = title, Created = At(1, 1) };

    [Fact]
    public void A_leaf_is_active_until_ticked_and_a_parent_is_complete_only_when_all_its_children_are()
    {
        var p = Project("P");
        var task = p.AddChild("Task", At(1, 2));
        var a = task.AddChild("A", At(1, 3));
        var b = task.AddChild("B", At(1, 4));

        a.Done = At(1, 5);
        PlanStates.Derive(p);
        var states = new StateMap([p]);
        Assert.Equal(TaskState.Complete, states.Of(a));
        Assert.Equal(TaskState.Active, states.Of(b));
        Assert.Equal(TaskState.Active, states.Of(task));
        Assert.Null(task.Done);

        b.Done = At(1, 9);
        PlanStates.Derive(p);
        Assert.Equal(At(1, 9), task.Done);
        Assert.Equal(At(1, 9), p.Done);
        Assert.Equal(TaskState.Complete, new StateMap([p]).Of(p));
    }

    [Fact]
    public void Ticking_a_parent_ticks_everything_open_under_it_and_keeps_earlier_dates()
    {
        var p = Project("P");
        var task = p.AddChild("Task", At(1, 2));
        var early = task.AddChild("Early", At(1, 3));
        early.Done = At(1, 4);
        var deep = task.AddChild("Open", At(1, 5)).AddChild("Deeper", At(1, 6));

        PlanStates.Finish(task, At(2, 1));
        PlanStates.Derive(p);

        Assert.Equal(At(1, 4), early.Done);
        Assert.Equal(At(2, 1), deep.Done);
        Assert.Equal(At(2, 1), task.Done);
    }

    [Fact]
    public void Opening_a_task_again_opens_its_parents_and_only_the_sub_tasks_that_finished_with_it()
    {
        var p = Project("P");
        var task = p.AddChild("Task", At(1, 2));
        var early = task.AddChild("Early", At(1, 3));
        early.Done = At(1, 4);
        var last = task.AddChild("Last", At(1, 5));
        PlanStates.Finish(task, At(2, 1));
        PlanStates.Derive(p);
        Assert.NotNull(p.Done);

        PlanStates.Reopen(task);
        PlanStates.Derive(p);

        Assert.Null(task.Done);
        Assert.Null(last.Done);
        Assert.Equal(At(1, 4), early.Done);
        Assert.Null(p.Done);
    }

    [Fact]
    public void Opening_a_leaf_again_opens_the_chain_above_it()
    {
        var p = Project("P");
        var a = p.AddChild("A", At(1, 2));
        var b = a.AddChild("B", At(1, 3));
        var c = b.AddChild("C", At(1, 4));
        PlanStates.Finish(p, At(2, 1));
        PlanStates.Derive(p);

        PlanStates.Reopen(c);
        PlanStates.Derive(p);

        Assert.All(new[] { p, a, b, c }, n => Assert.Null(n.Done));
    }

    [Fact]
    public void A_new_sub_task_under_a_complete_task_opens_it_and_its_parents()
    {
        var p = Project("P");
        var task = p.AddChild("Task", At(1, 2));
        task.AddChild("Done", At(1, 3)).Done = At(1, 4);
        PlanStates.Derive(p);
        Assert.NotNull(task.Done);

        task.AddChild("More", At(2, 1));
        PlanStates.Derive(p);

        Assert.Null(task.Done);
        Assert.Null(p.Done);
    }

    [Fact]
    public void A_task_waiting_by_hand_or_on_an_unfinished_task_is_dependent_until_that_one_is_complete()
    {
        var p = Project("P");
        var blocker = p.AddChild("Blocker", At(1, 2));
        var waits = p.AddChild("Waits", At(1, 3));
        waits.WaitsOn = [blocker.Id];
        var person = p.AddChild("Person", At(1, 4));
        person.Waiting = true;

        var states = new StateMap([p]);
        Assert.Equal(TaskState.Waiting, states.Of(waits));
        Assert.Equal(TaskState.Waiting, states.Of(person));
        Assert.Equal(TaskState.Active, states.Of(blocker));

        blocker.Done = At(2, 1);
        Assert.Equal(TaskState.Active, new StateMap([p]).Of(waits));
    }

    [Fact]
    public void Sub_tasks_of_a_waiting_task_are_dependent_too_but_get_no_arrows()
    {
        var p = Project("P");
        var blocker = p.AddChild("Blocker", At(1, 2));
        var task = p.AddChild("Task", At(1, 3));
        var step = task.AddChild("Step", At(1, 3));
        var deeper = step.AddChild("Deeper", At(1, 3));
        task.WaitsOn = [blocker.Id];

        var states = new StateMap([p]);
        Assert.Equal(TaskState.Waiting, states.Of(task));
        Assert.Equal(TaskState.Waiting, states.Of(step));
        Assert.Equal(TaskState.Waiting, states.Of(deeper));
        Assert.False(states.WaitsItself(step));
        Assert.Single(states.Links());

        blocker.Done = At(2, 1);
        states = new StateMap([p]);
        Assert.Equal(TaskState.Active, states.Of(deeper));
        Assert.Equal(TaskState.Active, states.Of(task));
    }

    [Fact]
    public void A_parent_is_active_while_any_open_child_can_move_and_dependent_when_all_of_them_wait()
    {
        var p = Project("P");
        var task = p.AddChild("Task", At(1, 2));
        var a = task.AddChild("A", At(1, 3));
        var b = task.AddChild("B", At(1, 4));
        b.Waiting = true;
        task.AddChild("C", At(1, 5)).Done = At(1, 6);

        Assert.Equal(TaskState.Active, new StateMap([p]).Of(task));
        a.Waiting = true;
        var states = new StateMap([p]);
        Assert.Equal(TaskState.Waiting, states.Of(task));
        Assert.Equal(TaskState.Waiting, states.Of(p));
    }

    [Fact]
    public void Links_cross_projects_and_refuse_loops_and_the_tasks_own_tree()
    {
        var p = Project("P");
        var q = Project("Q");
        var a = p.AddChild("A", At(1, 2));
        var sub = a.AddChild("Sub", At(1, 3));
        var other = q.AddChild("Other", At(1, 4));
        var otherSub = other.AddChild("Other sub", At(1, 5));
        otherSub.WaitsOn = [a.Id];

        var states = new StateMap([p, q]);
        Assert.Equal(TaskState.Waiting, states.Of(otherSub));
        Assert.Equal(TaskState.Waiting, states.Of(other));
        Assert.Equal(q, states.ProjectOf(otherSub));
        Assert.NotNull(states.CannotLink(a, a));
        Assert.NotNull(states.CannotLink(a, sub));
        Assert.NotNull(states.CannotLink(sub, a));
        Assert.NotNull(states.CannotLink(sub, other));
        Assert.NotNull(states.CannotLink(otherSub, a));
        // "Other sub" already waits on A, so A waiting on it, or on "Other" above it, would be a loop.
        Assert.NotNull(states.CannotLink(a, otherSub));
        Assert.NotNull(states.CannotLink(a, other));
        var free = q.AddChild("Free", At(1, 6));
        Assert.Null(new StateMap([p, q]).CannotLink(a, free));
    }

    [Fact]
    public void On_hold_covers_everything_open_under_it_until_done()
    {
        var p = Project("P");
        var held = p.AddChild("Held", At(1, 2));
        held.OnHold = true;
        var sub = held.AddChild("Sub", At(1, 3));
        sub.Waiting = true;
        var finished = held.AddChild("Finished", At(1, 4));
        finished.Done = At(1, 5);

        var states = new StateMap([p]);
        Assert.Equal(TaskState.OnHold, states.Of(held));
        Assert.Equal(TaskState.OnHold, states.Of(sub));
        Assert.Equal(TaskState.Complete, states.Of(finished));
        Assert.Equal(TaskState.OnHold, states.Of(p));

        held.OnHold = false;
        Assert.Equal(TaskState.Waiting, new StateMap([p]).Of(held));
    }

    [Fact]
    public void A_parent_is_active_before_dependent_before_on_hold()
    {
        var p = Project("P");
        var hold = p.AddChild("Hold", At(1, 2));
        hold.OnHold = true;
        var wait = p.AddChild("Wait", At(1, 3));
        wait.Waiting = true;
        var go = p.AddChild("Go", At(1, 4));

        Assert.Equal(TaskState.Active, new StateMap([p]).Of(p));
        go.Done = At(1, 5);
        Assert.Equal(TaskState.Waiting, new StateMap([p]).Of(p));
        wait.Done = At(1, 6);
        Assert.Equal(TaskState.OnHold, new StateMap([p]).Of(p));
    }

    [Fact]
    public void Projects_in_a_hidden_state_are_left_out_unless_picked_and_keep_their_colour()
    {
        var a = new PlanNode { Title = "A", Created = At(1, 1) };
        a.AddChild("Open", At(1, 2));
        var b = new PlanNode { Title = "B", Created = At(1, 3), OnHold = true };
        b.AddChild("Later", At(1, 4));
        var c = new PlanNode { Title = "C", Created = At(1, 5) };
        c.AddChild("Open", At(1, 6));
        var hidden = new HashSet<TaskState> { TaskState.OnHold };

        var layout = ProjectRoots.Build([a, b, c], new RootOptions(new HashSet<string>(), HiddenStates: hidden));
        Assert.Equal(["A", "C"], layout.Lanes.Select(l => l.Project.Title));
        Assert.Equal(2, layout.Lanes[1].ColourIndex);
        Assert.Equal(["B"], ProjectRoots.Build([a, b, c], new RootOptions(new HashSet<string>(), OnlyProject: b.Id, HiddenStates: hidden)).Lanes.Select(l => l.Project.Title));
    }

    [Fact]
    public void Moving_a_task_takes_its_sub_tasks_along_keeps_done_dates_and_never_goes_before_its_parent()
    {
        var p = Project("P");
        var task = p.AddChild("Task", At(1, 10));
        var sub = task.AddChild("Sub", At(1, 12));
        sub.Done = At(1, 13);

        Assert.Equal(At(1, 20), PlanMoves.Move(task, p, At(1, 20)));
        Assert.Equal(At(1, 22), sub.Created);
        Assert.Equal(At(1, 13), sub.Done);

        // Not before what it is part of: the project for a task, the task for a sub-task.
        Assert.Equal(p.Created, PlanMoves.Move(task, p, p.Created.AddDays(-30)));
        Assert.Equal(task.Created, PlanMoves.Move(sub, task, task.Created.AddDays(-5)));
    }

    [Fact]
    public void A_drop_lands_after_what_is_on_the_row_when_dragged_down_and_before_it_when_dragged_up()
    {
        var p = Project("P");
        var a = p.AddChild("A", At(1, 2));
        var b = p.AddChild("B", At(1, 3));
        var c = p.AddChild("C", At(1, 4));
        var layout = ProjectRoots.Build([p], new RootOptions(new HashSet<string>()));
        var rowOfB = layout.Find(b.Id)!.Value.Row;

        PlanMoves.Move(a, p, PlanMoves.DropTime(layout, rowOfB, 0, fromAbove: true));
        Assert.Equal(["B", "A", "C"], ProjectRoots.Ordered(p).Select(n => n.Title));

        layout = ProjectRoots.Build([p], new RootOptions(new HashSet<string>()));
        PlanMoves.Move(c, p, PlanMoves.DropTime(layout, layout.Find(b.Id)!.Value.Row, 0, fromAbove: false));
        Assert.Equal(["C", "B", "A"], ProjectRoots.Ordered(p).Select(n => n.Title));
    }

    [Fact]
    public void Opening_a_task_in_the_middle_of_a_chain_opens_every_finished_task_after_it_across_projects()
    {
        var store = new ProjectStore(_root);
        var p = store.Create("P", At(1, 1));
        var q = store.Create("Q", At(1, 1));
        string a = "", b = "", c = "", d = "", other = "";
        store.Change(p.Id, x =>
        {
            var na = x.AddChild("A", At(1, 2));
            var nb = x.AddChild("B", At(1, 3));
            nb.WaitsOn = [na.Id];
            (a, b) = (na.Id, nb.Id);
            other = x.AddChild("Unrelated", At(1, 4)).Id;
        });
        store.Change(q.Id, x =>
        {
            var parent = x.AddChild("Q task", At(1, 5));
            var nc = parent.AddChild("C", At(1, 5));
            nc.WaitsOn = [b];
            c = nc.Id;
            var nd = x.AddChild("D", At(1, 6));
            nd.WaitsOn = [parent.Id];
            d = nd.Id;
        });
        store.Change(p.Id, x => PlanStates.Finish(x, At(2, 1)));
        store.Change(q.Id, x => PlanStates.Finish(x, At(2, 2)));
        Assert.All(store.Projects.SelectMany(x => x.SelfAndDescendants()), n => Assert.True(n.IsDone));

        // B, in the middle, is opened again: C waited on it, and D waited on C's parent, which C's opening opened.
        var before = PlanCascade.DoneIds(store.Projects);
        store.Change(p.Id, x => PlanStates.Reopen(x.Find(b)!.Value.Node));
        before.ExceptWith(PlanCascade.DoneIds(store.Projects));
        var opened = PlanCascade.ReopenWaiters(store, before);

        Assert.Equal(["C", "D"], opened);
        var states = new StateMap(store.Projects);
        Assert.Equal(TaskState.Active, states.Of(states.Node(b)!));
        Assert.Equal(TaskState.Waiting, states.Of(states.Node(c)!));
        Assert.Equal(TaskState.Waiting, states.Of(states.Node(d)!));
        Assert.Equal(TaskState.Complete, states.Of(states.Node(a)!));
        Assert.Equal(TaskState.Complete, states.Of(states.Node(other)!));
        Assert.False(states.Node(q.Id)!.IsDone);
    }

    [Fact]
    public void Dragging_sideways_picks_the_level_like_an_outline()
    {
        var p = Project("P");
        var a = p.AddChild("A", At(1, 2));
        var a1 = a.AddChild("A1", At(1, 3));
        var b = p.AddChild("B", At(1, 5));
        var c = p.AddChild("C", At(1, 6));
        var layout = ProjectRoots.Build([p], new RootOptions(new HashSet<string>()));
        int Row(PlanNode n) => layout.Find(n.Id)!.Value.Row;

        // C dragged up onto B's row: lands before B, after A1. Level 3 = under A1, 2 = under A, 1 = a task of the project.
        Assert.Equal(a1, PlanDrops.Plan(layout, c, Row(c), Row(b), 0, 3)!.Parent);
        Assert.Equal(a, PlanDrops.Plan(layout, c, Row(c), Row(b), 0, 2)!.Parent);
        Assert.Equal(p, PlanDrops.Plan(layout, c, Row(c), Row(b), 0, 1)!.Parent);
        // Too far right is a sub-task of the box above; too far left is still a task of the project.
        Assert.Equal(a1, PlanDrops.Plan(layout, c, Row(c), Row(b), 0, 9)!.Parent);
        Assert.Equal(p, PlanDrops.Plan(layout, c, Row(c), Row(b), 0, -3)!.Parent);

        // Dragged right on its own row: C goes inside B, keeping its start.
        var inside = PlanDrops.Plan(layout, c, Row(c), Row(c), 0, 2)!;
        Assert.Equal(b, inside.Parent);
        Assert.Equal(c.Created, inside.Start);

        // A never goes inside itself: dragged down onto A1's row it can only follow A1 as a task of the project.
        Assert.Equal(p, PlanDrops.Plan(layout, a, Row(a), Row(a1), 0, 3)!.Parent);
    }

    [Fact]
    public void In_the_middle_of_a_tasks_sub_tasks_a_drop_stays_among_them_and_lands_in_order()
    {
        var p = Project("P");
        var a = p.AddChild("A", At(1, 2));
        var a1 = a.AddChild("A1", At(1, 3));
        var a2 = a.AddChild("A2", At(1, 4));
        var b = p.AddChild("B", At(1, 6));
        var layout = ProjectRoots.Build([p], new RootOptions(new HashSet<string>()));
        int Row(PlanNode n) => layout.Find(n.Id)!.Value.Row;

        // B dragged up between A1 and A2 and far left: it cannot be a task of the project there (it would jump past A2),
        // so it becomes A's sub-task, between A1 and A2.
        var plan = PlanDrops.Plan(layout, b, Row(b), Row(a2), 0, 1)!;
        Assert.Equal(a, plan.Parent);
        Assert.Equal(2, plan.Depth);
        p.Children.Remove(b);
        a.Children.Add(b);
        PlanMoves.Move(b, a, plan.Start);
        Assert.Equal(["A1", "B", "A2"], ProjectRoots.Ordered(a).Select(n => n.Title));

        // Below the last sub-task, left lifts it out to a task of the project again.
        layout = ProjectRoots.Build([p], new RootOptions(new HashSet<string>()));
        Assert.Equal(p, PlanDrops.Plan(layout, a1, Row(a1), layout.Find(a2.Id)!.Value.Row, 0, 1)!.Parent);
    }

    [Fact]
    public void Two_sub_tasks_that_start_together_swap_when_one_is_dragged_above_the_other()
    {
        // Like a session's steps: every one starts when the task did.
        var p = Project("P");
        var task = p.AddChild("Task", At(1, 2));
        var first = task.AddChild("First", At(1, 2));
        var second = task.AddChild("Second", At(1, 2));
        var layout = ProjectRoots.Build([p], new RootOptions(new HashSet<string>()));
        int Row(PlanNode n) => layout.Find(n.Id)!.Value.Row;

        var plan = PlanDrops.Plan(layout, second, Row(second), Row(first), 0, 2)!;
        Assert.Equal(task, plan.Parent);
        Assert.Equal(first, plan.Before);
        plan.Place(task, second);
        PlanMoves.Move(second, task, plan.Start);
        Assert.Equal(["Second", "First"], ProjectRoots.Ordered(task).Select(n => n.Title));

        // And back down below it.
        layout = ProjectRoots.Build([p], new RootOptions(new HashSet<string>()));
        var back = PlanDrops.Plan(layout, second, Row(second), Row(first), 0, 2)!;
        Assert.Null(back.Before);
        back.Place(task, second);
        PlanMoves.Move(second, task, back.Start);
        Assert.Equal(["First", "Second"], ProjectRoots.Ordered(task).Select(n => n.Title));
    }

    [Fact]
    public void Dragging_into_another_column_moves_the_task_to_that_project_and_never_before_it_starts()
    {
        var p = Project("P");
        var task = p.AddChild("Task", At(1, 2));
        var q = new PlanNode { Title = "Q", Created = At(1, 10) };
        var qa = q.AddChild("QA", At(1, 11));
        var layout = ProjectRoots.Build([p, q], new RootOptions(new HashSet<string>()));
        int Row(PlanNode n) => layout.Find(n.Id)!.Value.Row;

        var plan = PlanDrops.Plan(layout, task, Row(task), Row(qa), 1, 2)!;
        Assert.Equal(q, plan.Project);
        Assert.Equal(qa, plan.Parent);
        Assert.True(plan.Start >= qa.Created);
        // Above where Q starts there is nothing of Q to land after.
        Assert.Null(PlanDrops.Plan(layout, task, Row(task), Row(task), 1, 1));
    }

    [Fact]
    public void A_link_to_a_deleted_task_is_ignored()
    {
        var p = Project("P");
        var a = p.AddChild("A", At(1, 2));
        a.WaitsOn = ["gone"];
        Assert.Equal(TaskState.Active, new StateMap([p]).Of(a));
        Assert.Empty(new StateMap([p]).Links());
    }

    [Fact]
    public void An_old_file_with_a_ticked_parent_and_open_children_reads_as_all_done()
    {
        Directory.CreateDirectory(_root);
        var p = Project("Old");
        var task = p.AddChild("Task", At(1, 2));
        var open = task.AddChild("Never ticked", At(1, 3));
        var early = task.AddChild("Ticked", At(1, 3));
        early.Done = At(1, 4);
        task.Done = At(1, 10);
        File.WriteAllText(Path.Combine(_root, p.Id + ".json"), JsonSerializer.Serialize(p));

        var store = new ProjectStore(_root);
        store.Load();
        var read = store.Get(p.Id)!;
        var t = read.Children[0];
        Assert.Equal(At(1, 10), t.Children[0].Done);
        Assert.Equal(At(1, 4), t.Children[1].Done);
        Assert.Equal(At(1, 10), t.Done);
        Assert.Equal(At(1, 10), read.Done);
        Assert.Equal(open.Id, t.Children[0].Id);
    }

    [Fact]
    public void Every_change_through_the_store_carries_up_the_tree_and_links_are_saved()
    {
        var store = new ProjectStore(_root);
        var p = store.Create("P", At(1, 1));
        string leaf = "", other = "";
        store.Change(p.Id, x =>
        {
            var t = x.AddChild("Task", At(1, 2));
            leaf = t.AddChild("Leaf", At(1, 3)).Id;
            other = x.AddChild("Other", At(1, 4)).Id;
        });
        store.Change(p.Id, x => x.Find(leaf)!.Value.Node.Done = At(1, 5));
        Assert.Equal(At(1, 5), store.Get(p.Id)!.Children[0].Done);

        store.Change(p.Id, x => x.Find(other)!.Value.Node.WaitsOn = [leaf]);
        var again = new ProjectStore(_root);
        again.Load();
        Assert.Equal([leaf], again.Get(p.Id)!.Find(other)!.Value.Node.WaitsOn);
        Assert.DoesNotContain("\"waiting\"", File.ReadAllText(store.PathOf(p.Id)));
    }

    [Fact]
    public void An_arrow_runs_from_the_waiting_box_to_the_one_it_waits_on_or_its_closed_parent()
    {
        var p = Project("P");
        var target = p.AddChild("Target", At(1, 2));
        var inner = target.AddChild("Inner", At(1, 3));
        var waits = p.AddChild("Waits", At(1, 5));
        waits.WaitsOn = [inner.Id];

        var open = ProjectRoots.Build([p], new RootOptions(new HashSet<string>()));
        var r = WaitArrows.Route(open, waits, inner)!.Value;
        Assert.True(r.Open);
        Assert.Equal(WaitArrows.ArrowWay.Round, r.Way);
        Assert.Equal(open.Find(inner.Id)!.Value.Row * ProjectRootRow.RowHeight + ProjectRootRow.RowHeight / 2, r.To.Y);
        Assert.True(r.From.Y > r.To.Y);

        // Ticking either end keeps the arrow, no longer holding anything up.
        waits.Done = At(2, 1);
        var ticked = WaitArrows.Route(ProjectRoots.Build([p], new RootOptions(new HashSet<string>())), waits, inner);
        Assert.NotNull(ticked);
        Assert.False(ticked!.Value.Open);
        waits.Done = null;
        inner.Done = At(2, 1);
        Assert.False(WaitArrows.Route(ProjectRoots.Build([p], new RootOptions(new HashSet<string>())), waits, inner)!.Value.Open);
        inner.Done = null;

        var closed = ProjectRoots.Build([p], new RootOptions(new HashSet<string> { target.Id }));
        var c = WaitArrows.Route(closed, waits, inner)!.Value;
        Assert.Equal(closed.Find(target.Id)!.Value.Row * ProjectRootRow.RowHeight + ProjectRootRow.RowHeight / 2, c.To.Y);
    }

    [Fact]
    public void An_arrow_round_a_column_steps_out_past_the_arrows_inside_it()
    {
        var p = Project("P");
        var a = p.AddChild("A", At(1, 2));
        var a1 = a.AddChild("A1", At(1, 3));
        var a2 = a.AddChild("A2", At(1, 4));
        var a3 = a.AddChild("A3", At(1, 5));
        var b = p.AddChild("B", At(1, 6));
        var other = Project("Other");
        var o = other.AddChild("O", At(1, 7));
        a2.WaitsOn = [a1.Id];  // inner, between sub-tasks
        a3.WaitsOn = [a1.Id];  // wraps a2 -> a1
        b.WaitsOn = [a.Id];    // wraps both
        o.WaitsOn = [a3.Id];   // to another column: not round

        var layout = ProjectRoots.Build([p, other], new RootOptions(new HashSet<string>()));
        var routes = new[] { (a2, a1), (a3, a1), (b, a), (o, a3) }.Select(x => WaitArrows.Route(layout, x.Item1, x.Item2)!.Value).ToList();
        Assert.Equal([0, 1, 2, 0], WaitArrows.NestLevels(routes));
    }
}
