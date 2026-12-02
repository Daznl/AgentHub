using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentHub.Controls;
using AgentHub.Services.Projects;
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
        ProjectRoots.Build(projects, new RootOptions(collapsed ?? None, IncludeArchived: all, Now: At(3, 1)));

    private static string Describe(RootRow r) => r.Kind switch
    {
        RootRowKind.Start => "+" + r.Node!.Title,
        RootRowKind.End => "✓" + r.Node!.Title,
        RootRowKind.Month => "#" + r.Time.ToString("yyyy-MM"),
        _ => "now",
    };

    [Fact]
    public void Rows_run_oldest_first_with_a_tick_where_each_task_was_done_and_now_last()
    {
        var p = Project("Raptor", At(1, 5));
        var api = p.AddChild("API", At(1, 6));
        p.AddChild("UI", At(1, 8));
        api.Done = At(2, 3);

        var layout = Build([p]);
        Assert.Equal(["#2026-01", "+Raptor", "+API", "+UI", "#2026-02", "✓API", "#2026-03", "now"], layout.Rows.Select(Describe));
        var rows = layout.Rows.Where(r => r.Node is not null).ToDictionary(Describe);
        Assert.Equal(0, rows["+Raptor"].Lane);
        Assert.Equal(1, rows["+API"].Lane);
        Assert.Equal(2, rows["+UI"].Lane);
        // UI branches off the project's lane; the project's root runs on through UI's row.
        var uiLine = rows["+UI"].Lines.Single(l => l.Lane == 2);
        Assert.Equal(0, uiLine.ForkFrom);
        Assert.Equal(RootMarker.Task, uiLine.Marker);
        Assert.Contains(rows["+UI"].Lines, l => l.Lane == 0 && l.FromTop && l.ToBottom);
        // API stops at its tick; open UI reaches Now with an arrow.
        Assert.Contains(rows["✓API"].Lines, l => l.Lane == 1 && l.Marker == RootMarker.Done && !l.ToBottom);
        Assert.Contains(layout.Rows[^1].Lines, l => l.Lane == 2 && l.Marker == RootMarker.Open);
        Assert.DoesNotContain(layout.Rows[^1].Lines, l => l.Lane == 1);
    }

    [Fact]
    public void A_lane_is_used_again_once_its_root_has_ended()
    {
        var p = Project("P", At(1, 1));
        var first = p.AddChild("First", At(1, 2));
        first.Done = At(1, 3);
        p.AddChild("Second", At(1, 10));

        var layout = Build([p]);
        Assert.Equal(2, layout.Lanes);
        Assert.Equal(1, layout.Rows.Single(r => r.Kind == RootRowKind.Start && r.Node!.Title == "Second").Lane);
    }

    [Fact]
    public void A_root_ticked_off_keeps_growing_faintly_while_something_under_it_is_open()
    {
        var p = Project("P", At(1, 1));
        var task = p.AddChild("Task", At(1, 2));
        task.Done = At(1, 3);
        task.AddChild("Late sub-task", At(1, 20));

        var layout = Build([p]);
        var lane = layout.Rows.Single(r => r.Kind == RootRowKind.Start && r.Node == task).Lane;
        var sub = layout.Rows.Single(r => r.Kind == RootRowKind.Start && r.Node!.Title == "Late sub-task");
        Assert.Contains(sub.Lines, l => l.Lane == lane && l.AfterDone && l.ToBottom);
        Assert.Equal(lane, sub.Lines.Single(l => l.Marker == RootMarker.Task).ForkFrom);
        Assert.Contains(layout.Rows[^1].Lines, l => l.Lane == lane);
    }

    [Fact]
    public void Closing_a_row_hides_what_is_under_it_but_not_the_shape_of_its_root()
    {
        var p = Project("P", At(1, 1));
        var task = p.AddChild("Task", At(1, 2));
        task.Done = At(1, 3);
        task.AddChild("Open sub-task", At(1, 4));
        task.AddChild("Done sub-task", At(1, 5)).Done = At(1, 6);

        var layout = Build([p], new HashSet<string> { task.Id });
        Assert.DoesNotContain(layout.Rows, r => r.Node?.Title.Contains("sub-task") == true);
        var row = layout.Rows.Single(r => r.Kind == RootRowKind.Start && r.Node == task);
        Assert.True(row.Collapsed);
        Assert.Equal(2, row.HiddenCount);
        Assert.Equal(1, row.HiddenDone);
        // The open sub-task, though hidden, keeps the task's root going to Now.
        Assert.Contains(layout.Rows[^1].Lines, l => l.Lane == row.Lane);
    }

    [Fact]
    public void A_task_dated_before_its_parent_branches_off_at_the_parent()
    {
        var p = Project("P", At(2, 1));
        p.AddChild("Earlier", At(1, 1));

        var layout = Build([p]);
        Assert.Equal(["#2026-02", "+P", "+Earlier", "#2026-03", "now"], layout.Rows.Select(Describe));
    }

    [Fact]
    public void Archived_projects_show_only_when_asked_and_every_project_keeps_its_colour()
    {
        var old = Project("Old", At(1, 1));
        old.Archived = true;
        var current = Project("Current", At(1, 2));

        var active = Build([old, current]);
        Assert.DoesNotContain(active.Rows, r => r.Project == old);
        var all = Build([old, current], all: true);
        Assert.Contains(all.Rows, r => r.Project == old);
        Assert.Equal(1, active.Rows.First(r => r.Project == current).ColourIndex);
        Assert.Equal(1, all.Rows.First(r => r.Project == current).ColourIndex);
    }

    [Fact]
    public void No_projects_draw_no_rows()
    {
        var layout = Build([]);
        Assert.Empty(layout.Rows);
        Assert.Equal(0, layout.Lanes);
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

    // ---- Repositories ------------------------------------------------------------------------------------------

    private static RepoFacts Facts(DateTimeOffset? last, params MergedPullRequest[] prs) => new(
        "raptor", @"C:\Projects\raptor", At(1, 3), last,
        TodoDocument.Parse("- [ ] Export\n  - [x] Schema\n"), prs);

    [Fact]
    public void A_repository_project_starts_at_its_first_commit_and_is_archived_when_quiet()
    {
        var now = At(9, 1);
        var busy = new PlanNode { Title = "raptor" };
        RepoProjectImport.Start(busy, Facts(At(8, 20)), now);
        Assert.Equal(At(1, 3), busy.Created);
        Assert.Equal(@"C:\Projects\raptor", busy.Folder);
        Assert.False(busy.Archived);

        var quiet = new PlanNode { Title = "raptor" };
        RepoProjectImport.Start(quiet, Facts(At(5, 1)), now);
        Assert.True(quiet.Archived);
    }

    [Fact]
    public void Merged_pull_requests_become_done_tasks_once()
    {
        var project = new PlanNode { Title = "raptor", Created = At(1, 3) };
        var facts = Facts(At(8, 1), new MergedPullRequest(7, "feat: map points", At(2, 1), At(2, 3)), new MergedPullRequest(3, "fix: load", At(1, 10), At(1, 11)));
        var (todo, prs, group) = RepoProjectImport.AddWork(project, facts, At(9, 1));
        Assert.Equal((2, 2), (todo, prs));
        Assert.NotNull(group);
        Assert.Equal(["Export", RepoProjectImport.PullRequestsTitle], project.Children.Select(c => c.Title));
        Assert.Equal(["#3 fix: load", "#7 feat: map points"], group.Children.Select(c => c.Title));
        var pr = group.Children.Single(c => c.Title.StartsWith("#7 "));
        Assert.Equal(At(2, 1), pr.Created);
        Assert.Equal(At(2, 3), pr.Done);
        // The group runs from the first pull request opened to the last merged.
        Assert.Equal(At(1, 10), group.Created);
        Assert.Equal(At(2, 3), group.Done);

        Assert.Equal((0, 0, (PlanNode?)null), RepoProjectImport.AddWork(project, facts, At(9, 2)));
        var later = Facts(At(8, 1), new MergedPullRequest(9, "feat: export", At(3, 1), At(3, 4)));
        Assert.Equal(1, RepoProjectImport.AddWork(project, later, At(9, 3)).PullRequests);
        Assert.Equal(At(3, 4), group.Done);
    }

    [Fact]
    public void A_project_is_found_by_its_folder_however_it_is_spelled()
    {
        var project = new PlanNode { Title = "x", Folder = @"C:\Projects\Raptor\" };
        Assert.Same(project, RepoProjectImport.ProjectFor([project], @"c:\projects\raptor"));
        Assert.Null(RepoProjectImport.ProjectFor([project], @"C:\Projects\Raptor2"));
    }

    [Fact]
    public void Pull_requests_parse_from_gh_and_bad_entries_are_skipped()
    {
        var prs = RepoProjectImport.ParsePullRequests("""
            [{"number":34,"title":"feat(projects): roots","createdAt":"2026-12-02T03:00:00Z","mergedAt":"2026-12-02T05:00:00Z"},
             {"number":35,"title":"no dates"}]
            """);
        var pr = Assert.Single(prs);
        Assert.Equal(34, pr.Number);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 5, 0, 0, TimeSpan.Zero), pr.Merged);
        Assert.Empty(RepoProjectImport.ParsePullRequests("not json"));
    }

    [Fact]
    public async Task This_repository_reads_its_first_commit_and_last_activity()
    {
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        if (!Directory.Exists(Path.Combine(repo, ".git"))) return;
        var facts = await RepoProjectImport.ReadAsync(new Services.ProcessRunner(), "AgentHub", repo, pullRequests: false);
        Assert.NotNull(facts.FirstCommit);
        Assert.NotNull(facts.LastActivity);
        Assert.True(facts.FirstCommit < facts.LastActivity);
        Assert.Null(facts.PullRequests);
    }

    /// <summary>
    /// The owner's registered repositories, imported into <c>C:\data\agenthub\tests\repo-import-real</c> (never the real
    /// projects folder), with pull requests, and drawn to <c>repo-import-real.png</c> when <c>AGENTHUB_RENDER_DIR</c> is set.
    /// Opt in with <c>AGENTHUB_LIVE_REPOS=1</c>: it reads every repository and asks GitHub.
    /// </summary>
    [LiveFact("gh", "AGENTHUB_LIVE_REPOS")]
    public async Task Live_the_registered_repositories_import_into_projects()
    {
        var settings = await new Services.SettingsService().LoadAsync();
        var root = @"C:\data\agenthub\tests\repo-import-real";
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        var store = new ProjectStore(root);
        var runner = new Services.ProcessRunner();
        var closed = new HashSet<string>();
        foreach (var repo in settings.Repositories.Where(r => Directory.Exists(r.LocalPath)))
        {
            var facts = await RepoProjectImport.ReadAsync(runner, repo.Name, repo.LocalPath, pullRequests: true);
            var project = store.Create(facts.Name, folder: facts.Folder);
            store.Change(project.Id, p =>
            {
                RepoProjectImport.Start(p, facts, PlanNode.Now());
                if (RepoProjectImport.AddWork(p, facts, PlanNode.Now()).NewGroup is { } g) closed.Add(g.Id);
            });
        }
        Assert.NotEmpty(store.Projects);
        OnSta(() =>
        {
            var layout = ProjectRoots.Build(store.Projects, new RootOptions(closed, IncludeArchived: true));
            var panel = new StackPanel { Width = 1000, Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x11, 0x1B)) };
            panel.Resources["RowTool"] = new Style(typeof(System.Windows.Controls.Button));
            foreach (var row in layout.Rows.TakeLast(60)) panel.Children.Add(new ProjectRootRow { DataContext = new RootRowView(row, layout.Lanes, new StubHost()) });
            Render(panel, "repo-import-real.png");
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
        hub.AddChild("Session story", At(2, 1, 9)).Done = At(2, 6, 17);
        var roots = hub.AddChild("Project roots", At(2, 18, 9));
        roots.AddChild("Store and layout", At(2, 18, 10)).Done = At(2, 19, 12);
        roots.AddChild("Window", At(2, 19, 13));

        var old = Project("Site visit", At(1, 2, 7));
        old.AddChild("Book flights", At(1, 2, 8)).Done = At(1, 3, 9);
        old.Done = At(1, 15, 12);
        old.Archived = true;
        return [raptor, hub, old];
    }

    [Fact]
    public void The_rows_draw_each_project_in_its_colour() => OnSta(() =>
    {
        var layout = ProjectRoots.Build(Sample(), new RootOptions(None, IncludeArchived: true, Now: At(2, 21, 9)));
        var host = new StubHost();
        var panel = new StackPanel { Width = 900, Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x11, 0x1B)) };
        panel.Resources["RowTool"] = new Style(typeof(System.Windows.Controls.Button));
        foreach (var row in layout.Rows) panel.Children.Add(new ProjectRootRow { DataContext = new RootRowView(row, layout.Lanes, host) });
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
            list.SelectedIndex = 3;
            if (FindChild<ScrollViewer>(list) is { } scroller) scroller.ScrollToEnd();
        }, save: "projects-window.png");
    });

    private sealed class StubHost : IProjectRowHost
    {
        public void ToggleCollapsed(PlanNode node) { }
        public void SetDone(PlanNode project, PlanNode node, bool done) { }
        public void AddUnder(PlanNode project, PlanNode node) { }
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
