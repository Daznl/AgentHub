using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentHub.Controls;
using AgentHub.Services.Projects;
using AgentHub.Services.History;
using AgentHub.Services.Todo;

namespace AgentHub.Tests;

/// <summary>The project roots: the store that keeps them, the layout that draws them on a time line, and the TODO.md import.</summary>
public class ProjectRootsTests : IDisposable
{
    private readonly string _root = Path.Combine(@"C:\data\agenthub\tests", "projects " + Guid.NewGuid().ToString("N")[..8]);
    private static readonly HashSet<string> None = [];

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static DateTimeOffset At(int month, int day, int hour = 9) => new(2026, month, day, hour, 0, 0, TimeSpan.FromHours(8));

    // ---- Store -------------------------------------------------------------------------------------------------

    [Fact]
    public void A_project_and_its_tasks_are_kept_in_its_own_file()
    {
        var store = new ProjectStore(_root);
        var project = store.Create("Raptor", At(1, 5));
        store.Change(project.Id, p => p.AddChild("Build the API", At(1, 6)).AddChild("Write the schema", At(1, 7)));

        var again = new ProjectStore(_root);
        Assert.Empty(again.Load());
        var read = Assert.Single(again.Projects);
        Assert.Equal("Raptor", read.Title);
        Assert.Equal("Write the schema", read.Children[0].Children[0].Title);
        Assert.True(File.Exists(Path.Combine(_root, project.Id + ".json")));
    }

    [Fact]
    public void A_change_lands_on_the_newest_file_when_it_was_changed_elsewhere()
    {
        var mine = new ProjectStore(_root);
        var project = mine.Create("Raptor");
        var theirs = new ProjectStore(_root);
        theirs.Load();
        theirs.Change(project.Id, p => p.AddChild("Their task"));

        mine.Change(project.Id, p => p.AddChild("My task"));

        var check = new ProjectStore(_root);
        check.Load();
        Assert.Equal(["Their task", "My task"], check.Projects[0].Children.Select(c => c.Title));
    }

    [Fact]
    public void Refresh_reads_only_what_changed_and_notices_a_removed_file()
    {
        var mine = new ProjectStore(_root);
        var a = mine.Create("A");
        mine.Create("B");
        Assert.False(mine.Refresh());

        var theirs = new ProjectStore(_root);
        theirs.Load();
        theirs.Change(a.Id, p => p.Title = "A renamed");
        Assert.True(mine.Refresh());
        Assert.Contains(mine.Projects, p => p.Title == "A renamed");

        File.Delete(theirs.PathOf(a.Id));
        Assert.True(mine.Refresh());
        Assert.Single(mine.Projects);
    }

