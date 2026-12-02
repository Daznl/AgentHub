using System.IO;
using System.Windows;
using AgentHub.Services.History;
using AgentHub.Services.Projects;
using MessageBox = System.Windows.MessageBox;

namespace AgentHub;

/// <summary>Where ⬇ Repositories reads from: the registered repositories, Claude Code's command and model, and the history archive.</summary>
public sealed record ProjectSources(Func<IReadOnlyList<(string Name, string Folder)>> Repositories, string ClaudeCommand, string? Model, string? ArchiveRoot);

/// <summary>
/// ⬇ Repositories: a project per registered repository with a task per coding session (see <see cref="RepoProjectImport"/>).
/// Reading the sessions is quick; summarising them asks Claude Code once per new or grown session, a few at a time, in the
/// background, so the window stays usable and fills as answers come. ■ Stop ends it; what was done is kept.
/// </summary>
public partial class ProjectsWindow
{
    private const int Parallel = 4;
    private const int GiveUpAfterFailures = 3;

    private readonly ProjectSources _sources;
    private readonly Services.ProcessRunner _runner = new();
    private CancellationTokenSource? _import;

    private sealed record RepoWork(string Name, string Folder, List<SessionSummary> Sessions, Services.Todo.TodoDocument? Todo);

    private async void ImportRepos_Click(object sender, RoutedEventArgs e)
    {
        if (_import is not null)
        {
            _import.Cancel();
            return;
        }
        var repos = _sources.Repositories().Where(r => !string.IsNullOrWhiteSpace(r.Folder)).ToList();
        if (repos.Count == 0)
        {
            StatusText.Text = "No registered repositories. Add them under 📁 Local Repos first.";
            return;
        }

        _import = new CancellationTokenSource();
        var cancel = _import.Token;
        ImportReposBtn.Content = "■ Stop";
        ImportReposBtn.ToolTip = "Stop summarising; what is done so far is kept, and pressing ⬇ Repositories again carries on.";
        try
        {
            StatusText.Text = $"Looking for the sessions of {repos.Count} repositories…";
            var work = new List<RepoWork>();
            var missing = new List<string>();
            foreach (var (name, folder) in repos)
            {
                if (!Directory.Exists(folder)) { missing.Add(name); continue; }
                // Worktrees beside the main folder hold sessions too (local git only).
                var scope = await Services.Timeline.TimelineSource.ResolveAsync(_runner, folder, cancel);
                var sessions = await Task.Run(() => RepoProjectImport.ReadSessions(scope.Folders.Append(folder), _sources.ArchiveRoot), cancel);
                work.Add(new RepoWork(name, folder, sessions, RepoProjectImport.ReadTodo(folder)));
            }

            // Projects first, so they show at once; then the sessions to summarise.
            var now = PlanNode.Now();
            int created = 0, todo = 0, removed = 0;
            var queue = new List<(string ProjectId, string Name, SessionSummary Session)>();
            foreach (var repo in work)
            {
                var existing = RepoProjectImport.ProjectFor(_store.Projects, repo.Folder);
                var project = existing ?? _store.Create(repo.Name, folder: repo.Folder);
                if (existing is null) created++;
                _store.Change(project.Id, p =>
                {
                    if (existing is null) RepoProjectImport.Start(p, repo.Folder, repo.Sessions, now);
                    removed += RepoProjectImport.RemoveOldPullRequests(p);
                    todo += RepoProjectImport.AddTodo(p, repo.Todo, now);
                    queue.AddRange(repo.Sessions.Where(s => RepoProjectImport.NeedsSummary(p, s)).Select(s => (p.Id, repo.Name, s)));
                });
            }
            FillShowCombo();
            Rebuild(scrollToNow: true);

            var heading = $"{created} new project{(created == 1 ? "" : "s")}, {todo} to-do task{(todo == 1 ? "" : "s")}" +
                          (removed > 0 ? $", {removed} pull request items removed" : "") +
                          (missing.Count > 0 ? $"; folder missing: {string.Join(", ", missing)}" : "");
            if (queue.Count == 0)
            {
                StatusText.Text = $"Repositories: {heading}. Every session is already a task.";
                return;
            }
            var minutes = Math.Max(1, (int)Math.Ceiling(queue.Count * 6.0 / Parallel / 60));
            if (MessageBox.Show(this,
                    $"{heading}.\n\n{queue.Count} session{(queue.Count == 1 ? "" : "s")} to turn into tasks. Claude Code ({_sources.Model ?? "default model"}, on your login, no tools) " +
                    $"reads your prompts and the start of each answer, never the whole transcript. About {minutes} minute{(minutes == 1 ? "" : "s")}; " +
                    "the window stays usable and fills as it goes, and ■ Stop keeps what is done.\n\nSummarise them now?",
                    "AgentHub - Import repositories", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.OK) != MessageBoxResult.OK)
            {
                StatusText.Text = $"Repositories: {heading}. Sessions not summarised; press ⬇ Repositories again to do it.";
                return;
            }

            int done = 0, tasks = 0, failed = 0, failuresInRow = 0;
            string? lastError = null;
            using var gate = new SemaphoreSlim(Parallel);
            var running = queue.Select(async item =>
            {
                await gate.WaitAsync(cancel);
                try
                {
                    if (failuresInRow >= GiveUpAfterFailures) return;
                    var turns = await Task.Run(() => SessionTasks.ReadTurns(item.Session), cancel);
                    var summary = turns.Count == 0
                        ? new SessionTask("", false, [], Skip: true)
                        : await SessionTasks.SummariseAsync(_runner, _sources.ClaudeCommand, _sources.Model, SessionTasks.BuildRequest(item.Name, item.Session, turns), cancel);
                    failuresInRow = 0;
                    var isNew = false;
                    _store.Change(item.ProjectId, p =>
                    {
                        var had = RepoProjectImport.TaskFor(p, item.Session) is not null;
                        RepoProjectImport.Apply(p, item.Session, summary, PlanNode.Now());
                        isNew = !had && RepoProjectImport.TaskFor(p, item.Session) is not null;
                    });
                    if (isNew) tasks++;
                }
                catch (InvalidOperationException ex)
                {
                    failed++;
                    failuresInRow++;
                    lastError = ex.Message;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    lastError = ex.Message;
                }
                finally
                {
                    gate.Release();
                    done++;
                    StatusText.Text = $"Summarising sessions: {done} of {queue.Count}, {tasks} new task{(tasks == 1 ? "" : "s")}{(failed > 0 ? $", {failed} failed" : "")}…";
                    if (done % 5 == 0 || done == queue.Count) Rebuild();
                }
            }).ToList();
            try { await Task.WhenAll(running); }
            catch (OperationCanceledException) { }

            Rebuild();
            var stopped = cancel.IsCancellationRequested ? " Stopped; press ⬇ Repositories to carry on." : "";
            var gaveUp = failuresInRow >= GiveUpAfterFailures ? $" Gave up after {GiveUpAfterFailures} failures in a row: {Short(lastError ?? "", 160)}" : "";
            StatusText.Text = $"Repositories: {heading}; {tasks} task{(tasks == 1 ? "" : "s")} from {done} session{(done == 1 ? "" : "s")}" +
                              (failed > 0 ? $", {failed} could not be summarised (press again to retry)" : "") + "." + stopped + gaveUp;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Stopped.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not import:\n{ex.Message}", "AgentHub - Projects", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _import?.Dispose();
            _import = null;
            ImportReposBtn.Content = "⬇ Repositories";
            ImportReposBtn.ToolTip = ImportTip;
        }
    }

    private const string ImportTip =
        "Make a project for every registered repository and a task for every coding session in it, summarised by Claude Code from your prompts and the start of each answer. " +
        "Its TODO.md tasks come too. Nothing from GitHub. Again later adds only new sessions.";
}
