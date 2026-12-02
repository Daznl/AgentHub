using AgentHub.Services.History;
using AgentHub.Services.Instructions;
using AgentHub.Services.Todo;

namespace AgentHub.Services.Projects;

/// <summary>What one import did to one repository's project.</summary>
public sealed record RepoImportResult(string Name, bool Created, int Sessions, int TodoTasks, int Failed, string? Problem = null);

/// <summary>
/// Makes one project per registered repository, tied to it by its folder, from the coding sessions that ran in it (its
/// worktrees too): the project starts at its first session and is archived when the last one is over
/// <see cref="InactiveAfter"/> old; each session becomes a task (see <see cref="SessionTasks"/>) with its steps as
/// sub-tasks, from the session's start to its end when its aim was reached. The repository's <c>TODO.md</c> tasks come too.
/// Nothing is read from GitHub. Importing again finds each project by its folder and each task by its session, adds only
/// what is new and summarises again only sessions that grew; it never unticks, and a project already there keeps its
/// name, dates and archived state.
/// </summary>
public static class RepoProjectImport
{
    public static readonly TimeSpan InactiveAfter = TimeSpan.FromDays(90);

    /// <summary>A session written to this recently may still be running: its task stays open.</summary>
    public static readonly TimeSpan StillRunning = TimeSpan.FromMinutes(30);

    /// <summary>The title and note of the pull request group an earlier version made; removed on import, as the owner asked.</summary>
    private const string OldPullRequestsTitle = "Merged pull requests";
    private const string OldPullRequestsNote = "Brought in from GitHub";

    /// <summary>Every session recorded in any of <paramref name="folders"/>, live or archived, each once, oldest first.</summary>
    public static List<SessionSummary> ReadSessions(IEnumerable<string> folders, string? archiveRoot) =>
        folders
            .SelectMany(f => SessionHistoryReader.ListSessions(f, archiveRoot: archiveRoot))
            .GroupBy(s => Path.GetFileName(s.FilePath), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.MaxBy(s => s.SizeBytes)!)
            .OrderBy(s => s.StartedAt)
            .ToList();

    public static TodoDocument? ReadTodo(string folder)
    {
        var path = TodoDocument.FindPath(folder);
        if (!File.Exists(path)) return null;
        try { return TodoDocument.Parse(InstructionFiles.Load(path).Text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The project already tied to <paramref name="folder"/>, if any.</summary>
    public static PlanNode? ProjectFor(IEnumerable<PlanNode> projects, string folder) =>
        projects.FirstOrDefault(p => p.Folder is { Length: > 0 } f && SameFolder(f, folder));

    public static bool SameFolder(string a, string b)
    {
        static string Norm(string p)
        {
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return p.TrimEnd('\\', '/'); }
        }
        return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Sets up a project made for the repository: it starts at its first session and is archived when quiet.</summary>
    public static void Start(PlanNode project, string folder, IReadOnlyList<SessionSummary> sessions, DateTimeOffset now)
    {
        project.Folder = folder;
        if (sessions.Count == 0) return;
        project.Created = Second(sessions.Min(s => s.StartedAt).ToLocalTime());
        project.Archived = now - sessions.Max(s => s.LastActivity) > InactiveAfter;
    }

    /// <summary>Whether the session needs summarising: not yet in the project, or grown since it was.</summary>
    public static bool NeedsSummary(PlanNode project, SessionSummary session)
    {
        if (TaskFor(project, session) is { } task) return task.SessionSize < session.SizeBytes;
        return !(project.SkippedSessions?.TryGetValue(Path.GetFileName(session.FilePath), out var size) == true && size >= session.SizeBytes);
    }

    public static PlanNode? TaskFor(PlanNode project, SessionSummary session)
    {
        var key = Path.GetFileName(session.FilePath);
        return project.SelfAndDescendants().FirstOrDefault(n => string.Equals(n.Session, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Puts a summarised session into the project: a task from the session's start, ticked at its end when its aim was
    /// reached, with its steps under it. A session already there gets the new title, new steps and newly done ticks.
    /// A session with nothing worth a task is remembered on the project, so it is not asked about again until it grows.
    /// </summary>
    public static void Apply(PlanNode project, SessionSummary session, SessionTask summary, DateTimeOffset now)
    {
        var task = TaskFor(project, session);
        if (summary.Skip && task is null)
        {
            (project.SkippedSessions ??= new(StringComparer.OrdinalIgnoreCase))[Path.GetFileName(session.FilePath)] = session.SizeBytes;
            return;
        }
        var running = now - session.LastActivity < StillRunning;
        var start = Second(session.StartedAt.ToLocalTime());
        var end = Second(session.LastActivity.ToLocalTime());
        if (task is null)
        {
            task = project.AddChild(summary.Title, start);
            task.Session = Path.GetFileName(session.FilePath);
        }
        else if (!summary.Skip) task.Title = summary.Title;
        task.SessionSize = session.SizeBytes;

        foreach (var step in summary.Steps)
        {
            var node = task.Children.FirstOrDefault(c => string.Equals(c.Title, step.Title, StringComparison.OrdinalIgnoreCase))
                       ?? task.AddChild(step.Title, start);
            if (step.Done && !running && node.Done is null) node.Done = end;
        }
        // A finished session finished its steps too: a task is complete only with all its sub-tasks.
        if (summary.Finished && !running && task.Done is null) PlanStates.Finish(task, end);
    }

    /// <summary>Adds the tasks of the repository's to-do file that are not in the project yet.</summary>
    public static int AddTodo(PlanNode project, TodoDocument? todo, DateTimeOffset now) => todo is null ? 0 : TodoImport.Into(project, todo, now);

    /// <summary>Removes the pull request group an earlier import made (its title and note), nothing else. Returns how many items went.</summary>
    public static int RemoveOldPullRequests(PlanNode project)
    {
        var removed = 0;
        foreach (var group in project.Children.Where(c => c.Title == OldPullRequestsTitle && c.Notes?.StartsWith(OldPullRequestsNote, StringComparison.Ordinal) == true).ToList())
        {
            removed += group.SelfAndDescendants().Count();
            project.Children.Remove(group);
        }
        return removed;
    }

    private static DateTimeOffset Second(DateTimeOffset t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, t.Second, t.Offset);
}
