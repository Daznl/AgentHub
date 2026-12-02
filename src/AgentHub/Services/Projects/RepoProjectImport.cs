using System.Globalization;
using System.Text.Json;
using AgentHub.Services.Instructions;
using AgentHub.Services.Todo;

namespace AgentHub.Services.Projects;

/// <summary>A merged pull request, to become a done task: opened at <see cref="Opened"/>, ticked off at <see cref="Merged"/>.</summary>
public sealed record MergedPullRequest(int Number, string Title, DateTimeOffset Opened, DateTimeOffset Merged);

/// <summary>What is read from one repository for its project.</summary>
public sealed record RepoFacts(
    string Name,
    string Folder,
    DateTimeOffset? FirstCommit,
    DateTimeOffset? LastActivity,
    TodoDocument? Todo,
    IReadOnlyList<MergedPullRequest>? PullRequests);

/// <summary>What one import did to one repository's project.</summary>
public sealed record RepoImportResult(string Name, bool Created, bool Archived, int TodoTasks, int PullRequests, string? Problem = null);

/// <summary>
/// Makes one project per registered repository, tied to it by its folder: started at the first commit, archived when nothing
/// happened in it for <see cref="InactiveAfter"/>, with the tasks of its <c>TODO.md</c> and, when asked, every merged pull
/// request as a done task. Importing again finds each project by its folder and adds only what is new; a project that
/// already exists keeps its name, dates and archived state, which are the owner's.
/// </summary>
public static class RepoProjectImport
{
    public static readonly TimeSpan InactiveAfter = TimeSpan.FromDays(90);

    /// <summary>Reads a repository's facts: git dates, the to-do file, and merged pull requests through <c>gh</c> when asked.</summary>
    public static async Task<RepoFacts> ReadAsync(ProcessRunner runner, string name, string folder, bool pullRequests, CancellationToken cancel = default)
    {
        DateTimeOffset? first = null, last = null;
        // The root commits (one, or more after histories were joined); the earliest is where the project starts.
        var roots = await runner.RunAsync("git", ["log", "--max-parents=0", "--format=%aI", "HEAD"], folder, cancel, TimeSpan.FromSeconds(30));
        if (roots.ExitCode == 0)
            foreach (var line in roots.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (DateTimeOffset.TryParse(line, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) && (first is null || t < first)) first = t;
        var latest = await runner.RunAsync("git", ["log", "-1", "--all", "--format=%cI"], folder, cancel, TimeSpan.FromSeconds(30));
        if (latest.ExitCode == 0 && DateTimeOffset.TryParse(latest.StdOut.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var l)) last = l;

        TodoDocument? todo = null;
        var todoPath = TodoDocument.FindPath(folder);
        if (File.Exists(todoPath))
        {
            try { todo = TodoDocument.Parse(InstructionFiles.Load(todoPath).Text); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        IReadOnlyList<MergedPullRequest>? prs = null;
        if (pullRequests)
        {
            var gh = await runner.RunAsync("gh", ["pr", "list", "--state", "merged", "--limit", "500", "--json", "number,title,createdAt,mergedAt"], folder, cancel, TimeSpan.FromSeconds(60));
            if (gh.ExitCode == 0) prs = ParsePullRequests(gh.StdOut);
        }
        return new RepoFacts(name, folder, first, last, todo, prs);
    }

    public static List<MergedPullRequest> ParsePullRequests(string json)
    {
        var list = new List<MergedPullRequest>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var pr in doc.RootElement.EnumerateArray())
            {
                if (!pr.TryGetProperty("number", out var n) || n.ValueKind != JsonValueKind.Number) continue;
                var title = pr.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                if (!Date(pr, "createdAt", out var opened) || !Date(pr, "mergedAt", out var merged)) continue;
                list.Add(new MergedPullRequest(n.GetInt32(), title, opened, merged));
            }
        }
        catch (JsonException) { }
        return list;
    }

    private static bool Date(JsonElement e, string name, out DateTimeOffset value)
    {
        value = default;
        return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out value);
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

    /// <summary>Sets up a project created for the repository: its start, and archived when inactive.</summary>
    public static void Start(PlanNode project, RepoFacts facts, DateTimeOffset now)
    {
        if (facts.FirstCommit is { } first) project.Created = Second(first.ToLocalTime());
        project.Folder = facts.Folder;
        project.Archived = facts.LastActivity is { } last && now - last > InactiveAfter;
    }

    /// <summary>The task the merged pull requests hang under, so a busy repository does not flood its project.</summary>
    public const string PullRequestsTitle = "Merged pull requests";

    /// <summary>
    /// Adds the to-do tasks and merged pull requests not yet in the project. Pull requests go under one
    /// <see cref="PullRequestsTitle"/> task, which runs from the first one opened to the last one merged. Returns how many of
    /// each were added and that task when this call made it (the window starts it closed).
    /// </summary>
    public static (int Todo, int PullRequests, PlanNode? NewGroup) AddWork(PlanNode project, RepoFacts facts, DateTimeOffset now)
    {
        var todo = facts.Todo is { } doc ? TodoImport.Into(project, doc, now) : 0;
        var prs = 0;
        PlanNode? newGroup = null;
        var merged = (facts.PullRequests ?? []).OrderBy(p => p.Opened).ToList();
        if (merged.Count == 0) return (todo, 0, null);

        var group = project.Children.FirstOrDefault(c => c.Title == PullRequestsTitle);
        if (group is null)
        {
            group = newGroup = project.AddChild(PullRequestsTitle, Second(merged[0].Opened.ToLocalTime()));
            group.Notes = "Brought in from GitHub by ⬇ Repositories: each pull request from when it was opened to when it was merged.";
        }
        foreach (var pr in merged)
        {
            var prefix = $"#{pr.Number} ";
            if (project.SelfAndDescendants().Any(n => n.Title.StartsWith(prefix, StringComparison.Ordinal))) continue;
            var task = group.AddChild(prefix + pr.Title.Trim(), Second(pr.Opened.ToLocalTime()));
            task.Done = Second(pr.Merged.ToLocalTime());
            prs++;
        }
        if (group.Children.Count > 0)
        {
            var first = group.Children.Min(c => c.Created);
            if (first < group.Created) group.Created = first;
            group.Done = group.Children.Max(c => c.Done ?? c.Created);
        }
        return (todo, prs, newGroup);
    }

    private static DateTimeOffset Second(DateTimeOffset t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, t.Second, t.Offset);
}