    [Fact]
    public void Deleting_a_project_moves_its_file_aside()
    {
        var store = new ProjectStore(_root);
        var project = store.Create("Old");
        store.Delete(project.Id);
        Assert.Empty(store.Projects);
        Assert.False(File.Exists(store.PathOf(project.Id)));
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "deleted"), project.Id + "-*.json"));
    }

    [Fact]
    public void A_file_that_does_not_parse_is_skipped_and_named()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "broken.json"), "{ not json");
        var store = new ProjectStore(_root);
        store.Create("Fine");
        var unreadable = store.Load();
        Assert.Single(store.Projects);
        Assert.EndsWith("broken.json", Assert.Single(unreadable));
    }

    // ---- Layout ------------------------------------------------------------------------------------------------

    private static PlanNode Project(string title, DateTimeOffset created) => new() { Title = title, Created = created };

    private static RootLayout Build(IEnumerable<PlanNode> projects, IReadOnlySet<string>? collapsed = null, bool all = false) =>
        ProjectRoots.Build(projects, new RootOptions(collapsed ?? None, IncludeArchived: all));

    [Fact]
    public void Without_the_time_line_every_project_starts_on_the_top_row()
    {
        var old = Project("Old", At(1, 5));
        old.AddChild("First", At(1, 6));
        old.AddChild("Second", At(3, 1));
        var fresh = Project("Fresh", At(6, 1));
        fresh.AddChild("Only", At(6, 3));

        var layout = ProjectRoots.Build([old, fresh], new RootOptions(None, Timeline: false));

        Assert.False(layout.Timeline);
        Assert.Equal(3, layout.Rows.Count);
        Assert.Equal(["Old", "Fresh"], layout.Rows[0].Cells.Select(c => c?.Node?.Title));
        Assert.Equal(["First", "Only"], layout.Rows[1].Cells.Select(c => c?.Node?.Title));
        Assert.Equal(["Second", null], layout.Rows[2].Cells.Select(c => c?.Node?.Title));
        Assert.DoesNotContain(layout.Rows, r => r.FirstOfDay || r.Cells.Any(c => c is { IsPass: true }));
        // With it, the later project starts further down, on its own day.
        Assert.True(ProjectRoots.Build([old, fresh], new RootOptions(None)).Find(fresh.Id)!.Value.Row > 0);
    }

    [Fact]
    public void Without_the_time_line_a_drop_takes_its_time_from_its_own_column()
    {
        var old = Project("Old", At(1, 5));
        var first = old.AddChild("First", At(1, 6));
        var fresh = Project("Fresh", At(6, 1));
        fresh.AddChild("A", At(6, 3));
        fresh.AddChild("B", At(6, 4));
        var layout = ProjectRoots.Build([old, fresh], new RootOptions(None, Timeline: false));

        // Row 2 holds only Fresh's B; Old's column ends at First on row 1.
        Assert.Equal(first.Created.AddSeconds(1), PlanMoves.DropTime(layout, 2, 0, fromAbove: true));
        Assert.Equal(At(6, 4).AddSeconds(-1), PlanMoves.DropTime(layout, 2, 1, fromAbove: false));
    }

    /// <summary>A cell as outline text: the guides drawn as │ ├ └, then the title; a pass as its lines only; nothing as ".".</summary>
    private static string Describe(RootCell? c) => c is null ? "."
        : string.Concat(c.Guides.Select(g => g switch { GuideKind.Through => "│", GuideKind.Tee => "├", GuideKind.Elbow => "└", _ => " " })) + (c.Node?.Title ?? "");

    /// <summary>Each row as its cells, one per project column, joined by " | ".</summary>
    private static List<string> Describe(RootLayout layout) => layout.Rows.Select(r => string.Join(" | ", r.Cells.Select(Describe))).ToList();

    [Fact]
    public void Each_project_has_its_own_column_and_its_tasks_go_down_beneath_it()
    {
        var p = Project("Raptor", At(1, 5));
        var api = p.AddChild("API", At(1, 6));
        p.AddChild("UI", At(1, 8));
        // A sub-task started after UI still sits under API, and UI moves down to follow it.
        api.AddChild("Auth", At(1, 20));
        var other = Project("Other", At(1, 6));
        other.AddChild("Only task", At(1, 9));

        var layout = Build([other, p]);
        Assert.Equal(["Raptor", "Other"], layout.Lanes.Select(l => l.Project.Title));
        Assert.Equal([3, 2], layout.Lanes.Select(l => l.Columns));
        Assert.Equal(
        [
            "Raptor | .",
            "├API | Other",
            "││ | └Only task",
            "│└Auth | .",
            "└UI | .",
        ], Describe(layout));
        Assert.Equal([true, true, true, true, false], layout.Rows.Select(r => r.FirstOfDay));
        var ui = layout.Rows[4].Cells[0]!;
        Assert.Equal(At(1, 20), ui.Time);
        Assert.Same(p, ui.Parent);
        Assert.Same(api, layout.Rows[3].Cells[0]!.Parent);
        Assert.True(layout.Rows[2].Cells[0]!.IsPass);
    }

    [Fact]
    public void Projects_busy_on_the_same_day_share_its_rows_from_the_top()
    {
        var a = Project("A", At(1, 1, 8));
        a.AddChild("A1", At(1, 1, 9));
        a.AddChild("A2", At(1, 1, 10));
        var b = Project("B", At(1, 1, 11));

        var layout = Build([a, b]);
        Assert.Equal(["A | B", "├A1 | .", "└A2 | ."], Describe(layout));
        Assert.Equal(At(1, 1, 8), layout.Rows[0].Time);
        Assert.Equal([true, false, false], layout.Rows.Select(r => r.FirstOfDay));
    }

    [Fact]
    public void Lines_pass_down_through_the_rows_between_a_parent_and_its_next_child()
    {
        var p = Project("P", At(1, 1));
        var task = p.AddChild("Task", At(1, 2));
        task.AddChild("Step", At(1, 5));
        p.AddChild("Next", At(1, 6));
        var q = Project("Q", At(1, 3));
        q.AddChild("Q1", At(1, 4));

        Assert.Equal(
        [
            "P | .",
            "├Task | .",
            "││ | Q",
            "││ | └Q1",
            "│└Step | .",
            "└Next | .",
        ], Describe(Build([p, q])));
    }

    [Fact]
    public void Children_follow_the_order_they_were_started_and_the_list_order_breaks_ties()
    {
        var p = Project("P", At(2, 1));
        p.AddChild("Later", At(2, 5));
        p.AddChild("Earlier than the project", At(1, 1));
        p.AddChild("Same time A", At(2, 3));
        p.AddChild("Same time B", At(2, 3));

        Assert.Equal(["P", "├Earlier than the project", "├Same time A", "├Same time B", "└Later"], Describe(Build([p])));
    }

    [Fact]
    public void A_done_task_stays_in_its_place_with_no_row_of_its_own_for_the_tick()
    {
        var p = Project("P", At(1, 1));
        var task = p.AddChild("Task", At(1, 2));
        task.AddChild("Step", At(1, 2)).Done = At(1, 3);
        task.Done = At(3, 1);

        Assert.Equal(["P", "└Task", " └Step"], Describe(Build([p])));
    }

    [Fact]
    public void Closing_a_box_hides_what_is_under_it_and_counts_it()
    {
        var p = Project("P", At(1, 1));
        var task = p.AddChild("Task", At(1, 2));
        task.AddChild("Open sub-task", At(1, 4)).AddChild("Deeper", At(1, 5));
        task.AddChild("Done sub-task", At(1, 5)).Done = At(1, 6);
        p.AddChild("Next", At(1, 7));

        var layout = Build([p], new HashSet<string> { task.Id });
        Assert.Equal(["P", "├Task", "└Next"], Describe(layout));
        var cell = layout.Rows[1].Cells[0]!;
        Assert.True(cell.Collapsed);
        Assert.True(cell.HasChildren);
        Assert.False(cell.ChildrenBelow);
        Assert.Equal(3, cell.HiddenCount);
        Assert.Equal(1, cell.HiddenDone);
        Assert.Equal(2, layout.Lanes[0].Columns);
    }

    [Fact]
    public void A_node_is_found_by_its_row_and_column()
    {
        var p = Project("P", At(1, 1));
        var q = Project("Q", At(1, 2));
        var task = q.AddChild("Task", At(1, 3));

        var layout = Build([p, q]);
        Assert.Equal((2, 1), layout.Find(task.Id));
        Assert.Null(layout.Find("missing"));
    }

    [Fact]
    public void Archived_projects_show_only_when_asked_and_every_project_keeps_its_colour()
    {
        var old = Project("Old", At(1, 1));
        old.Archived = true;
        var current = Project("Current", At(1, 2));

        var active = Build([old, current]);
        Assert.Equal(["Current"], active.Lanes.Select(l => l.Project.Title));
        var all = Build([old, current], all: true);
        Assert.Equal(["Old", "Current"], all.Lanes.Select(l => l.Project.Title));
        Assert.Equal(1, active.Lanes[0].ColourIndex);
        Assert.Equal(1, all.Lanes[1].ColourIndex);
        Assert.Equal(1, active.Rows[0].Cells[0]!.ColourIndex);
    }

    [Fact]
    public void No_projects_draw_no_rows()
    {
        var layout = Build([]);
        Assert.Empty(layout.Rows);
        Assert.Empty(layout.Lanes);
    }


    // ---- TODO.md import ----------------------------------------------------------------------------------------

    [Fact]
    public void A_todo_file_comes_in_nested_and_a_second_import_adds_only_what_is_new()
    {
        var p = Project("P", At(1, 1));
        var todo = TodoDocument.Parse("# To do\n\n- [ ] Build\n  - [x] Schema\n  - [ ] Endpoints\n- [x] Plan\n");
        Assert.Equal(4, TodoImport.Into(p, todo, At(2, 1)));
        Assert.Equal(["Build", "Plan"], p.Children.Select(c => c.Title));
        Assert.Equal(["Schema", "Endpoints"], p.Children[0].Children.Select(c => c.Title));
        Assert.True(p.Children[0].Children[0].IsDone);
        Assert.Equal(At(2, 1), p.Children[1].Done);

        var more = TodoDocument.Parse("- [ ] Build\n  - [ ] Endpoints\n  - [ ] Tests\n");
        Assert.Equal(1, TodoImport.Into(p, more, At(2, 2)));
        Assert.Equal(["Schema", "Endpoints", "Tests"], p.Children[0].Children.Select(c => c.Title));
    }

    // ---- Repositories and sessions -----------------------------------------------------------------------------

    private static SessionSummary Session(string name, DateTimeOffset start, DateTimeOffset last, long size = 1000) =>
        new(Path.Combine(@"C:\t", name + ".jsonl"), Services.Context.ContextSource.ClaudeCode, null, null, start, last, size);

    [Fact]
    public void A_repository_project_starts_at_its_first_session_and_is_archived_when_quiet()
    {
        var sessions = new[] { Session("a", At(2, 1), At(2, 2)), Session("b", At(1, 5), At(5, 1)) };
        var busy = new PlanNode { Title = "raptor" };
        RepoProjectImport.Start(busy, @"C:\Projects\raptor", sessions, At(6, 1));
        Assert.Equal(At(1, 5), busy.Created);
        Assert.Equal(@"C:\Projects\raptor", busy.Folder);
        Assert.False(busy.Archived);

        var quiet = new PlanNode { Title = "raptor" };
        RepoProjectImport.Start(quiet, @"C:\Projects\raptor", sessions, At(9, 1));
        Assert.True(quiet.Archived);
    }

    [Fact]
    public void A_session_becomes_a_task_with_its_steps_ticked_at_its_end_when_done()
    {
        var project = new PlanNode { Title = "raptor", Created = At(1, 1) };
        var s = Session("s1", At(2, 1, 9), At(2, 1, 15));
        Assert.True(RepoProjectImport.NeedsSummary(project, s));
        RepoProjectImport.Apply(project, s, new SessionTask("Build the grade model", true,
            [new SessionStep("Fit the variogram", true), new SessionStep("Export blocks", false)], false), At(3, 1));

        var task = Assert.Single(project.Children);
        Assert.Equal("Build the grade model", task.Title);
        Assert.Equal("s1.jsonl", task.Session);
        Assert.Equal(At(2, 1, 9), task.Created);
        Assert.Equal(At(2, 1, 15), task.Done);
        Assert.Equal(At(2, 1, 15), task.Children[0].Done);
        // A finished session finished its steps too: the task is complete only with all of them.
        Assert.Equal(At(2, 1, 15), task.Children[1].Done);
        Assert.False(RepoProjectImport.NeedsSummary(project, s));
    }

    [Fact]
    public void A_session_still_running_stays_open_and_is_summarised_again_once_it_grew()
    {
        var project = new PlanNode { Title = "p", Created = At(1, 1) };
        var now = At(2, 1, 10);
        var live = Session("s", At(2, 1, 9), now.AddMinutes(-5), size: 100);
        RepoProjectImport.Apply(project, live, new SessionTask("Fix the load", true, [new SessionStep("Find the timeout", true)], false), now);
        var task = project.Children[0];
        Assert.Null(task.Done);
        Assert.Null(task.Children[0].Done);

        var grown = live with { SizeBytes = 500, LastActivity = now.AddHours(1) };
        Assert.True(RepoProjectImport.NeedsSummary(project, grown));
        RepoProjectImport.Apply(project, grown,
            new SessionTask("Fix the drill-hole load", true, [new SessionStep("Find the timeout", true), new SessionStep("Add a retry", true)], false), now.AddHours(3));
        Assert.Single(project.Children);
        Assert.Equal("Fix the drill-hole load", task.Title);
        Assert.Equal(["Find the timeout", "Add a retry"], task.Children.Select(c => c.Title));
        Assert.NotNull(task.Done);
        Assert.False(RepoProjectImport.NeedsSummary(project, grown));
    }

    [Fact]
    public void A_session_with_nothing_worth_a_task_is_remembered_and_not_asked_about_again()
    {
        var project = new PlanNode { Title = "p", Created = At(1, 1) };
        var s = Session("hi", At(2, 1), At(2, 1, 10), size: 300);
        RepoProjectImport.Apply(project, s, new SessionTask("", false, [], Skip: true), At(3, 1));
        Assert.Empty(project.Children);
        Assert.False(RepoProjectImport.NeedsSummary(project, s));
        Assert.True(RepoProjectImport.NeedsSummary(project, s with { SizeBytes = 900 }));
    }

    [Fact]
    public void The_pull_request_group_an_earlier_import_made_is_removed_and_nothing_else()
    {
        var project = new PlanNode { Title = "p" };
        var old = project.AddChild("Merged pull requests");
        old.Notes = "Brought in from GitHub by ⬇ Repositories: each pull request from when it was opened to when it was merged.";
        old.AddChild("#1 feat: x");
        project.AddChild("Merged pull requests"); // the owner's own task of that name stays
        project.AddChild("Something else");
        Assert.Equal(2, RepoProjectImport.RemoveOldPullRequests(project));
        Assert.Equal(["Merged pull requests", "Something else"], project.Children.Select(c => c.Title));
    }

    [Fact]
    public void A_project_is_found_by_its_folder_however_it_is_spelled()
    {
        var project = new PlanNode { Title = "x", Folder = @"C:\Projects\Raptor\" };
        Assert.Same(project, RepoProjectImport.ProjectFor([project], @"c:\projects\raptor"));
        Assert.Null(RepoProjectImport.ProjectFor([project], @"C:\Projects\Raptor2"));
    }

    [Fact]
    public void Turns_keep_the_owners_messages_with_the_last_answer_to_each()
    {
        var turns = SessionTasks.Turns(
        [
            new HistoryEntry(HistoryKind.Prompt, "/clear", null),
            new HistoryEntry(HistoryKind.Prompt, "Build the roots window", At(1, 1)),
            new HistoryEntry(HistoryKind.ToolCall, "Read x", null),
            new HistoryEntry(HistoryKind.Reply, "I'll start with the store.", null),
            new HistoryEntry(HistoryKind.Reply, "Done: store and layout.", null),
            new HistoryEntry(HistoryKind.Prompt, "sub agent prompt", null, IsSubAgent: true),
            new HistoryEntry(HistoryKind.Prompt, "[AGENTHUB] nudge", null),
            new HistoryEntry(HistoryKind.Prompt, "yes", At(1, 2)),
        ]);
        Assert.Equal(2, turns.Count);
        Assert.Equal("Build the roots window", turns[0].Prompt);
        Assert.Equal("Done: store and layout.", turns[0].Answer);
        Assert.Null(turns[1].Answer);
    }

    [Fact]
    public void The_request_stays_small_whatever_the_session_holds()
    {
        var turns = Enumerable.Range(1, 300).Select(i => new SessionTurn(null, $"message {i} " + new string('x', 5000), new string('y', 5000))).ToList();
        var request = SessionTasks.BuildRequest("raptor", Session("s", At(1, 1), At(1, 2)), turns);
        Assert.True(request.Length < 30_000, $"request is {request.Length} characters");
        Assert.Contains("[1] Owner: message 1 ", request);
        Assert.Contains("[300] Owner: message 300 ", request);
        Assert.Contains("messages left out", request);
    }

    [Fact]
    public void The_summary_reads_title_steps_and_skip()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"title":"Build the roots window","finished":true,"skip":false,
             "steps":[{"title":"Write the store","done":true},{"title":"","done":true},{"title":"Draw boxes","done":false}]}
            """);
        var task = SessionTasks.Read(doc.RootElement);
        Assert.Equal("Build the roots window", task.Title);
        Assert.True(task.Finished);
        Assert.False(task.Skip);
        Assert.Equal([new SessionStep("Write the store", true), new SessionStep("Draw boxes", false)], task.Steps);

        using var empty = System.Text.Json.JsonDocument.Parse("""{"title":"","finished":false,"skip":false,"steps":[]}""");
        Assert.True(SessionTasks.Read(empty.RootElement).Skip);
    }

    /// <summary>
    /// The newest few sessions of this repository, summarised by the real Claude Code into
    /// <c>C:\data\agenthub\tests\session-tasks-real</c> (never the real projects folder) and drawn to
    /// <c>session-tasks-real.png</c> when <c>AGENTHUB_RENDER_DIR</c> is set. Opt in with <c>AGENTHUB_LIVE_REVIEW=1</c>: it uses model usage.
    /// </summary>
    [LiveFact("claude", "AGENTHUB_LIVE_REVIEW")]
    public async Task Live_this_repositorys_latest_sessions_become_tasks()
    {
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var root = @"C:\data\agenthub\tests\session-tasks-real";
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        var store = new ProjectStore(root);
        var sessions = RepoProjectImport.ReadSessions([repo], HistoryArchiver.DefaultRoot);
        var project = store.Create("AgentHub", folder: repo);
        store.Change(project.Id, p => RepoProjectImport.Start(p, repo, sessions, PlanNode.Now()));
        var runner = new Services.ProcessRunner();
        foreach (var s in sessions.TakeLast(6))
        {
            var turns = SessionTasks.ReadTurns(s);
            if (turns.Count == 0) continue;
            var summary = await SessionTasks.SummariseAsync(runner, "claude", "haiku", SessionTasks.BuildRequest("AgentHub", s, turns), CancellationToken.None);
            store.Change(project.Id, p => RepoProjectImport.Apply(p, s, summary, PlanNode.Now()));
        }
        Assert.NotEmpty(store.Get(project.Id)!.Children);
        OnSta(() =>
        {
            var layout = ProjectRoots.Build(store.Projects, new RootOptions(None, IncludeArchived: true));
            var panel = new StackPanel { Width = 1000, Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x11, 0x1B)) };
            panel.Resources["RowTool"] = new Style(typeof(System.Windows.Controls.Button));
            foreach (var row in layout.Rows.TakeLast(50)) panel.Children.Add(new ProjectRootRow { DataContext = new RootRowView(row, layout, new StubHost()) });
            Render(panel, "session-tasks-real.png");
        });
    }

    // ---- Drawing -----------------------------------------------------------------------------------------------

    /// <summary>A year of made-up work in three projects, one archived, for the drawings.</summary>
    public static List<PlanNode> Sample()
    {
        var raptor = Project("Raptor", At(1, 6, 9));
        raptor.Folder = @"C:\Projects\raptor";
        var ingest = raptor.AddChild("Ingest the drill-hole data", At(1, 7, 10));
        ingest.AddChild("Map the source tables", At(1, 8, 11)).Done = At(1, 12, 15);
        ingest.AddChild("Load to Snowflake", At(1, 13, 9)).Done = At(2, 2, 16);
        ingest.Done = At(2, 3, 10);
        var model = raptor.AddChild("Grade model", At(2, 4, 9));
        model.AddChild("Variogram fit", At(2, 5, 14)).Done = At(2, 9, 11);
        model.AddChild("Block model export", At(2, 20, 10));
        model.Notes = "Check with geology before export.";

        var hub = Project("AgentHub", At(1, 20, 8));
        var story = hub.AddChild("Session story", At(2, 1, 9));
        story.Done = At(2, 6, 17);
        // A wait that is over: both ends done, the arrow stays, in gold.
        story.WaitsOn = [ingest.Children[0].Id];
        var roots = hub.AddChild("Project roots", At(2, 18, 9));
        roots.AddChild("Store and layout", At(2, 18, 10)).Done = At(2, 19, 12);
        var window = roots.AddChild("Window", At(2, 19, 13));
        // Waits on the other project's export (an arrow across columns) and on a sign-off nobody named.
        window.WaitsOn = [model.Children[1].Id];
        model.AddChild("Geology sign-off", At(2, 21, 9)).Waiting = true;

        var old = Project("Site visit", At(1, 2, 7));
        old.AddChild("Book flights", At(1, 2, 8)).Done = At(1, 3, 9);
        old.Done = At(1, 15, 12);
        var later = hub.AddChild("Dark theme polish", At(2, 22, 9));
        later.OnHold = true;
        later.AddChild("Scrollbar colours", At(2, 22, 10));
        old.Archived = true;
        return [raptor, hub, old];
    }

    [Fact]
    public void The_rows_draw_each_project_in_its_colour() => OnSta(() =>
    {
        var layout = ProjectRoots.Build(Sample(), new RootOptions(None, IncludeArchived: true));
        var host = new StubHost();
        var panel = new StackPanel { Width = 1300, Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x11, 0x1B)) };
        panel.Resources["RowTool"] = new Style(typeof(System.Windows.Controls.Button));
        foreach (var row in layout.Rows) panel.Children.Add(new ProjectRootRow { DataContext = new RootRowView(row, layout, host) });
        var pixels = Render(panel, "project-roots-rows.png");

        // Projects take the Timeline's branch colours in the order they were started: Site visit, Raptor, AgentHub.
        Assert.True(Count(pixels, Color.FromRgb(0xC0, 0x84, 0xFC)) > 200, "Site visit's roots are violet");
        Assert.True(Count(pixels, Color.FromRgb(0x34, 0xD3, 0x99)) > 200, "Raptor's roots are green");
        Assert.True(Count(pixels, Color.FromRgb(0xFB, 0xBF, 0x24)) > 200, "AgentHub's roots are amber");
    });

    /// <summary>
    /// The whole window off screen, with the sample projects. It needs AgentHub's application resources, so it makes the
    /// process's one <see cref="Application"/>: run it on its own (<c>AGENTHUB_RENDER_WINDOW=1</c>, filtered to this test)
    /// with <c>AGENTHUB_RENDER_DIR</c> set, then look at <c>projects-window.png</c>.
    /// </summary>
    [RenderWindowFact]
    public void The_window_renders_off_screen() => OnSta(() =>
    {
        var store = new ProjectStore(_root);
        foreach (var p in Sample())
        {
            var created = store.Create(p.Title, p.Created, p.Folder);
            store.Change(created.Id, c => { c.Children = p.Children; c.Done = p.Done; c.Archived = p.Archived; c.Notes = p.Notes; });
        }
        var app = new App();
        app.InitializeComponent();
        var window = new ProjectsWindow(store);
        var content = (FrameworkElement)window.Content;
        var resources = window.Resources;
        window.Resources = new ResourceDictionary();
        window.Content = null;
        var frame = new Border { Background = (Brush)app.Resources["WindowBackgroundBrush"], Child = content, Width = 1320, Height = 820 };
        frame.Resources.MergedDictionaries.Add(resources);
        Render(frame, null, settle: () =>
        {
            var list = FindChild<ListBox>(content)!;
            var raptor = store.Projects.First(p => p.Title == "Raptor");
            window.Select(raptor, raptor.SelfAndDescendants().First(n => n.Title == "Load to Snowflake"));
            // A box being dragged: the line where it would land, with the start it would get.
            FindChild<WaitArrows>(content)!.ShowDrop((9, 0, 2, "under “Grade model” · 2026-02-18 10:00"));
            if (FindChild<ScrollViewer>(list) is { } scroller) scroller.ScrollToEnd();
        }, save: "projects-window.png");

        // Zoomed out to half, as kept in view\view.json.
        Directory.CreateDirectory(Path.Combine(_root, "view"));
        File.WriteAllText(Path.Combine(_root, "view", "view.json"), "{\"Zoom\":0.5,\"HiddenStates\":[]}");
        var zoomed = new ProjectsWindow(store);
        var zoomedContent = (FrameworkElement)zoomed.Content;
        var zoomedResources = zoomed.Resources;
        zoomed.Resources = new ResourceDictionary();
        zoomed.Content = null;
        var zoomedFrame = new Border { Background = (Brush)app.Resources["WindowBackgroundBrush"], Child = zoomedContent, Width = 1320, Height = 820 };
        zoomedFrame.Resources.MergedDictionaries.Add(zoomedResources);
        Render(zoomedFrame, null, save: "projects-window-zoomed.png");

        // Time line off: every project packed from the top row, no date column.
        File.WriteAllText(Path.Combine(_root, "view", "view.json"), "{\"Zoom\":1,\"HiddenStates\":[],\"Timeline\":false}");
        var packed = new ProjectsWindow(store);
        var packedContent = (FrameworkElement)packed.Content;
        var packedResources = packed.Resources;
        packed.Resources = new ResourceDictionary();
        packed.Content = null;
        var packedFrame = new Border { Background = (Brush)app.Resources["WindowBackgroundBrush"], Child = packedContent, Width = 1320, Height = 820 };
        packedFrame.Resources.MergedDictionaries.Add(packedResources);
        Render(packedFrame, null, save: "projects-window-no-timeline.png");

        // The menus' items as the app draws them: tick boxes on items that can be ticked, the state dot as an icon.
        var menuStyle = (Style)app.Resources[typeof(ContextMenu)];
        var items = new StackPanel { Width = 240, Background = new SolidColorBrush(Color.FromRgb(0x10, 0x18, 0x26)) };
        items.Resources.Add(typeof(MenuItem), menuStyle.Resources[typeof(MenuItem)]);
        foreach (var (state, shown, enabled) in new[] { (TaskState.Active, true, true), (TaskState.Waiting, true, true), (TaskState.OnHold, false, false), (TaskState.Complete, false, true) })
            items.Children.Add(new MenuItem
            {
                Header = $"Projects {TaskPaint.Name(state)}", IsCheckable = true, IsChecked = shown, IsEnabled = enabled,
                Icon = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = TaskPaint.Fill(state) },
            });
        items.Children.Add(new MenuItem { Header = "Waits on… (W)" });
        // A submenu header (🧭 Orchestrate's paused runs): an arrow, and its items in a pop-out of the same palette.
        var header = new MenuItem { Header = "▶ Resume run: Staged build · step 1 of 3" };
        header.Items.Add(new MenuItem { Header = "▶ Resume on this session" });
        header.Items.Add(new MenuItem { Header = "🗑 Delete run…" });
        items.Children.Add(header);
        Render(items, null, save: "menu-items.png");
        Assert.Equal(MenuItemRole.SubmenuHeader, header.Role);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)header.Template.FindName("Arrow", header)).Visibility);
        var popup = (System.Windows.Controls.Primitives.Popup)header.Template.FindName("PART_Popup", header);
        var submenu = (FrameworkElement)popup.Child;
        popup.Child = null; // drawn here instead of in a window of its own on screen
        var opened = new Border { Width = 240, Background = (Brush)app.Resources["WindowBackgroundBrush"], Child = submenu };
        Render(opened, null, save: "menu-submenu.png");
        Assert.Equal(2, FindAll<MenuItem>(submenu).Count);
    });

    private sealed class StubHost : IProjectRowHost
    {
        public string? SelectedNode { get; set; }
        public void Select(PlanNode project, PlanNode node) => SelectedNode = node.Id;
        public void Edit(PlanNode project, PlanNode node) => SelectedNode = node.Id;
        public void ToggleCollapsed(PlanNode node) { }
        public void SetDone(PlanNode project, PlanNode node, bool done) { }
        public void AddUnder(PlanNode project, PlanNode node) { }
        public void StartLink(PlanNode project, PlanNode node) { }
        public void SetWaiting(PlanNode project, PlanNode node, bool waiting) { }
        public void ClearWaits(PlanNode project, PlanNode node) { }
        public void SetOnHold(PlanNode project, PlanNode node, bool onHold) { }
    }

    private static List<T> FindAll<T>(DependencyObject parent) where T : DependencyObject
    {
        var found = new List<T>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) found.Add(t);
            found.AddRange(FindAll<T>(child));
        }
        return found;
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindChild<T>(child) is { } found) return found;
        }
        return null;
    }

    private static byte[] Render(FrameworkElement element, string? name, Action? settle = null, string? save = null)
    {
        save ??= name;
        element.Measure(new Size(element.Width, double.IsNaN(element.Height) ? double.PositiveInfinity : element.Height));
        var size = new Size(element.Width, double.IsNaN(element.Height) ? element.DesiredSize.Height : element.Height);
        element.Arrange(new Rect(size));
        element.UpdateLayout();
        if (settle is not null)
        {
            settle();
            element.UpdateLayout();
        }
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        if (save is not null && Environment.GetEnvironmentVariable("AGENTHUB_RENDER_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(dir, save));
            png.Save(file);
        }
        var pixels = new byte[(int)size.Width * (int)size.Height * 4];
        bitmap.CopyPixels(pixels, (int)size.Width * 4, 0);
        return pixels;
    }

    private static int Count(byte[] pixels, Color colour)
    {
        var n = 0;
        for (var i = 0; i < pixels.Length; i += 4)
            if (Math.Abs(pixels[i] - colour.B) <= 2 && Math.Abs(pixels[i + 1] - colour.G) <= 2 && Math.Abs(pixels[i + 2] - colour.R) <= 2 && pixels[i + 3] == 255) n++;
        return n;
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}

/// <summary>Runs only with <c>AGENTHUB_RENDER_WINDOW=1</c>: it creates the process's WPF application, so it runs alone.</summary>
public sealed class RenderWindowFactAttribute : FactAttribute
{
    public RenderWindowFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("AGENTHUB_RENDER_WINDOW") != "1")
            Skip = "Set AGENTHUB_RENDER_WINDOW=1 and run this test on its own to render the Projects window to a PNG.";
    }
}