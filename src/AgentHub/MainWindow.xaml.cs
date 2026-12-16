using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AgentHub.Hosting;
using AgentHub.Models;
using AgentHub.Services;
using AgentHub.Services.History;
using AgentHub.Services.Move;
using AgentHub.Services.Usage;
using AgentHub.Services.Orchestrator;
using AgentHub.Terminal;
using Color = System.Windows.Media.Color;
using Forms = System.Windows.Forms;
using MessageBox = System.Windows.MessageBox;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AgentHub;

public sealed class ShellOption
{
    public required string DisplayName { get; init; }
    public required string Command { get; init; }
    /// <summary>True for coding agent CLIs (Claude Code, Codex, ...); false for plain shells. Drives attention detection.</summary>
    public bool IsAgent { get; init; }
    public override string ToString() => DisplayName;
}

public partial class MainWindow : Window
{
    private readonly SettingsService _settingsService = new();
    private readonly ProcessRunner _runner = new();
    private readonly GitService _git;
    private readonly AgentLauncher _agentLauncher = new();
    private readonly RepoContextService _repoContext = new();
    private readonly GitHubService _githubService;
    private readonly RepoDiscoveryService _discovery;
    private readonly UsageService _usageService;
    private readonly DispatcherTimer _usageRefreshTimer = new();
    private readonly List<ShellOption> _shellOptions = new();
    private readonly List<TerminalPaneControl> _panes = new();
    private WorkflowsWindow? _workflowsWindow;
    private static readonly SolidColorBrush[] PaneAccentBrushes =
    [
        new(Color.FromRgb(96, 165, 250)),  // Blue (Terminal 1)
        new(Color.FromRgb(192, 132, 252)), // Purple (Terminal 2)
        new(Color.FromRgb(52, 211, 153)),  // Emerald (Terminal 3)
        new(Color.FromRgb(251, 191, 36)),  // Amber (Terminal 4)
        new(Color.FromRgb(56, 189, 248)),  // Sky (Terminal 5)
        new(Color.FromRgb(244, 114, 182))  // Pink (Terminal 6)
    ];

    private List<GitHubRepository> _allGitHubRepos = new();
    private List<GitHubAccount> _gitHubAccounts = new();
    private bool _suppressAccountSelection;
    private CancellationTokenSource? _gitHubLoadCts;
    private bool _gitHubLoading;
    private AppSettings _settings = new();
    private RepositoryDefinition? _selectedRepo;
    private readonly Dictionary<string, UsageSnapshot> _lastSuccessfulUsage =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UsageSnapshot> _latestSnapshots =
        new(StringComparer.OrdinalIgnoreCase);
    private string _selectedFeedProviderId = "gemini";
    private bool _showRawAnsi;
    private DateTimeOffset? _lastUsageRefresh;
    // Every provider card from the latest refresh, before the user's hidden-card filter is applied.
    private List<UsageProviderDisplay> _usageDisplays = [];
    private bool _usageRefreshInProgress;

    public MainWindow()
    {
        InitializeComponent();
        _git = new GitService(_runner);
        _githubService = new GitHubService(_runner);
        _discovery = new RepoDiscoveryService(_git);
        _usageService = new UsageService(_runner);
        _usageRefreshTimer.Tick += async (_, _) => await RefreshUsageAsync();
        _foundFoldersTimer.Tick += async (_, _) => await RefreshFoundFoldersAsync();
        Loaded += MainWindow_Loaded;
        Controls.DarkTitleBar.Apply(this);
        Controls.WindowPlacement.KeepOnScreen(this);
        AgentCombo.SelectionChanged += (_, _) => UpdateAgentPreview();
        AppHelper.ClaudeCommand = () => ClaudeCommand;
        AppHelper.AppState = DescribeAppState;
        AppHelper.CloseRequested += () => SetHelperOpen(false);
        Mascot.Poked += () => SetHelperOpen(!Mascot.IsActive);
    }

    /// <summary>The crab in the header opens and closes the helper pane, and glows while it is open.</summary>
    private void SetHelperOpen(bool open)
    {
        Mascot.IsActive = open;
        AppHelper.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) AppHelper.FocusInput();
    }

    /// <summary>What is on screen, for the helper: the view, each pane and where settings live. Never file contents.</summary>
    private string DescribeAppState()
    {
        var view = CockpitViewGrid.Visibility == Visibility.Visible ? "⚡ Cockpit"
            : RepoViewGrid.Visibility == Visibility.Visible ? "🔧 Manage GitHub Repos → 📁 Local Repos"
            : GitHubViewGrid.Visibility == Visibility.Visible ? "🔧 Manage GitHub Repos → 🐙 GitHub Repos"
            : "unknown";
        var state = new System.Text.StringBuilder();
        state.AppendLine($"AgentHub version: {typeof(MainWindow).Assembly.GetName().Version}");
        state.AppendLine($"Current view: {view}");
        state.AppendLine($"Registered repositories: {_settings.Repositories.Count}");
        state.AppendLine($"Terminal panes: {_panes.Count}");
        foreach (var pane in _panes)
        {
            var cli = pane.ContextCli is { } c ? Services.Instructions.InstructionReview.CliName(c) : "plain shell";
            state.AppendLine($"- Pane {pane.PaneIndex}: \"{pane.SessionTitle.Text}\", {(pane.IsRunning ? "session running" : "no session yet")}, {cli}, folder {pane.ContextFolder}");
        }
        state.AppendLine($"Settings file: {_settingsService.SettingsPath}");
        return state.ToString();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Activate();
        var args = Environment.GetCommandLineArgs();
        await WaitForPreviousInstanceAsync(args);
        _settings = await _settingsService.LoadAsync();
        Backdrop.SetAnimated(_settings.AnimatedBackground);
        Mascot.SetAnimated(_settings.AnimatedBackground && _settings.CrabMascot);  // always shown: it is the helper's button
        ApplyUsagePanelVisibility();

        if (_settings.Repositories.Count == 0)
        {
            await AutoDiscoverInitialReposAsync();
        }

        PopulateShellOptions();
        _sessionHosts = _settings.SessionsOutliveAgentHub ? new SessionHostService(_settings.SessionsDirectory) : null;
        RestorePanes();
        RefreshRepoList();
        RefreshAgentList();
        ViewCockpitBtn_Click(this, new RoutedEventArgs());
        StatusText.Text = _settingsService.PendingImportApplied
            ? $"Settings from the other computer merged: {_settings.Repositories.Count} repositories. The settings before are kept beside {_settingsService.SettingsPath}."
            : _settingsService.PendingImportError is { } importError
                ? $"Settings from the other computer could not be merged ({importError}). They wait in {SettingsImport.PendingFileName} for the next start."
                : $"Settings: {_settingsService.SettingsPath}";
        StartHistoryArchive();
        StartStory();
        _ = RefreshFoundFoldersAsync();
        _foundFoldersTimer.Start();

        UsageIntervalBox.Text = _settings.UsageRefreshMinutes.ToString("0.##", CultureInfo.InvariantCulture);
        UpdateUsagePollingInterval();
        _usageRefreshTimer.Start();
        _ = RefreshUsageAsync();

        _ = RefreshAllRepoSnapshotsAsync(fetchRemotes: false);

        // "AgentHub.exe --move [<package.zip>]" opens Move to another computer, on the unpack side with that package.
        var moveArg = Array.FindIndex(args, a => string.Equals(a, "--move", StringComparison.OrdinalIgnoreCase));
        if (moveArg >= 0)
        {
            var window = ShowMove();
            if (moveArg + 1 < args.Length && File.Exists(args[moveArg + 1])) window.ShowPackage(args[moveArg + 1]);
        }
        // "AgentHub.exe --timeline <folder>" opens that folder's timeline straight away (handy from a shortcut or script).
        var timelineArg = Array.FindIndex(args, a => string.Equals(a, "--timeline", StringComparison.OrdinalIgnoreCase));
        if (timelineArg >= 0 && timelineArg + 1 < args.Length && Directory.Exists(args[timelineArg + 1])) ShowTimeline(args[timelineArg + 1]);
        // "AgentHub.exe --world" opens the 3D world straight away.
        if (args.Any(a => string.Equals(a, "--world", StringComparison.OrdinalIgnoreCase))) OpenWorld();
        // "AgentHub.exe --advanced-templates <folder>" opens that project's advanced templates the same way.
        var advancedArg = Array.FindIndex(args, a => string.Equals(a, "--advanced-templates", StringComparison.OrdinalIgnoreCase));
        if (advancedArg >= 0 && advancedArg + 1 < args.Length) ShowAdvancedTemplates(args[advancedArg + 1]);
        _ = LoadGitHubReposAsync();
    }

    private async Task AutoDiscoverInitialReposAsync()
    {
        try
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            var discovered = await _discovery.ScanFolderAsync(desktop, maxDepth: 1);
            foreach (var d in discovered)
            {
                if (!_settings.Repositories.Any(r => string.Equals(r.LocalPath, d.LocalPath, StringComparison.OrdinalIgnoreCase)))
                {
                    _settings.Repositories.Add(new RepositoryDefinition
                    {
                        Name = d.Name,
                        LocalPath = d.LocalPath,
                        RemoteUrl = d.RemoteUrl,
                        CurrentBranch = d.Snapshot?.Branch,
                        Ahead = d.Snapshot?.Ahead ?? 0,
                        Behind = d.Snapshot?.Behind ?? 0,
                        ChangedFiles = d.Snapshot?.ChangedFiles ?? 0
                    });
                }
            }
            if (_settings.Repositories.Count > 0)
            {
                await _settingsService.SaveAsync(_settings);
            }
        }
        catch { }
    }

    private void RefreshRepoList()
    {
        var selectedId = _selectedRepo?.Id;
        var repos = _settings.Repositories.OrderBy(r => r.Name).ToList();

        RepoList.ItemsSource = null;
        RepoList.ItemsSource = repos;
        if (selectedId is not null)
            RepoList.SelectedItem = repos.FirstOrDefault(r => r.Id == selectedId);

        foreach (var pane in _panes)
        {
            pane.UpdateRepositories(repos);
        }

        UpdateGitHubAddedState();
        ApplyGitHubFilter();
    }

    private void RefreshAgentList()
    {
        AgentCombo.ItemsSource = _settings.Agents.Where(a => a.Enabled).ToList();
        if (AgentCombo.Items.Count > 0) AgentCombo.SelectedIndex = 0;
        PopulateShellOptions();
    }

    private void PopulateShellOptions()
    {
        _shellOptions.Clear();
        _shellOptions.Add(new ShellOption { DisplayName = "PowerShell", Command = "powershell.exe -NoLogo" });
        _shellOptions.Add(new ShellOption { DisplayName = "Command Prompt", Command = "cmd.exe" });
        foreach (var agent in _settings.Agents.Where(a => a.Enabled))
        {
            var cmd = string.IsNullOrWhiteSpace(agent.Arguments) ? agent.Command : $"{agent.Command} {agent.Arguments}";
            _shellOptions.Add(new ShellOption { DisplayName = agent.Name, Command = cmd, IsAgent = true });
        }

        for (int i = 0; i < _panes.Count; i++)
        {
            _panes[i].UpdateShellOptions(_shellOptions);
        }
    }

    private TerminalPaneControl CreateTerminalPane()
    {
        var pane = new TerminalPaneControl();
        pane.CloseRequested += OnPaneCloseRequested;
        pane.MoveRequested += OnPaneMoveRequested;
        pane.FolderPickRequested += OnPaneFolderPickRequested;
        pane.SessionStateChanged += UpdateUsagePollingInterval;
        pane.SessionStateChanged += SaveLayout;
        pane.AttentionRequested += OnPaneAttentionRequested;
        pane.ConfigureAttention(_settings.AttentionFlashEnabled, _settings.AttentionIdleSeconds);
        pane.ConfigureContext(_settings.ClaudeContextWindowTokens);
        pane.ConfigureQuickPhrases(_settings.QuickPhrases);
        pane.ConfigureHistory(HistoryArchiveRoot);
        pane.ConfigureHost(_sessionHosts);
        pane.UpdateRepositories(_settings.Repositories);
        pane.UpdateFoundFolders(_foundFolders);
        pane.UpdateSshConnections(_settings.SshConnections);
        pane.SshManageRequested += () => ManageSsh_Click(pane, new RoutedEventArgs());
        pane.HistoryRequested += p => ShowHistory(p.HistoryFolder, p.TranscriptPath);
        pane.RepoContextRequested += p => ShowContext(p.ContextFolder, p.ContextCli);
        pane.TodoRequested += p => ShowTodo(p.ContextFolder);
        pane.TimelineRequested += p => ShowTimeline(p.HistoryFolder);
        pane.UpdateShellOptions(_shellOptions);
        pane.OrchestratorAttachRequested += (p, at) => { _ = OfferPaneOrchestratorAsync(p, at); };
        pane.OrchestratorDetachRequested += DetachPaneOrchestrator;
        pane.OrchestratorMessageSent += (p, text) => { if (_paneOrchestrators.TryGetValue(p, out var o)) _ = o.SendAsync(text); };
        pane.OrchestratorThresholdChanged += SetPaneOrchestratorThreshold;
        pane.OrchestratorRunRequested += p => { if (_paneRuns.TryGetValue(p, out var run)) _ = OpenAdvancedTemplatesAsync(run.Project, run.TemplateId); };
        // The session ended: the orchestrator goes with it, unless it ended the session itself for a handoff and is starting the next, or follows a run that is not finished.
        pane.SessionStateChanged += () => { if (!pane.IsRunning && _paneOrchestrators.TryGetValue(pane, out var o) && !o.KeepsEndedSession) DetachPaneOrchestrator(pane); };
        return pane;
    }

    // ---- Pane orchestrators: put on a running session with one click, taken off as freely ----

    private readonly Dictionary<TerminalPaneControl, PaneOrchestrator> _paneOrchestrators = [];

    /// <summary>
    /// 🧭 Orchestrate pressed: a menu of contexts (none, or a workflow's instructions) and the orchestrator is on. The setup is
    /// the menu pick; everything else the owner tells it by messaging it.
    /// </summary>
    private async Task OfferPaneOrchestratorAsync(TerminalPaneControl pane, Button at)
    {
        if (!pane.IsRunning || _paneOrchestrators.ContainsKey(pane)) return;
        var workflows = await _workflows.ListAsync();
        var menu = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var plain = new MenuItem { Header = "Orchestrator with no preset context", ToolTip = "Tell it the job and how to run it by messaging it." };
        plain.Click += (_, _) => AttachPaneOrchestrator(pane, null);
        menu.Items.Add(plain);
        if (workflows.Count > 0) menu.Items.Add(new Separator());
        foreach (var w in workflows)
        {
            var item = new MenuItem { Header = "With context: " + w.DisplayName, ToolTip = string.IsNullOrWhiteSpace(w.Description) ? null : w.Description };
            var picked = w;
            item.Click += (_, _) => AttachPaneOrchestrator(pane, picked);
            menu.Items.Add(item);
        }
        // The project's advanced templates: an orchestrator that follows one step by step. Only those that can be run.
        var project = await ResolveProjectAsync(pane.ContextFolder);
        if (!pane.IsRunning || _paneOrchestrators.ContainsKey(pane)) return; // things moved on while git was asked
        var runnable = project is null ? [] : ListAdvancedTemplates(project).Where(f => f.Template is { } t && t.Validate().Count == 0).ToList();
        menu.Items.Add(new Separator());
        foreach (var file in runnable)
        {
            var template = file.Template!;
            var item = new MenuItem
            {
                Header = $"🗺 Follow: {template.Name} ({AdvancedTemplateTree.Summary(template)})",
                ToolTip = "An orchestrator that follows this advanced template step by step, ticking each step off. Its tree opens beside the Cockpit; nothing happens until you press ▶ Go there." +
                          (string.IsNullOrWhiteSpace(template.Description) ? "" : "\n\n" + template.Description),
            };
            item.Click += (_, _) => AttachPaneOrchestrator(pane, null, template, project);
            menu.Items.Add(item);
        }
        // The project's paused runs, the five latest: each opens to resume it on this session or delete it.
        var paused = project is null ? [] : SavedRuns().Where(r => !r.IsFinished && SameFolder(r.Project, project)).ToList();
        foreach (var saved in paused.Take(5))
        {
            var item = new MenuItem
            {
                Header = $"▶ Resume run: {saved.TemplateName} · {saved.Progress}",
                ToolTip = $"Paused run, last moved {saved.UpdatedAt.LocalDateTime:d MMM HH:mm}: resume it on this session or delete it." +
                          (string.IsNullOrWhiteSpace(saved.Reason) ? "" : "\n\n" + saved.Reason),
            };
            var resume = new MenuItem { Header = "▶ Resume on this session", ToolTip = "Carry this run on here from where it stood." };
            resume.Click += (_, _) => ResumeRun(saved, pane);
            var delete = new MenuItem { Header = "🗑 Delete run…", ToolTip = "Forget this run, after asking. The project, its template and its sessions are not touched." };
            delete.Click += (_, _) => DeleteSavedRun(saved);
            item.Items.Add(resume);
            item.Items.Add(delete);
            menu.Items.Add(item);
        }
        if (paused.Count > 0)
        {
            var all = new MenuItem
            {
                Header = paused.Count > 5 ? $"⏯ All runs… ({paused.Count - 5} more paused here)" : "⏯ All runs…",
                ToolTip = "Every run kept on this computer, to resume or delete.",
            };
            all.Click += (_, _) => OpenRuns_Click(all, new RoutedEventArgs());
            menu.Items.Add(all);
            var deleteAll = new MenuItem
            {
                Header = $"🗑 Delete all paused runs here ({paused.Count})…",
                ToolTip = "Forget every paused run of this project, after asking once. Runs followed on a pane and finished runs stay; the project, its templates and its sessions are not touched.",
            };
            deleteAll.Click += (_, _) => DeleteSavedRuns(paused);
            menu.Items.Add(deleteAll);
        }
        var advanced = new MenuItem
        {
            Header = "🗺 Advanced templates of this project…",
            ToolTip = "The sequences of stages and steps kept in this project's orchestration folder, each shown as a tree.",
        };
        advanced.Click += (_, _) => ShowAdvancedTemplates(pane.ContextFolder);
        menu.Items.Add(advanced);
        menu.IsOpen = true;
    }

    private readonly Dictionary<string, AdvancedTemplatesWindow> _advancedTemplateWindows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A pane whose orchestrator follows an advanced template: the project and the template's id, to find its tree again, and the run's record on disk.</summary>
    private sealed record PaneRun(string Project, string TemplateId, RunRecorder Recorder);

    private readonly Dictionary<TerminalPaneControl, PaneRun> _paneRuns = [];

    // ---- Runs kept on disk: every run is recorded as it goes, and a paused one is picked up again from ⏯ Runs or 🧭 Orchestrate ----

    private readonly RunStore _runStore = new();
    /// <summary>Where every run's stops and summary go (Learning/ in the AgentHub clone).</summary>
    private readonly Services.Learning.LearningStore _learning = new();
    private RunsWindow? _runsWindow;

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The runs on disk that no pane is following: paused, whatever their record says, or finished.</summary>
    private IReadOnlyList<RunRecord> SavedRuns()
    {
        var live = _paneRuns.Values.Select(r => r.Recorder.Record.Id).ToHashSet();
        try { return _runStore.List().Where(r => !live.Contains(r.Id)).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Runs: could not read " + _runStore.Root + ": " + ex.Message;
            return [];
        }
    }

    private void OpenRuns_Click(object sender, RoutedEventArgs e)
    {
        if (_runsWindow is null)
        {
            _runsWindow = new RunsWindow(_runStore.Root)
            {
                Owner = this,
                Rows = () => [.. _paneRuns.Select(r => new RunsWindow.Row(r.Value.Recorder.Record, $"Terminal {r.Key.PaneIndex}")).OrderBy(r => r.LivePane),
                              .. SavedRuns().Select(r => new RunsWindow.Row(r, null))],
                ResumeTargets = ResumeTargets,
                OpenTree = record => _ = OpenAdvancedTemplatesAsync(record.Project, record.TemplateId),
                Delete = record => _runStore.Delete(record.Id),
            };
            _runsWindow.Closed += (_, _) => _runsWindow = null;
            _runsWindow.Show();
        }
        if (_runsWindow.WindowState == WindowState.Minimized) _runsWindow.WindowState = WindowState.Normal;
        _runsWindow.Activate();
    }

    /// <summary>🗑 Delete run… in the 🧭 Orchestrate menu: the same question as ⏯ Runs asks, then only the run's record goes.</summary>
    private void DeleteSavedRun(RunRecord record)
    {
        if (!RunsWindow.ConfirmDelete(this, record)) return;
        try
        {
            _runStore.Delete(record.Id);
            StatusText.Text = $"Runs: deleted the run of {record.TemplateName}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = "Runs: could not delete the run: " + ex.Message; }
        _runsWindow?.Refresh();
    }

    /// <summary>🗑 Delete all paused runs here: one question, then every one of them that no pane has picked up since the menu opened.</summary>
    private void DeleteSavedRuns(IReadOnlyList<RunRecord> records)
    {
        var text = $"Delete all {records.Count} paused runs of this project?\n\n" + string.Join("\n", records.Select(r => $"• {r.TemplateName} ({r.Progress})")) +
                   "\n\nOnly the runs' records go: the project, its templates and its sessions are not touched. This cannot be undone.";
        if (MessageBox.Show(this, text, "Delete paused runs", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var live = _paneRuns.Values.Select(r => r.Recorder.Record.Id).ToHashSet();
        var deleted = 0;
        foreach (var record in records.Where(r => !live.Contains(r.Id)))
        {
            try { _runStore.Delete(record.Id); deleted++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = "Runs: could not delete " + record.TemplateName + ": " + ex.Message; }
        }
        if (deleted == records.Count) StatusText.Text = $"Runs: deleted {deleted} paused runs.";
        _runsWindow?.Refresh();
    }

    /// <summary>
    /// Where a paused run can be picked up: the running sessions in its project that have no orchestrator yet. A run is
    /// never put on a session by itself: the owner picks one.
    /// </summary>
    private IReadOnlyList<RunsWindow.Target> ResumeTargets(RunRecord record) =>
        _panes.Where(p => p.IsRunning && !_paneOrchestrators.ContainsKey(p) && IsInside(p.ContextFolder, record.Project))
              .Select(p => new RunsWindow.Target($"On Terminal {p.PaneIndex} · {p.ContextFolder}", () => ResumeRun(record, p)))
              .ToList();

    private static bool IsInside(string? folder, string project)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Puts a paused run on a running session: an orchestrator that has the run where it stood, and Go.</summary>
    private void ResumeRun(RunRecord record, TerminalPaneControl pane)
    {
        if (_paneRuns.Values.Any(r => r.Recorder.Record.Id == record.Id))
        {
            StatusText.Text = $"Runs: {record.TemplateName} is already being followed on a pane.";
            return;
        }
        AdvancedTemplate template;
        try { template = record.ReadTemplate(); }
        catch (FormatException ex)
        {
            StatusText.Text = "Runs: this run's saved template cannot be read: " + ex.Message;
            return;
        }
        if (!AttachPaneOrchestrator(pane, null, template, record.Project, record)) return;
        _ = _paneOrchestrators[pane].GoAsync();
    }

    /// <summary>
    /// The project a folder belongs to: the checkout it is in (its own worktree, since templates are files of the branch),
    /// or the folder itself outside a repository. Null when there is no such folder.
    /// </summary>
    private async Task<string?> ResolveProjectAsync(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
        try
        {
            var top = await _runner.RunAsync("git", ["rev-parse", "--show-toplevel"], folder);
            if (top.ExitCode == 0 && top.StdOut.Trim() is { Length: > 0 } path && Directory.Exists(path)) return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException) { /* no git: the folder itself */ }
        return Path.GetFullPath(folder);
    }

    private static IReadOnlyList<AdvancedTemplateFile> ListAdvancedTemplates(string project)
    {
        try { return new AdvancedTemplateStore(project).List(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private void ShowAdvancedTemplates(string? folder) => _ = OpenAdvancedTemplatesAsync(folder, null);

    /// <summary>
    /// 🗺 Advanced templates: one window per project, reused; not modal, so it sits beside the Cockpit. Every run of one of
    /// the project's templates on a pane is shown live in it.
    /// </summary>
    private async Task OpenAdvancedTemplatesAsync(string? folder, string? selectId)
    {
        if (await ResolveProjectAsync(folder) is not { } project)
        {
            StatusText.Text = "Advanced templates: this pane has no folder.";
            return;
        }
        if (!_advancedTemplateWindows.TryGetValue(project, out var window))
        {
            window = new AdvancedTemplatesWindow(project) { Owner = this, HelperCommand = ClaudeCommand, CrabAnimated = _settings.AnimatedBackground && _settings.CrabMascot, OpenInstructions = ShowTemplateHelperInstructions };
            window.Closed += (_, _) => _advancedTemplateWindows.Remove(project);
            _advancedTemplateWindows[project] = window;
            window.Show();
        }
        foreach (var (pane, run) in _paneRuns)
            if (string.Equals(run.Project, project, StringComparison.OrdinalIgnoreCase) && _paneOrchestrators.TryGetValue(pane, out var orchestrator))
                window.BindRun(run.TemplateId, orchestrator, $"Terminal {pane.PaneIndex}");
        if (selectId is not null) window.Select(selectId);
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <param name="advanced">An advanced template of <paramref name="project"/> for the orchestrator to follow; its tree opens with the run waiting for Go.</param>
    /// <param name="resume">A paused run of <paramref name="advanced"/> to pick up where it stood; its record carries on.</param>
    /// <returns>True when the orchestrator is on the pane.</returns>
    private bool AttachPaneOrchestrator(TerminalPaneControl pane, OrchestratorWorkflow? workflow, AdvancedTemplate? advanced = null, string? project = null, RunRecord? resume = null)
    {
        if (!pane.IsRunning || _paneOrchestrators.ContainsKey(pane)) return false;
        PaneOrchestrator orchestrator;
        try
        {
            orchestrator = PaneOrchestrator.ForPane(new PaneBuildWorker(pane), _runner, PaneOrchestrator.DefaultCommand, "sonnet",
                pane.ContextFolder, $"Terminal {pane.PaneIndex}", workflow, assumedWindowTokens: _settings.ClaudeContextWindowTokens, advanced: advanced,
                resume: resume?.Resume());
        }
        catch (InvalidOperationException ex) // the template stopped being sound between the menu and the click
        {
            StatusText.Text = "Orchestrate: " + ex.Message;
            return false;
        }
        // No workflow limit: the limit last set in a box (settings), so a chosen value carries over to the next orchestrator.
        if (workflow?.ContextThreshold is null && _settings.PaneOrchestratorContextThreshold > 0)
            orchestrator.ContextThreshold = _settings.PaneOrchestratorContextThreshold;
        orchestrator.Changed += RefreshOrchestratorBoxes;
        _paneOrchestrators[pane] = orchestrator;
        RefreshOrchestratorBoxes();
        if (advanced is not null && project is not null)
        {
            // On disk from now on, so the run outlives its orchestrator and AgentHub.
            var now = DateTimeOffset.Now;
            var record = resume ?? new RunRecord
            {
                Id = _runStore.NewId(advanced.Name, now), Project = project, TemplateId = advanced.Id, TemplateName = advanced.Name,
                Template = advanced.Serialize(), StartedAt = now,
            };
            record.Pane = $"Terminal {pane.PaneIndex}";
            var recorder = new RunRecorder(_runStore, orchestrator, record, _learning);
            if (recorder.Error is { } error) StatusText.Text = "Runs: this run could not be saved: " + error;
            _paneRuns[pane] = new PaneRun(project, advanced.Id, recorder);
            _ = OpenAdvancedTemplatesAsync(project, advanced.Id);
            _runsWindow?.Refresh();
        }
        return true;
    }

    /// <summary>The handoff limit typed into a pane's box: applied to that orchestrator at once, and kept as the default for the next one.</summary>
    private void SetPaneOrchestratorThreshold(TerminalPaneControl pane, double fraction)
    {
        if (!_paneOrchestrators.TryGetValue(pane, out var orchestrator)) return;
        orchestrator.ContextThreshold = fraction;
        _settings.PaneOrchestratorContextThreshold = orchestrator.ContextThreshold;
        _ = _settingsService.SaveAsync(_settings);
        RefreshOrchestratorBoxes();
    }

    private void DetachPaneOrchestrator(TerminalPaneControl pane)
    {
        if (!_paneOrchestrators.Remove(pane, out var orchestrator)) return;
        if (_paneRuns.Remove(pane, out var run))
        {
            run.Recorder.Dispose(); // the run stays on disk, paused, to resume from ⏯ Runs
            if (_advancedTemplateWindows.TryGetValue(run.Project, out var tree)) tree.UnbindRun(orchestrator);
        }
        orchestrator.Changed -= RefreshOrchestratorBoxes;
        orchestrator.Dispose();
        RefreshOrchestratorBoxes();
        _runsWindow?.Refresh();
    }

    /// <summary>
    /// Each pane with an orchestrator attached gets its box, and only those panes: the owner's own terminals never show one.
    /// Orchestrator events come from any thread.
    /// </summary>
    private void RefreshOrchestratorBoxes()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(RefreshOrchestratorBoxes);
            return;
        }
        foreach (var pane in _panes)
        {
            var next = _paneOrchestrators.TryGetValue(pane, out var attached) ? OrchestratorBoxView.For(attached) : null;
            if (next != pane.OrchestratorView) pane.ShowOrchestrator(next);
        }
        NoteOrchestratorsForWorld();
        NoteOrchestratorsForStory();
    }

    /// <summary>The orchestration templates every 🧭 Orchestrate menu offers.</summary>
    private readonly WorkflowCatalogue _workflows = new();

    private void OpenWorkflows_Click(object sender, RoutedEventArgs e) => ShowWorkflows();

    /// <summary>📚 Templates: the orchestration templates (workflows) the 🧭 Orchestrate menu offers, to read, copy and edit.</summary>
    private void ShowWorkflows()
    {
        if (_workflowsWindow is not null)
        {
            _workflowsWindow.WindowState = WindowState.Normal;
            _workflowsWindow.Activate();
            return;
        }
        var window = new WorkflowsWindow(_workflows, null) { Owner = this };
        _workflowsWindow = window;
        window.Closed += (_, _) => _workflowsWindow = null;
        window.Show();
    }

    private void OpenContext_Click(object sender, RoutedEventArgs e) => ShowContext(null, null);

    private ContextWindow? _globalContextWindow;
    private ContextWindow? _repoContextWindow;
    private ContextWindow? _helperContextWindow;

    /// <summary>The Template helper's own CLAUDE.md in a Context window of its own, reused: same editor and helper as every instruction file.</summary>
    private void ShowTemplateHelperInstructions()
    {
        var window = _helperContextWindow;
        if (window is null)
        {
            window = new ContextWindow { Owner = this };
            window.ShowSingle("Template helper instructions", "The crab in Advanced templates reads this on every request. Saved edits apply to its next one.",
                Services.Orchestrator.TemplateHelper.InstructionsEntry, "Template helper");
            window.Closed += (_, _) => _helperContextWindow = null;
            _helperContextWindow = window;
        }
        window.ReviewCommand = ClaudeCommand;
        window.CrabAnimated = _settings.AnimatedBackground && _settings.CrabMascot;
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    // One window for the user-wide files and one for a folder's files, each reused. Not modal, so they sit beside the Cockpit.
    private void ShowContext(string? folder, Services.Instructions.InstructionCli? cli)
    {
        var existing = folder is null ? _globalContextWindow : _repoContextWindow;
        var window = existing ?? new ContextWindow { Owner = this };
        window.ReviewCommand = ClaudeCommand;
        window.CrabAnimated = _settings.AnimatedBackground && _settings.CrabMascot;
        if (folder is null)
        {
            // Reopening the global window keeps whichever file is being edited.
            if (existing is null) window.ShowGlobal(cli);
        }
        else if (existing is null || !string.Equals(existing.Folder, folder, StringComparison.OrdinalIgnoreCase))
        {
            if (!window.ShowRepo(folder, cli)) { window.Activate(); return; }
        }

        if (existing is null)
        {
            if (folder is null)
            {
                _globalContextWindow = window;
                window.Closed += (_, _) => _globalContextWindow = null;
            }
            else
            {
                _repoContextWindow = window;
                window.Closed += (_, _) => _repoContextWindow = null;
            }
            window.Show();
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private ProjectsWindow? _projectsWindow;

    // One Projects window, reused; not modal, so it sits beside the Cockpit.
    private void OpenProjects_Click(object sender, RoutedEventArgs e)
    {
        if (_projectsWindow is null)
        {
            var sources = new ProjectSources(
                () => _settings.Repositories.Select(r => (r.Name, r.LocalPath)).ToList(),
                ClaudeCommand,
                string.IsNullOrWhiteSpace(_settings.StoryModel) ? null : _settings.StoryModel,
                _settings.HistoryArchiveEnabled ? (string.IsNullOrWhiteSpace(_settings.HistoryArchiveDirectory) ? Services.History.HistoryArchiver.DefaultRoot : _settings.HistoryArchiveDirectory) : null);
            _projectsWindow = new ProjectsWindow(sources: sources) { Owner = this };
            _projectsWindow.Closed += (_, _) => _projectsWindow = null;
            _projectsWindow.Show();
        }
        if (_projectsWindow.WindowState == WindowState.Minimized) _projectsWindow.WindowState = WindowState.Normal;
        _projectsWindow.Activate();
    }

    private readonly Dictionary<string, TodoWindow> _todoWindows = new(StringComparer.OrdinalIgnoreCase);

    private void OpenTodo_Click(object sender, RoutedEventArgs e) => ShowTodo(TodoWindow.HomeFolder);

    // One to-do list window per folder, reused; not modal, so it sits beside the Cockpit.
    private void ShowTodo(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(folder);
        if (!_todoWindows.TryGetValue(folder, out var window))
        {
            window = new TodoWindow { Owner = this };
            if (!window.ShowFolder(folder)) return;
            window.Closed += (_, _) => _todoWindows.Remove(folder);
            _todoWindows[folder] = window;
            window.Show();
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>The configured Claude Code command (a full path, say), used for reviews without its interactive arguments; <c>claude</c> when none.</summary>
    private string ClaudeCommand
    {
        get
        {
            var claude = _settings.Agents.FirstOrDefault(a => a.Enabled && Services.Instructions.InstructionFiles.DetectCli(a.Command) == Services.Instructions.InstructionCli.ClaudeCode);
            return string.IsNullOrWhiteSpace(claude?.Command) ? "claude" : claude.Command;
        }
    }

    private readonly Dictionary<string, TimelineWindow> _timelineWindows = new(StringComparer.OrdinalIgnoreCase);

    // One timeline per repository (its main worktree names it), reused; not modal, so it sits beside the Cockpit.
    private async void ShowTimeline(string folder)
    {
        Services.Timeline.TimelineScope scope;
        try { scope = await Services.Timeline.TimelineSource.ResolveAsync(_runner, folder); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            StatusText.Text = "Timeline: could not read " + folder + ": " + ex.Message;
            return;
        }

        if (!_timelineWindows.TryGetValue(scope.Root, out var window))
        {
            window = new TimelineWindow(_runner, scope, HistoryArchiveRoot) { Owner = this };
            window.HistoryRequested += (sessionFolder, transcript) => ShowHistory(sessionFolder, transcript);
            window.WorldRequested += OpenWorld;
            // The review's rules for the user-wide CLAUDE.md go to the global Context editor as tickable changes.
            window.SuggestionsRequested += suggestion =>
            {
                ShowContext(null, Services.Instructions.InstructionCli.ClaudeCode);
                _globalContextWindow?.ShowSuggestions(suggestion);
            };
            window.Closed += (_, _) => _timelineWindows.Remove(scope.Root);
            _timelineWindows[scope.Root] = window;
            window.Show();
        }
        window.ReviewCommand = ClaudeCommand;
        window.CrabAnimated = _settings.AnimatedBackground && _settings.CrabMascot;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private HistoryWindow? _historyWindow;
    private HistoryArchiveService? _historyArchive;

    // Folders with past sessions on this computer, for every pane's launcher and the History window. Read at start and
    // every few minutes; transcripts already summarised are not re-read unless they changed.
    private IReadOnlyList<SessionFolder> _foundFolders = [];
    private readonly DispatcherTimer _foundFoldersTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private bool _foundFoldersRefreshing;

    private async Task RefreshFoundFoldersAsync()
    {
        if (_foundFoldersRefreshing) return;
        _foundFoldersRefreshing = true;
        try
        {
            var archiveRoot = HistoryArchiveRoot;
            var home = TerminalPaneControl.BaseDirectory;
            _foundFolders = await Task.Run(() => SessionFolderDiscovery.Discover(archiveRoot: archiveRoot)
                .Where(f => !SessionFolderDiscovery.IsTemporary(f.Path) && !SessionFolderDiscovery.IsAgentHubOwn(f.Path) &&
                            !string.Equals(f.Path.TrimEnd('\\'), home.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                .ToList());
            foreach (var pane in _panes) pane.UpdateFoundFolders(_foundFolders);
            _historyWindow?.UpdateFoundFolders(_foundFolders);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Transcripts unreadable this time; the next tick tries again.
        }
        finally
        {
            _foundFoldersRefreshing = false;
        }
    }

    // ➕ Add to repositories in the History window, for a found folder that is a Git repository.
    private async void RegisterFoundFolder(string folder)
    {
        try
        {
            if (!await _git.IsRepositoryAsync(folder))
            {
                MessageBox.Show(this, $"{folder}\nis not a Git repository.", "AgentHub", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            await EnsureRepositoryAsync(folder);
        }
        finally
        {
            // Moves the folder up to the repositories, or puts the button back if it could not be added.
            _historyWindow?.UpdateRepositories(_settings.Repositories);
        }
    }

    private string? HistoryArchiveRoot => _settings.HistoryArchiveEnabled && !string.IsNullOrWhiteSpace(_settings.HistoryArchiveDirectory)
        ? _settings.HistoryArchiveDirectory
        : null;

    // Copies every transcript into AgentHub's archive now and each minute, so history outlives the CLIs' cleanup.
    private void StartHistoryArchive()
    {
        if (HistoryArchiveRoot is not { } root) return;
        _historyArchive = new HistoryArchiveService(root);
        var first = true;
        _historyArchive.Synced += result =>
        {
            if (result.Failed > 0 && first)
                StatusText.Text = $"History archive: {result.Failed} file(s) could not be copied to {root}; retrying every minute.";
            else if (first && result.Copied + result.Appended > 0)
                StatusText.Text = $"History archive up to date in {root} ({result.Copied + result.Appended} file(s) saved).";
            first = false;
        };
        _historyArchive.Start();
    }

    private void OpenHistory_Click(object sender, RoutedEventArgs e) => ShowHistory(null, null);

    // One history window, reused; it is not modal so it can sit beside the Cockpit while sessions run.
    private void ShowHistory(string? folder, string? transcriptPath)
    {
        if (_historyWindow is null)
        {
            _historyWindow = new HistoryWindow(_settings.Repositories, HistoryArchiveRoot) { Owner = this };
            _historyWindow.UpdateFoundFolders(_foundFolders);
            _historyWindow.RegisterRequested += RegisterFoundFolder;
            _historyWindow.Closed += (_, _) => _historyWindow = null;
            _historyWindow.Show();
            _ = RefreshFoundFoldersAsync();
        }
        else
        {
            _historyWindow.UpdateRepositories(_settings.Repositories);
            if (_historyWindow.WindowState == WindowState.Minimized) _historyWindow.WindowState = WindowState.Normal;
            _historyWindow.Activate();
        }
        if (folder is not null) _historyWindow.Navigate(folder, transcriptPath);
    }

    private SessionHostService? _sessionHosts;
    private const int MaxPanes = 6;

    /// <summary>
    /// Brings the Cockpit back as it was: one pane per saved layout entry, reattached to its session when that session's
    /// host still runs, else its launcher on the same folder and CLI. Live sessions the layout does not mention (the
    /// layout was lost, or another copy of AgentHub started them) get a pane too, so none is left running unseen.
    /// With nothing saved, one empty pane.
    /// </summary>
    private void RestorePanes()
    {
        foreach (var p in _panes) p.Dispose();
        _panes.Clear();

        var live = new Dictionary<string, SessionRecord>(StringComparer.OrdinalIgnoreCase);
        if (_sessionHosts is not null)
        {
            try
            {
                foreach (var record in _sessionHosts.ListLive()) live[record.Id] = record;
                _sessionHosts.PruneEnded();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText.Text = "Could not read the session host folder: " + ex.Message;
            }
        }

        var reattached = 0;
        var ended = 0;
        foreach (var entry in _settings.PaneLayout.Take(MaxPanes))
        {
            var pane = CreateTerminalPane();
            _panes.Add(pane);
            if (entry.SessionId is { } id && _sessionHosts is not null)
            {
                if (live.Remove(id, out var record))
                {
                    pane.AttachSession(record);
                    reattached++;
                    continue;
                }
                // The session ended while AgentHub was away: the pane shows how, with its last screen, and offers a resume.
                var gone = _sessionHosts.Store.Load(id);
                if (gone is not null)
                {
                    pane.AttachSession(gone);
                    ended++;
                    continue;
                }
            }
            pane.RestoreLayout(entry);
        }

        foreach (var record in live.Values.OrderBy(r => r.StartedAt))
        {
            if (_panes.Count >= MaxPanes) break;
            var pane = CreateTerminalPane();
            _panes.Add(pane);
            pane.AttachSession(record);
            reattached++;
        }

        if (_panes.Count == 0) _panes.Add(CreateTerminalPane());
        RebuildTerminalLayout();
        UpdateUsagePollingInterval();

        if (reattached > 0 || ended > 0)
        {
            StatusText.Text = (reattached, ended) switch
            {
                (> 0, 0) => $"Reattached {reattached} session(s) that kept running while AgentHub was closed.",
                (0, > 0) => $"{ended} session(s) ended while AgentHub was closed.",
                _ => $"Reattached {reattached} session(s); {ended} ended while AgentHub was closed."
            };
        }
    }

    /// <summary>Remembers the panes (order, folder, CLI, running session) so the next start brings them back.</summary>
    private void SaveLayout()
    {
        _settings.PaneLayout = _panes.Select(p => p.LayoutEntry()).ToList();
        _ = _settingsService.SaveAsync(_settings);
    }

    private void RebuildTerminalLayout()
    {
        TerminalsContainerGrid.Children.Clear();
        TerminalsContainerGrid.ColumnDefinitions.Clear();

        if (_panes.Count == 0) return;

        for (int i = 0; i < _panes.Count; i++)
        {
            var pane = _panes[i];
            var accent = PaneAccentBrushes[i % PaneAccentBrushes.Length];
            pane.SetIndex(i + 1, accent);

            TerminalsContainerGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star),
                MinWidth = 200
            });

            Grid.SetColumn(pane, TerminalsContainerGrid.ColumnDefinitions.Count - 1);
            TerminalsContainerGrid.Children.Add(pane);

            if (i < _panes.Count - 1)
            {
                TerminalsContainerGrid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(10, GridUnitType.Pixel)
                });

                // Transparent (not null) so the animated backdrop shows between panes while the
                // splitter stays hit-testable for dragging.
                var splitter = new GridSplitter
                {
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
                    Background = System.Windows.Media.Brushes.Transparent,
                    Cursor = System.Windows.Input.Cursors.SizeWE
                };

                Grid.SetColumn(splitter, TerminalsContainerGrid.ColumnDefinitions.Count - 1);
                TerminalsContainerGrid.Children.Add(splitter);
            }
        }
    }

    private void AddTerminal_Click(object sender, RoutedEventArgs e)
    {
        if (_panes.Count >= 6)
        {
            MessageBox.Show("Maximum of 6 side-by-side terminal sessions supported.", "AgentHub", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var newPane = CreateTerminalPane();
        _panes.Add(newPane);
        RebuildTerminalLayout();
        UpdateUsagePollingInterval();
        SaveLayout();
        StatusText.Text = $"Added Terminal {_panes.Count}.";
    }

    /// <summary>Cockpit toolbar: end every running session, hosted ones included. Asks first; nothing else ends sessions in bulk.</summary>
    private void StopAllSessions_Click(object sender, RoutedEventArgs e)
    {
        var running = _panes.Where(p => p.IsRunning).ToList();
        if (running.Count == 0)
        {
            StatusText.Text = "No session is running.";
            return;
        }

        var answer = MessageBox.Show(this,
            $"End {running.Count} running session(s)? Anything the CLIs are doing stops now. Closing AgentHub instead leaves them running for the next start.",
            "Stop all sessions", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        foreach (var pane in running) pane.TerminalControl.StopSession();
        StatusText.Text = $"Stopped {running.Count} session(s).";
    }

    private const string PlainPowerShellCommand = "powershell.exe -NoLogo";

    /// <summary>
    /// Shows the Windows folder picker, starting at <paramref name="startFolder"/> or else the last folder
    /// the user chose (or the Desktop). Returns null when cancelled. Remembers the choice in settings for next time.
    /// </summary>
    private async Task<string?> PickWorkingFolderAsync(string description, string? startFolder = null)
    {
        var start = startFolder
            ?? (!string.IsNullOrWhiteSpace(_settings.LastTerminalFolder) && Directory.Exists(_settings.LastTerminalFolder)
                ? _settings.LastTerminalFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.Desktop));

        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = description,
            UseDescriptionForTitle = true,
            SelectedPath = start,
            ShowNewFolderButton = true
        };
        if (dialog.ShowDialog(new Win32Owner(this)) != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
            return null;

        var folder = dialog.SelectedPath;
        if (!Directory.Exists(folder))
        {
            MessageBox.Show(this, $"The folder no longer exists:\n{folder}", "AgentHub", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        if (!string.Equals(_settings.LastTerminalFolder, folder, StringComparison.OrdinalIgnoreCase))
        {
            _settings.LastTerminalFolder = folder;
            try { await _settingsService.SaveAsync(_settings); } catch { /* remembering the folder is best-effort */ }
        }

        return folder;
    }

    private static string FolderDisplayName(string folder)
    {
        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(name) ? folder : name;
    }

    /// <summary>
    /// Cockpit toolbar: browse for any folder and open a plain PowerShell there. Uses a new pane when
    /// there is room, otherwise the first idle pane, so a running agent session is never replaced silently.
    /// </summary>
    private async void OpenPowerShellInFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = await PickWorkingFolderAsync("Choose the folder to open PowerShell in");
        if (folder is null) return;

        TerminalPaneControl? target;
        if (_panes.Count < 6)
        {
            target = CreateTerminalPane();
            _panes.Add(target);
            RebuildTerminalLayout();
            UpdateUsagePollingInterval();
        }
        else
        {
            target = _panes.FirstOrDefault(p => !p.IsRunning);
            if (target is null)
            {
                MessageBox.Show(this,
                    "All 6 terminal panes are busy. Close or finish a session first, or use the 📂 button on a pane to choose a folder and relaunch it there.",
                    "AgentHub", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }

        var name = FolderDisplayName(folder);
        target.StartSession(PlainPowerShellCommand, folder, $"Terminal {target.PaneIndex} · PowerShell", name);
        StatusText.Text = $"Opened PowerShell in {folder} (Terminal {target.PaneIndex}).";
    }

    /// <summary>Header 🔐 SSH button (and a pane's SSH button with nothing saved): add or remove saved SSH connections.</summary>
    private async void ManageSsh_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SshConnectionsWindow(_settings.SshConnections) { Owner = this };
        dialog.ShowDialog();
        if (!dialog.Changed) return;

        foreach (var pane in _panes)
            pane.UpdateSshConnections(_settings.SshConnections);

        try
        {
            await _settingsService.SaveAsync(_settings);
            StatusText.Text = $"{_settings.SshConnections.Count} SSH connection(s) saved.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not save SSH connections: " + ex.Message;
        }
    }

    /// <summary>
    /// Launcher "Browse for another folder": pick a folder, starting from the pane's current location, and choose it
    /// as that pane's location. Nothing launches until the user picks a CLI and session, so no running session is touched.
    /// </summary>
    private async void OnPaneFolderPickRequested(TerminalPaneControl pane)
    {
        var start = Directory.Exists(pane.SelectedFolder) ? pane.SelectedFolder : TerminalPaneControl.BaseDirectory;
        var folder = await PickWorkingFolderAsync("Choose the folder to launch in", start);
        if (folder is null) return;

        pane.SetCustomFolder(folder);
        StatusText.Text = $"Terminal {pane.PaneIndex} will launch in {folder}. Pick the CLI and session to start.";
    }

    private void OnPaneCloseRequested(TerminalPaneControl pane)
    {
        if (_panes.Count <= 1)
        {
            MessageBox.Show("At least one terminal session must remain open in the Cockpit.", "AgentHub", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Closing a pane is the one place a session ends without a Stop button: say so, since the session would
        // otherwise have outlived AgentHub.
        if (pane.IsRunning)
        {
            var name = string.IsNullOrEmpty(pane.TerminalControl.SessionName) ? pane.TerminalControl.WorkingDirectory : pane.TerminalControl.SessionName;
            var answer = MessageBox.Show(this,
                $"This terminal has a running session in {name}. Closing the terminal ends it. Close it?",
                "Close terminal", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
        }

        pane.Dispose();
        _panes.Remove(pane);
        RebuildTerminalLayout();
        UpdateUsagePollingInterval();
        SaveLayout();
        StatusText.Text = $"Terminal closed. {_panes.Count} session(s) active.";
    }

    private void OnPaneMoveRequested(TerminalPaneControl pane, int offset)
    {
        var currentIndex = _panes.IndexOf(pane);
        var targetIndex = currentIndex + offset;
        if (currentIndex < 0 || targetIndex < 0 || targetIndex >= _panes.Count) return;

        (_panes[currentIndex], _panes[targetIndex]) = (_panes[targetIndex], _panes[currentIndex]);
        RebuildTerminalLayout();
        SaveLayout();
        StatusText.Text = $"Moved terminal to position {targetIndex + 1}.";
    }

    private async void RepoList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedRepo = RepoList.SelectedItem as RepositoryDefinition;
        if (_selectedRepo is null)
        {
            RepoDetail.Visibility = Visibility.Collapsed;
            return;
        }

        RepoDetail.Visibility = Visibility.Visible;
        RepoNameText.Text = _selectedRepo.Name;
        RepoPathText.Text = _selectedRepo.LocalPath;
        await RefreshGitAsync();
    }

    private async void ScanFolder_Click(object sender, RoutedEventArgs e)
    {
        var start = !string.IsNullOrWhiteSpace(_settings.LastScanFolder) && Directory.Exists(_settings.LastScanFolder)
            ? _settings.LastScanFolder
            : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Choose the folder to scan for Git repositories (its sub-folders are searched two levels deep)",
            UseDescriptionForTitle = true,
            SelectedPath = start,
            ShowNewFolderButton = false
        };
        // Owned by the main window so the picker always opens in front of it.
        if (dialog.ShowDialog(new Win32Owner(this)) != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath)) return;

        if (!string.Equals(_settings.LastScanFolder, dialog.SelectedPath, StringComparison.OrdinalIgnoreCase))
        {
            _settings.LastScanFolder = dialog.SelectedPath;
            await _settingsService.SaveAsync(_settings);
        }

        StatusText.Text = $"Scanning {dialog.SelectedPath} for Git repositories…";
        var discovered = await _discovery.ScanFolderAsync(dialog.SelectedPath, maxDepth: 2);

        int addedCount = 0;
        foreach (var d in discovered)
        {
            if (!_settings.Repositories.Any(r => string.Equals(r.LocalPath, d.LocalPath, StringComparison.OrdinalIgnoreCase)))
            {
                _settings.Repositories.Add(new RepositoryDefinition
                {
                    Name = d.Name,
                    LocalPath = d.LocalPath,
                    RemoteUrl = d.RemoteUrl,
                    CurrentBranch = d.Snapshot?.Branch,
                    Ahead = d.Snapshot?.Ahead ?? 0,
                    Behind = d.Snapshot?.Behind ?? 0,
                    ChangedFiles = d.Snapshot?.ChangedFiles ?? 0
                });
                addedCount++;
            }
        }

        if (addedCount > 0)
        {
            await _settingsService.SaveAsync(_settings);
            RefreshRepoList();
            await RefreshAllRepoSnapshotsAsync();
            MessageBox.Show($"Scanned folder:\n{dialog.SelectedPath}\n\nFound {discovered.Count} repository(ies).\nAdded {addedCount} new repository(ies) to AgentHub.", "Scan Complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show($"Scanned folder:\n{dialog.SelectedPath}\n\nFound {discovered.Count} repository(ies). All are already in AgentHub.", "Scan Complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        StatusText.Text = $"Scan finished. {discovered.Count} repos found, {addedCount} new added.";
    }

    private async void AddExisting_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Select an existing Git repository",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;

        if (!await _git.IsRepositoryAsync(dialog.SelectedPath))
        {
            MessageBox.Show("That folder is not a Git repository.", "AgentHub", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_settings.Repositories.Any(r => string.Equals(r.LocalPath, dialog.SelectedPath, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show("That repository is already in AgentHub.", "AgentHub");
            return;
        }

        var repo = new RepositoryDefinition
        {
            Name = Path.GetFileName(dialog.SelectedPath.TrimEnd(Path.DirectorySeparatorChar)),
            LocalPath = dialog.SelectedPath,
            RemoteUrl = await _git.GetRemoteUrlAsync(dialog.SelectedPath)
        };
        _settings.Repositories.Add(repo);
        await _settingsService.SaveAsync(_settings);
        _selectedRepo = repo;
        RefreshRepoList();
        RepoList.SelectedItem = repo;
        StatusText.Text = $"Added {repo.Name}";
    }

    /// <summary>
    /// The repository entry for a folder, added to AgentHub's list when it is not there yet. A missing folder is created and a folder
    /// without Git is initialised, so a new project shows up beside the others.
    /// </summary>
    private async Task<RepositoryDefinition> EnsureRepositoryAsync(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        if (_settings.Repositories.FirstOrDefault(r => string.Equals(Path.GetFullPath(r.LocalPath).TrimEnd(Path.DirectorySeparatorChar), full, StringComparison.OrdinalIgnoreCase)) is { } known)
            return known;

        Directory.CreateDirectory(full);
        if (!await _git.IsRepositoryAsync(full)) await _runner.RunAsync("git", ["init"], full);
        var repo = new RepositoryDefinition
        {
            Name = Path.GetFileName(full),
            LocalPath = full,
            RemoteUrl = await _git.GetRemoteUrlAsync(full)
        };
        _settings.Repositories.Add(repo);
        await _settingsService.SaveAsync(_settings);
        RefreshRepoList();
        StatusText.Text = $"Added {repo.Name}";
        return repo;
    }

    private async void CloneRepo_Click(object sender, RoutedEventArgs e)
    {
        var url = Microsoft.VisualBasic.Interaction.InputBox(
            "Paste the GitHub repository URL (HTTPS or SSH):",
            "Clone repository", "");
        if (string.IsNullOrWhiteSpace(url)) return;

        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Choose the parent folder where the repository will be cloned",
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;

        var repoName = GetRepoNameFromUrl(url);
        var destination = Path.Combine(dialog.SelectedPath, repoName);
        if (Directory.Exists(destination))
        {
            MessageBox.Show($"Destination already exists:\n{destination}", "AgentHub", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await RunGitActionAsync("Cloning", () => _git.CloneAsync(url.Trim(), destination));
        if (!Directory.Exists(destination) || !await _git.IsRepositoryAsync(destination)) return;

        var repo = new RepositoryDefinition { Name = repoName, LocalPath = destination, RemoteUrl = url.Trim() };
        _settings.Repositories.Add(repo);
        await _settingsService.SaveAsync(_settings);
        _selectedRepo = repo;
        RefreshRepoList();
        RepoList.SelectedItem = repo;
    }

    private async Task RefreshGitAsync()
    {
        if (_selectedRepo is null) return;
        if (!Directory.Exists(_selectedRepo.LocalPath))
        {
            StatusText.Text = "Repository folder no longer exists.";
            return;
        }

        try
        {
            var snapshot = await _git.GetSnapshotAsync(_selectedRepo.LocalPath);
            BranchText.Text = snapshot.Branch;
            ChangesText.Text = snapshot.ChangedFiles.ToString();
            AheadText.Text = snapshot.Ahead.ToString();
            BehindText.Text = snapshot.Behind.ToString();
            RemoteText.Text = snapshot.Remote;
            GitOutput.Text = string.IsNullOrWhiteSpace(snapshot.RawStatus) ? "Working tree clean." : snapshot.RawStatus;
            _selectedRepo.RemoteUrl = snapshot.Remote == "No origin" ? null : snapshot.Remote;
            await _settingsService.SaveAsync(_settings);
            StatusText.Text = snapshot.IsClean ? "Working tree clean" : $"{snapshot.ChangedFiles} changed file(s)";
        }
        catch (Exception ex)
        {
            GitOutput.Text = ex.ToString();
            StatusText.Text = "Could not read Git status.";
        }
    }

    private async void RefreshGit_Click(object sender, RoutedEventArgs e) => await RefreshGitAsync();
    private async void Fetch_Click(object sender, RoutedEventArgs e) => await RunGitActionAsync("Fetching", () => _git.FetchAsync(SelectedPath()));
    private async void Pull_Click(object sender, RoutedEventArgs e) => await RunGitActionAsync("Pulling", () => _git.PullAsync(SelectedPath()));
    private async void Push_Click(object sender, RoutedEventArgs e) => await RunGitActionAsync("Pushing", () => _git.PushAsync(SelectedPath()));

    private async Task RunGitActionAsync(string verb, Func<Task<(int ExitCode, string StdOut, string StdErr)>> action)
    {
        try
        {
            StatusText.Text = verb + "…";
            var result = await action();
            GitOutput.Text = (result.StdOut + Environment.NewLine + result.StdErr).Trim();
            StatusText.Text = result.ExitCode == 0 ? verb + " complete" : verb + $" failed (exit {result.ExitCode})";
            if (_selectedRepo is not null) await RefreshGitAsync();
        }
        catch (Exception ex)
        {
            GitOutput.Text = ex.ToString();
            StatusText.Text = verb + " failed";
        }
    }

    private void LaunchAgent_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRepo is null || AgentCombo.SelectedItem is not AgentDefinition agent) return;
        try
        {
            _agentLauncher.Launch(agent, _selectedRepo.LocalPath, _settings.PreferWindowsTerminal);
            StatusText.Text = $"Launched {agent.Name} in {_selectedRepo.Name}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message + "\n\nCheck the command in AgentHub settings and ensure the CLI is on PATH.", "Could not launch agent", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenHandoff_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRepo is not null) _repoContext.OpenHandoff(_selectedRepo.LocalPath);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRepo is not null) _repoContext.OpenFolder(_selectedRepo.LocalPath);
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRepo?.RemoteUrl is { Length: > 0 } remote) _repoContext.OpenRemote(remote);
        else MessageBox.Show("This repository does not have an origin remote.", "AgentHub");
    }

    private async void RemoveRepo_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRepo is null) return;
        var answer = MessageBox.Show($"Remove {_selectedRepo.Name} from AgentHub?\n\nThe local files and GitHub repository will not be deleted.", "Remove repository", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _settings.Repositories.RemoveAll(r => r.Id == _selectedRepo.Id);
        _selectedRepo = null;
        await _settingsService.SaveAsync(_settings);
        RefreshRepoList();
        RepoDetail.Visibility = Visibility.Collapsed;
        StatusText.Text = "Repository removed from AgentHub";
    }

    // ⚙ Settings: a menu, so moving to another computer sits beside editing settings.json.
    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var at = (Button)sender;
        var menu = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var edit = new MenuItem { Header = "📝 Edit settings.json", ToolTip = "Open the settings file in Notepad. Restart AgentHub after saving to reload agent commands." };
        edit.Click += (_, _) => EditSettingsFile();
        var move = new MenuItem { Header = "📦 Move to another computer…", ToolTip = "Pack AgentHub's settings, past sessions and Claude Code and Codex setup into one zip, or unpack one from another computer." };
        move.Click += (_, _) => ShowMove();
        menu.Items.Add(edit);
        menu.Items.Add(move);
        menu.IsOpen = true;
    }

    private void EditSettingsFile()
    {
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_settingsService.SettingsPath}\"") { UseShellExecute = true });
        StatusText.Text = "Edit settings.json, save it, then restart AgentHub to reload agent commands.";
    }

    private MoveWindow? _moveWindow;

    private MoveWindow ShowMove()
    {
        if (_moveWindow is null)
        {
            _moveWindow = new MoveWindow(_settings, _settingsService, _git, RestartAfterImport) { Owner = this };
            _moveWindow.Closed += (_, _) => _moveWindow = null;
            _moveWindow.Show();
        }
        else
        {
            if (_moveWindow.WindowState == WindowState.Minimized) _moveWindow.WindowState = WindowState.Normal;
            _moveWindow.Activate();
        }
        return _moveWindow;
    }

    /// <summary>The panes as they are now, for a move package taken mid-session.</summary>
    internal List<PaneLayoutEntry> CurrentPaneLayout() => _panes.Select(p => p.LayoutEntry()).ToList();

    /// <summary>
    /// Restarts AgentHub so settings imported from another computer are merged. The new copy waits until this one has
    /// gone (it saves its settings on the way out), then merges. Hosted sessions keep running and are reattached.
    /// </summary>
    private void RestartAfterImport()
    {
        if (Environment.ProcessPath is not { } exe) return;
        Process.Start(new ProcessStartInfo(exe, $"--after-exit {Environment.ProcessId}") { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
        Close();
    }

    /// <summary>"--after-exit &lt;pid&gt;": wait (at most a minute) for the AgentHub that started this one to close.</summary>
    private static async Task WaitForPreviousInstanceAsync(string[] args)
    {
        var at = Array.FindIndex(args, a => string.Equals(a, "--after-exit", StringComparison.OrdinalIgnoreCase));
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out var pid)) return;
        try
        {
            using var previous = Process.GetProcessById(pid);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            await previous.WaitForExitAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OperationCanceledException)
        {
            // Already gone, or still closing after a minute: carry on.
        }
    }

    private string SelectedPath() => _selectedRepo?.LocalPath ?? throw new InvalidOperationException("No repository selected.");

    private void UpdateAgentPreview()
    {
        if (AgentCombo.SelectedItem is AgentDefinition agent)
            AgentCommandPreview.Text = $"> {agent.Command} {agent.Arguments}".TrimEnd();
    }

    private static string GetRepoNameFromUrl(string url)
    {
        var value = url.Trim().TrimEnd('/');
        var slash = Math.Max(value.LastIndexOf('/'), value.LastIndexOf(':'));
        var name = slash >= 0 ? value[(slash + 1)..] : value;
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return string.IsNullOrWhiteSpace(name) ? "repository" : name;
    }

    private static readonly SolidColorBrush NavActiveBrush = new(Color.FromRgb(59, 130, 246));
    private static readonly SolidColorBrush NavInactiveBrush = new(Color.FromRgb(42, 46, 54));

    // Opens the dedicated repo/GitHub management area, defaulting to the Local Repos sub-view.
    private void ManageReposBtn_Click(object sender, RoutedEventArgs e) => ViewReposBtn_Click(sender, e);

    private void ViewReposBtn_Click(object sender, RoutedEventArgs e)
    {
        RepoViewGrid.Visibility = Visibility.Visible;
        GitHubViewGrid.Visibility = Visibility.Collapsed;
        CockpitViewGrid.Visibility = Visibility.Collapsed;
        ShowHeaderFor(cockpit: false);
        ViewReposBtn.Background = NavActiveBrush;
        ViewGitHubBtn.Background = NavInactiveBrush;
    }

    private async void ViewGitHubBtn_Click(object sender, RoutedEventArgs e)
    {
        RepoViewGrid.Visibility = Visibility.Collapsed;
        GitHubViewGrid.Visibility = Visibility.Visible;
        CockpitViewGrid.Visibility = Visibility.Collapsed;
        ShowHeaderFor(cockpit: false);
        ViewGitHubBtn.Background = NavActiveBrush;
        ViewReposBtn.Background = NavInactiveBrush;

        if (_gitHubLoading)
        {
            return; // a load is already streaming in; the list updates as pages arrive
        }

        if (_allGitHubRepos.Count == 0)
        {
            await LoadGitHubReposAsync();
        }
        else
        {
            ApplyGitHubFilter();
        }
    }

    // Header shows only what the view needs, and never a button to the view already on screen:
    // the Cockpit gets its actions and the other tools; Manage GitHub Repos gets its actions, the way back to the Cockpit and Settings.
    private void ShowHeaderFor(bool cockpit)
    {
        var inCockpit = cockpit ? Visibility.Visible : Visibility.Collapsed;
        var inManage = cockpit ? Visibility.Collapsed : Visibility.Visible;
        CockpitHeaderActions.Visibility = inCockpit;
        CockpitNavButtons.Visibility = inCockpit;
        ManageBar.Visibility = inManage;
        ViewCockpitBtn.Visibility = inManage;
    }

    // The separator only divides the groups while they share a row; once the actions wrap below, it would dangle.
    // The crab roams only the header strip the buttons leave free.
    private void HeaderButtons_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        NavSeparator.Opacity = HeaderButtons.ActualHeight > NavButtons.ActualHeight + 1 ? 0 : 1;
        Mascot.ReservedRight = HeaderButtons.ActualWidth;
    }

    private void ViewCockpitBtn_Click(object sender, RoutedEventArgs e)
    {
        RepoViewGrid.Visibility = Visibility.Collapsed;
        GitHubViewGrid.Visibility = Visibility.Collapsed;
        CockpitViewGrid.Visibility = Visibility.Visible;
        ShowHeaderFor(cockpit: true);

        if (_lastUsageRefresh is null || DateTimeOffset.Now - _lastUsageRefresh > _usageRefreshTimer.Interval)
            _ = RefreshUsageAsync();
    }

    private async void RefreshUsage_Click(object sender, RoutedEventArgs e) => await RefreshUsageAsync();

    private async Task RefreshUsageAsync()
    {
        if (_usageRefreshInProgress) return;

        _usageRefreshInProgress = true;
        UsageRefreshButton.IsEnabled = false;
        UsageRefreshStatusText.Text = "Refreshing...";

        var activeProviders = _settings.UsageProviders.Where(p => p.Enabled).ToList();
        if (activeProviders.Count == 0)
        {
            ApplyUsageCards([]);
            UsageCards.Visibility = Visibility.Collapsed;
            UsageEmptyNotice.Visibility = Visibility.Visible;
            UsageRefreshStatusText.Text = "No active providers configured";
            UsageRefreshButton.IsEnabled = true;
            _usageRefreshInProgress = false;
            return;
        }

        UsageCards.Visibility = Visibility.Visible;
        UsageEmptyNotice.Visibility = Visibility.Collapsed;

        if (_usageDisplays.Count == 0)
        {
            ApplyUsageCards(activeProviders
                .Select(provider => ToUsageDisplay(new UsageSnapshot(
                    provider.Id, provider.Name, DateTimeOffset.Now, [], provider.Command,
                    UsageCollectionStatus.Failed, "Refreshing usage...")))
                .ToList());
        }

        try
        {
            var snapshots = await _usageService.RefreshAsync(activeProviders);
            var displaySnapshots = snapshots.Select(snapshot =>
            {
                if (snapshot.Status == UsageCollectionStatus.Available)
                {
                    _lastSuccessfulUsage[snapshot.ProviderId] = snapshot;
                    return snapshot;
                }

                if (!_lastSuccessfulUsage.TryGetValue(snapshot.ProviderId, out var previous))
                    return snapshot;

                return previous with
                {
                    Status = UsageCollectionStatus.Stale,
                    Error = $"Last refresh failed: {snapshot.Error}"
                };
            }).ToList();

            ApplyUsageCards(displaySnapshots.Select(ToUsageDisplay).ToList());
            _lastUsageRefresh = DateTimeOffset.Now;

            var available = snapshots.Count(snapshot => snapshot.Status == UsageCollectionStatus.Available);
            UsageRefreshStatusText.Text = $"Updated {_lastUsageRefresh:t} | {available}/{snapshots.Count} available";

            foreach (var s in snapshots)
            {
                _latestSnapshots[s.ProviderId] = s;
            }
            UpdateActiveFeedView();
        }
        catch (Exception ex)
        {
            UsageRefreshStatusText.Text = $"Refresh failed: {ex.Message}";
        }
        finally
        {
            UsageRefreshButton.IsEnabled = true;
            _usageRefreshInProgress = false;
        }
    }

    private void ToggleRawOutput_Click(object sender, RoutedEventArgs e)
    {
        RawOutputPanel.Visibility = RawOutputPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (RawOutputPanel.Visibility == Visibility.Visible)
        {
            UpdateActiveFeedView();
        }
    }

    private void FeedTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string providerId)
        {
            _selectedFeedProviderId = providerId;
            UpdateActiveFeedView();
        }
    }

    private void CopyCurrentFeed_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(ActiveFeedTextBox?.Text))
        {
            Clipboard.SetText(ActiveFeedTextBox.Text);
            StatusText.Text = $"Copied {_selectedFeedProviderId} terminal feed to clipboard.";
        }
    }

    private void ToggleRawAnsi_Click(object sender, RoutedEventArgs e)
    {
        _showRawAnsi = !_showRawAnsi;
        if (RawAnsiToggleBtn != null)
        {
            RawAnsiToggleBtn.Content = _showRawAnsi ? "Raw ANSI" : "Sanitized";
        }
        UpdateActiveFeedView();
    }

    private void UpdateActiveFeedView()
    {
        if (ActiveFeedTextBox == null) return;

        var tabButtons = new[]
        {
            (FeedTabAntigravity, "gemini", Color.FromRgb(37, 99, 235)),
            (FeedTabCodex, "codex", Color.FromRgb(16, 185, 129)),
            (FeedTabClaude, "claude", Color.FromRgb(249, 115, 22))
        };

        foreach (var (btn, id, activeColor) in tabButtons)
        {
            if (btn == null) continue;
            var isSelected = string.Equals(_selectedFeedProviderId, id, StringComparison.OrdinalIgnoreCase);
            btn.Background = isSelected
                ? new SolidColorBrush(activeColor)
                : new SolidColorBrush(Color.FromRgb(22, 32, 47));
            btn.Foreground = isSelected
                ? new SolidColorBrush(Color.FromRgb(255, 255, 255))
                : new SolidColorBrush(Color.FromRgb(126, 140, 166));
        }

        if (_latestSnapshots.TryGetValue(_selectedFeedProviderId, out var snap))
        {
            FeedHeaderMeta.Text = $"Provider: {snap.ProviderName} | Source: {snap.Source} | Captured: {snap.CapturedAt:HH:mm:ss}";
            if (!string.IsNullOrWhiteSpace(snap.Error))
            {
                FeedHeaderMeta.Text += $" | Error: {snap.Error}";
            }

            var (badgeText, badgeBg, badgeFg) = snap.Status switch
            {
                UsageCollectionStatus.Available => ("AVAILABLE", Color.FromRgb(6, 95, 70), Color.FromRgb(52, 211, 153)),
                UsageCollectionStatus.Stale => ("STALE", Color.FromRgb(120, 53, 15), Color.FromRgb(251, 191, 36)),
                UsageCollectionStatus.TimedOut => ("TIMED OUT", Color.FromRgb(127, 29, 29), Color.FromRgb(248, 113, 113)),
                UsageCollectionStatus.UnsupportedOutput => ("OUTPUT CHANGED", Color.FromRgb(120, 53, 15), Color.FromRgb(251, 191, 36)),
                _ => ("FAILED", Color.FromRgb(127, 29, 29), Color.FromRgb(248, 113, 113))
            };

            FeedStatusBadge.Text = badgeText;
            FeedStatusBadge.Foreground = new SolidColorBrush(badgeFg);
            FeedStatusBadgeBorder.Background = new SolidColorBrush(badgeBg);

            if (!string.IsNullOrWhiteSpace(snap.RawOutput))
            {
                ActiveFeedTextBox.Text = _showRawAnsi
                    ? snap.RawOutput.Trim()
                    : UsageOutputParser.ExtractRelevantScreen(snap.RawOutput, _selectedFeedProviderId);
            }
            else
            {
                ActiveFeedTextBox.Text = "(No terminal output captured for this provider yet)";
            }
        }
        else
        {
            FeedHeaderMeta.Text = $"Provider: {_selectedFeedProviderId} | Waiting for capture...";
            FeedStatusBadge.Text = "WAITING";
            FeedStatusBadge.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            FeedStatusBadgeBorder.Background = new SolidColorBrush(Color.FromRgb(30, 41, 59));
            ActiveFeedTextBox.Text = "No capture data for this provider yet. Click 'Refresh usage' to run collection.";
        }
    }

    // Usage refresh interval is user-controlled (minutes) and persisted to settings.
    // 0.25 min (15s) floor protects the provider APIs; 120 min ceiling keeps it sane.
    private const double MinUsageIntervalMinutes = 0.25;
    private const double MaxUsageIntervalMinutes = 120;

    private void UpdateUsagePollingInterval()
    {
        var minutes = Math.Clamp(_settings.UsageRefreshMinutes, MinUsageIntervalMinutes, MaxUsageIntervalMinutes);
        _usageRefreshTimer.Interval = TimeSpan.FromMinutes(minutes);

        if (UsagePollingBadge != null)
        {
            var activeCount = _panes.Count(p => p.IsRunning);
            UsagePollingBadge.Text = activeCount > 0
                ? $"⚡ {activeCount} ACTIVE · EVERY {FormatInterval(minutes)}"
                : $"EVERY {FormatInterval(minutes)}";
        }
    }

    private void UsageIntervalBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyUsageInterval();
    }

    private void UsageIntervalBox_LostFocus(object sender, RoutedEventArgs e) => ApplyUsageInterval();

    private void ApplyUsageInterval()
    {
        if (UsageIntervalBox == null) return;

        var minutes = double.TryParse(UsageIntervalBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? Math.Clamp(parsed, MinUsageIntervalMinutes, MaxUsageIntervalMinutes)
            : _settings.UsageRefreshMinutes;

        _settings.UsageRefreshMinutes = minutes;
        UsageIntervalBox.Text = minutes.ToString("0.##", CultureInfo.InvariantCulture);

        UpdateUsagePollingInterval();
        _ = _settingsService.SaveAsync(_settings);
        _ = RefreshUsageAsync();
    }

    private static string FormatInterval(double minutes) =>
        minutes < 1 ? $"{minutes * 60:0}S" : $"{minutes:0.##}M";

    // Human-friendly "when does this limit reset" text. Near-term windows (e.g. the 5-hour
    // limit) show a countdown; further-out ones show the day and clock time.
    private static string FormatReset(UsageLimit limit)
    {
        if (limit.ResetsAt is { } resetsAt)
        {
            var remaining = resetsAt - DateTimeOffset.Now;
            if (remaining <= TimeSpan.Zero) return "resets now";
            if (remaining < TimeSpan.FromHours(24))
            {
                var hours = (int)remaining.TotalHours;
                var mins = remaining.Minutes;
                var span = hours > 0 ? $"{hours}h {mins}m" : $"{mins}m";
                return $"resets in {span}";
            }
            return $"resets {resetsAt.ToLocalTime():ddd h:mm tt}";
        }

        return string.IsNullOrWhiteSpace(limit.ResetText) ? "" : $"resets {limit.ResetText}";
    }

    private static UsageProviderDisplay ToUsageDisplay(UsageSnapshot snapshot)
    {
        var accent = snapshot.ProviderId.ToLowerInvariant() switch
        {
            "codex" => new SolidColorBrush(Color.FromRgb(52, 211, 153)),
            "claude" => new SolidColorBrush(Color.FromRgb(251, 146, 60)),
            "gemini" => new SolidColorBrush(Color.FromRgb(96, 165, 250)),
            _ => new SolidColorBrush(Color.FromRgb(156, 163, 175))
        };

        var limits = snapshot.Limits.Select(limit =>
        {
            // Show percentage LEFT (bar full = plenty remaining, red as it runs low).
            var remaining = Math.Clamp(limit.RemainingFraction * 100d, 0d, 100d);
            var barBrush = remaining switch
            {
                <= 15 => new SolidColorBrush(Color.FromRgb(239, 68, 68)),
                <= 35 => new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                _ => new SolidColorBrush(Color.FromRgb(34, 197, 94))
            };
            var reset = FormatReset(limit);
            return new UsageLimitDisplay
            {
                Name = limit.Name,
                RemainingPercent = remaining,
                ValueText = $"{remaining:0}% left",
                ResetText = reset,
                BarBrush = barBrush
            };
        }).ToList();

        var status = snapshot.Status == UsageCollectionStatus.Available
            ? "Current"
            : snapshot.Status switch
            {
                UsageCollectionStatus.Stale => "Stale",
                UsageCollectionStatus.NotInstalled => "Not installed",
                UsageCollectionStatus.TimedOut => "Timed out",
                UsageCollectionStatus.UnsupportedOutput => "Output changed",
                UsageCollectionStatus.Failed => "Failed",
                _ => "Unavailable"
            };
        var detail = snapshot.Status is UsageCollectionStatus.Available
            ? $"Source: {snapshot.Source} | updated {snapshot.CapturedAt:t}"
            : snapshot.Status == UsageCollectionStatus.Stale
                ? $"Updated {snapshot.CapturedAt:t} | {Truncate(snapshot.Error ?? "Refresh failed.", 90)}"
            : Truncate(snapshot.Error ?? "Usage refresh failed.", 140);

        return new UsageProviderDisplay
        {
            ProviderId = snapshot.ProviderId,
            Name = snapshot.ProviderName,
            StatusText = status,
            SourceText = detail,
            AccentBrush = accent,
            Limits = limits
        };
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 3)] + "...";

    private async void ToggleUsage_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowUsagePanel = !_settings.ShowUsagePanel;
        ApplyUsagePanelVisibility();
        await _settingsService.SaveAsync(_settings);
    }

    private void ApplyUsagePanelVisibility()
    {
        var show = _settings.ShowUsagePanel;
        UsageSection.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToggleUsageBtn.Background = show ? NavActiveBrush : NavInactiveBrush;
    }

    // Splits the latest provider cards into the visible set and the closed set (shown as reopen chips).
    private void ApplyUsageCards(List<UsageProviderDisplay> displays)
    {
        _usageDisplays = displays;
        var hidden = new HashSet<string>(_settings.HiddenUsageCards, StringComparer.OrdinalIgnoreCase);
        UsageCards.ItemsSource = displays.Where(d => !hidden.Contains(d.ProviderId)).ToList();
        HiddenUsageChips.ItemsSource = displays.Where(d => hidden.Contains(d.ProviderId)).ToList();
    }

    private async void HideUsageCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string providerId }) return;

        if (!_settings.HiddenUsageCards.Contains(providerId, StringComparer.OrdinalIgnoreCase))
        {
            _settings.HiddenUsageCards.Add(providerId);
        }

        ApplyUsageCards(_usageDisplays);
        await _settingsService.SaveAsync(_settings);
    }

    private async void ShowUsageCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string providerId }) return;

        _settings.HiddenUsageCards.RemoveAll(id => string.Equals(id, providerId, StringComparison.OrdinalIgnoreCase));
        ApplyUsageCards(_usageDisplays);
        await _settingsService.SaveAsync(_settings);
    }

    private async Task LoadGitHubReposAsync(bool forceRefresh = false)
    {
        if (_allGitHubRepos.Count > 0 && !forceRefresh)
        {
            UpdateGitHubAddedState();
            ApplyGitHubFilter();
            return;
        }

        // Cancel any load still streaming from a previous account/refresh so its repos don't bleed into this list.
        _gitHubLoadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _gitHubLoadCts = cts;
        _gitHubLoading = true;

        GitHubLoadingText.Text = "Checking GitHub CLI account…";
        GitHubLoadingText.Visibility = Visibility.Visible;
        GitHubAuthWarning.Visibility = Visibility.Collapsed;
        GitHubRepoList.Visibility = Visibility.Collapsed;
        _allGitHubRepos = new List<GitHubRepository>();
        GitHubRepoList.ItemsSource = null;

        await RefreshGitHubAccountsAsync();
        if (cts.IsCancellationRequested) return;

        var (isAuth, username) = await _githubService.GetAuthUserAsync();
        if (!isAuth || string.IsNullOrWhiteSpace(username))
        {
            GitHubLoadingText.Visibility = Visibility.Collapsed;
            GitHubAuthWarning.Visibility = Visibility.Visible;
            GitHubAccountText.Text = _gitHubAccounts.Count == 0 ? "Not signed in" : "Active account unavailable";
            GitHubAccountText.Visibility = Visibility.Visible;
            GitHubRepoCountText.Text = _gitHubAccounts.Count == 0
                ? "Click Sign in to connect a GitHub account."
                : "GitHub CLI could not use the active account. Pick another account or sign in again.";
            _gitHubLoading = false;
            return;
        }

        if (cts.IsCancellationRequested) return;

        GitHubAccountText.Text = $"@{username}";
        GitHubAccountText.Visibility = _gitHubAccounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GitHubAuthWarning.Visibility = Visibility.Collapsed;
        GitHubLoadingText.Text = $"Fetching repositories visible to @{username} (own, shared and organisation)…";

        // Repos arrive page by page on a worker thread; batch them onto the UI thread and re-render every so often
        // so a large organisation shows results within a second or two instead of after the whole fetch.
        var pending = new List<GitHubRepository>();
        var lastRender = DateTime.UtcNow;
        var progress = new Progress<GitHubRepository>(repo =>
        {
            if (cts.IsCancellationRequested) return;
            pending.Add(repo);

            if (pending.Count >= 25 || (DateTime.UtcNow - lastRender).TotalMilliseconds > 400)
            {
                FlushPendingGitHubRepos(pending, username, complete: false);
                lastRender = DateTime.UtcNow;
            }
        });

        try
        {
            var (count, error) = await _githubService.StreamAllRepositoriesAsync(
                username,
                repo => ((IProgress<GitHubRepository>)progress).Report(repo),
                cts.Token);

            if (cts.IsCancellationRequested) return;

            // Let any Progress callbacks already posted to the dispatcher land before the final flush.
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            FlushPendingGitHubRepos(pending, username, complete: true);

            if (error is not null)
            {
                GitHubLoadingText.Text = "Could not load repositories: " + error;
                GitHubLoadingText.Visibility = Visibility.Visible;
                StatusText.Text = "Failed to load GitHub repositories: " + error;
                return;
            }

            var pushable = _allGitHubRepos.Count(r => r.CanPush);
            StatusText.Text = $"Loaded {_allGitHubRepos.Count} GitHub repositories for @{username} · push access on {pushable}, clone-only on {_allGitHubRepos.Count - pushable}";
        }
        catch (Exception ex)
        {
            GitHubLoadingText.Visibility = Visibility.Collapsed;
            StatusText.Text = "Failed to load GitHub repositories: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_gitHubLoadCts, cts)) _gitHubLoading = false;
        }
    }

    private void FlushPendingGitHubRepos(List<GitHubRepository> pending, string username, bool complete)
    {
        if (pending.Count > 0)
        {
            _allGitHubRepos.AddRange(pending);
            pending.Clear();
        }

        UpdateGitHubAddedState();

        if (_allGitHubRepos.Count > 0)
        {
            GitHubLoadingText.Visibility = Visibility.Collapsed;
            GitHubRepoList.Visibility = Visibility.Visible;
        }
        else if (complete)
        {
            GitHubLoadingText.Text = $"@{username} has no repositories visible through GitHub CLI.";
            GitHubLoadingText.Visibility = Visibility.Visible;
        }

        ApplyGitHubFilter();

        if (!complete)
        {
            StatusText.Text = $"Loading GitHub repositories for @{username}… {_allGitHubRepos.Count} so far";
        }
    }

    public async Task RefreshAllRepoSnapshotsAsync(bool fetchRemotes = false)
    {
        if (_settings.Repositories.Count == 0) return;

        StatusText.Text = fetchRemotes ? "Fetching remote status for all repositories…" : "Checking status of all local repositories…";

        foreach (var repo in _settings.Repositories)
        {
            if (!Directory.Exists(repo.LocalPath))
                continue;

            try
            {
                if (fetchRemotes)
                {
                    await _git.FetchAsync(repo.LocalPath);
                }

                var snapshot = await _git.GetSnapshotAsync(repo.LocalPath);
                repo.CurrentBranch = snapshot.Branch;
                repo.Ahead = snapshot.Ahead;
                repo.Behind = snapshot.Behind;
                repo.ChangedFiles = snapshot.ChangedFiles;
            }
            catch { }
        }

        RepoList.ItemsSource = null;
        RepoList.ItemsSource = _settings.Repositories.OrderBy(r => r.Name).ToList();

        UpdateGitHubAddedState();
        ApplyGitHubFilter();

        StatusText.Text = fetchRemotes ? "All repositories fetched and sync states updated." : "Repository sync states updated.";
    }

    private void UpdateGitHubAddedState()
    {
        foreach (var ghRepo in _allGitHubRepos)
        {
            var match = _settings.Repositories.FirstOrDefault(r =>
                RepoDiscoveryService.MatchesUrl(r.RemoteUrl, ghRepo.Url) ||
                string.Equals(r.Name, ghRepo.Name, StringComparison.OrdinalIgnoreCase));

            if (match != null)
            {
                ghRepo.IsAlreadyAdded = true;
                ghRepo.LocalPath = match.LocalPath;
                ghRepo.LocalExists = match.ExistsOnDisk;
                ghRepo.LocalBranch = match.CurrentBranch;
                ghRepo.AheadCount = match.Ahead;
                ghRepo.BehindCount = match.Behind;
                ghRepo.ChangedFilesCount = match.ChangedFiles;
            }
            else
            {
                ghRepo.IsAlreadyAdded = false;
                ghRepo.LocalPath = null;
                ghRepo.LocalExists = false;
                ghRepo.LocalBranch = null;
                ghRepo.AheadCount = 0;
                ghRepo.BehindCount = 0;
                ghRepo.ChangedFilesCount = 0;
            }
        }
    }

    private void ApplyGitHubFilter()
    {
        if (_allGitHubRepos == null || GitHubRepoList == null) return;

        var query = GitHubSearchBox?.Text?.Trim() ?? string.Empty;
        var filterTag = (GitHubVisibilityFilter?.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";

        var filtered = _allGitHubRepos.Where(r =>
        {
            if (!string.IsNullOrWhiteSpace(query))
            {
                var matchesName = r.NameWithOwner.Contains(query, StringComparison.OrdinalIgnoreCase);
                var matchesDesc = (r.Description ?? string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase);
                var matchesOwner = r.OwnerLogin.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!matchesName && !matchesDesc && !matchesOwner) return false;
            }

            return filterTag switch
            {
                "push" => r.CanPush,
                "readonly" => !r.CanPush,
                "mine" => r.IsOwnedByViewer,
                "org" => r.IsOwnedByOrganization,
                "archived" => r.IsArchived,
                "uptodate" => r.IsAlreadyAdded && r.LocalExists && r.BehindCount == 0 && r.AheadCount == 0 && r.ChangedFilesCount == 0,
                "behind" => r.IsAlreadyAdded && r.LocalExists && r.BehindCount > 0,
                "ahead" => r.IsAlreadyAdded && r.LocalExists && r.AheadCount > 0,
                "dirty" => r.IsAlreadyAdded && r.LocalExists && r.ChangedFilesCount > 0,
                "notadded" => !r.IsAlreadyAdded,
                "added" => r.IsAlreadyAdded,
                "private" => r.IsPrivate,
                "public" => !r.IsPrivate,
                _ => true
            };
        }).ToList();

        // Group by access category (mine → pushable → read-only → archived), newest push first inside each group.
        var view = new System.Windows.Data.ListCollectionView(filtered);
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(GitHubRepository.CategoryOrder), System.ComponentModel.ListSortDirection.Ascending));
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(GitHubRepository.Category), System.ComponentModel.ListSortDirection.Ascending));
        view.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(GitHubRepository.PushedAt), System.ComponentModel.ListSortDirection.Descending));
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(GitHubRepository.Category)));

        GitHubRepoList.ItemsSource = view;

        if (GitHubRepoCountText != null)
        {
            var pushable = filtered.Count(r => r.CanPush);
            GitHubRepoCountText.Text = filtered.Count == _allGitHubRepos.Count
                ? $"{filtered.Count} repositories · push access on {pushable} · clone-only on {filtered.Count - pushable}"
                : $"{filtered.Count} of {_allGitHubRepos.Count} repositories shown · push access on {pushable} · clone-only on {filtered.Count - pushable}";
        }
    }

    private async void RefreshGitHub_Click(object sender, RoutedEventArgs e) => await LoadGitHubReposAsync(forceRefresh: true);

    private async void AutoDetectRepos_Click(object sender, RoutedEventArgs e)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        StatusText.Text = "Scanning Desktop for local repositories…";
        var discovered = await _discovery.ScanFolderAsync(desktop, maxDepth: 2);
        int added = 0;
        foreach (var d in discovered)
        {
            if (!_settings.Repositories.Any(r => string.Equals(r.LocalPath, d.LocalPath, StringComparison.OrdinalIgnoreCase)))
            {
                _settings.Repositories.Add(new RepositoryDefinition
                {
                    Name = d.Name,
                    LocalPath = d.LocalPath,
                    RemoteUrl = d.RemoteUrl,
                    CurrentBranch = d.Snapshot?.Branch,
                    Ahead = d.Snapshot?.Ahead ?? 0,
                    Behind = d.Snapshot?.Behind ?? 0,
                    ChangedFiles = d.Snapshot?.ChangedFiles ?? 0
                });
                added++;
            }
        }

        if (added > 0)
        {
            await _settingsService.SaveAsync(_settings);
            RefreshRepoList();
        }

        await RefreshAllRepoSnapshotsAsync(fetchRemotes: false);
        StatusText.Text = $"Auto-detected {discovered.Count} local repos ({added} new added).";
        MessageBox.Show($"Auto-detect complete!\n\nFound {discovered.Count} local repositories on Desktop.\nLinked with remote GitHub repositories.", "Local Repos Detected", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void CheckAllSync_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAllRepoSnapshotsAsync(fetchRemotes: true);
    }

    private async void GitHubPull_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not GitHubRepository ghRepo || string.IsNullOrWhiteSpace(ghRepo.LocalPath))
            return;

        StatusText.Text = $"Pulling fast-forward for {ghRepo.Name}…";
        var res = await _git.PullAsync(ghRepo.LocalPath);
        if (res.ExitCode == 0)
        {
            var snap = await _git.GetSnapshotAsync(ghRepo.LocalPath);
            var local = _settings.Repositories.FirstOrDefault(r => string.Equals(r.LocalPath, ghRepo.LocalPath, StringComparison.OrdinalIgnoreCase));
            if (local != null)
            {
                local.Ahead = snap.Ahead;
                local.Behind = snap.Behind;
                local.ChangedFiles = snap.ChangedFiles;
                local.CurrentBranch = snap.Branch;
            }
            UpdateGitHubAddedState();
            ApplyGitHubFilter();
            StatusText.Text = $"Successfully pulled {ghRepo.Name}. Up to date!";
        }
        else
        {
            MessageBox.Show($"Pull failed:\n{res.StdErr}\n{res.StdOut}", "Pull Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = $"Pull failed for {ghRepo.Name}.";
        }
    }

    private async void GitHubPush_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not GitHubRepository ghRepo || string.IsNullOrWhiteSpace(ghRepo.LocalPath))
            return;

        if (!ghRepo.CanPush)
        {
            MessageBox.Show(this, ghRepo.AccessTooltip, "Push not permitted", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        StatusText.Text = $"Pushing commits for {ghRepo.Name} to GitHub…";
        var res = await _git.PushAsync(ghRepo.LocalPath);
        if (res.ExitCode == 0)
        {
            var snap = await _git.GetSnapshotAsync(ghRepo.LocalPath);
            var local = _settings.Repositories.FirstOrDefault(r => string.Equals(r.LocalPath, ghRepo.LocalPath, StringComparison.OrdinalIgnoreCase));
            if (local != null)
            {
                local.Ahead = snap.Ahead;
                local.Behind = snap.Behind;
                local.ChangedFiles = snap.ChangedFiles;
                local.CurrentBranch = snap.Branch;
            }
            UpdateGitHubAddedState();
            ApplyGitHubFilter();
            StatusText.Text = $"Successfully pushed {ghRepo.Name} to GitHub!";
        }
        else
        {
            MessageBox.Show($"Push failed:\n{res.StdErr}\n{res.StdOut}", "Push Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = $"Push failed for {ghRepo.Name}.";
        }
    }

    private void GitHubCockpit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not GitHubRepository ghRepo || string.IsNullOrWhiteSpace(ghRepo.LocalPath))
            return;

        ViewCockpitBtn_Click(sender, e);
        var target = _panes.FirstOrDefault() ?? CreateTerminalPane();
        if (!_panes.Contains(target)) { _panes.Add(target); RebuildTerminalLayout(); }

        var defaultShell = _shellOptions.FirstOrDefault(s => s.DisplayName.Contains("PowerShell")) ?? _shellOptions.FirstOrDefault();
        var cmd = defaultShell?.Command ?? "powershell.exe -NoLogo";
        target.StartSession(cmd, ghRepo.LocalPath, $"Terminal {target.PaneIndex} · {ghRepo.Name}", ghRepo.Name);
        StatusText.Text = $"Opened Cockpit in {ghRepo.Name} ({ghRepo.LocalPath})";
    }

    private void GitHubSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyGitHubFilter();

    private void GitHubVisibilityFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyGitHubFilter();

    private void GitHubRepoTitle_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is string url && !string.IsNullOrWhiteSpace(url))
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    private void OpenGitHubUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is string url && !string.IsNullOrWhiteSpace(url))
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    /// <summary>Reloads the gh account list into the header combo without touching the repo list.</summary>
    private async Task RefreshGitHubAccountsAsync()
    {
        _gitHubAccounts = await _githubService.GetAccountsAsync();

        _suppressAccountSelection = true;
        try
        {
            GitHubAccountCombo.ItemsSource = null;
            GitHubAccountCombo.ItemsSource = _gitHubAccounts;
            GitHubAccountCombo.SelectedItem = _gitHubAccounts.FirstOrDefault(a => a.IsActive) ?? _gitHubAccounts.FirstOrDefault();

            var hasAccounts = _gitHubAccounts.Count > 0;
            GitHubAccountCombo.Visibility = hasAccounts ? Visibility.Visible : Visibility.Collapsed;
            GitHubSignOutButton.Visibility = hasAccounts ? Visibility.Visible : Visibility.Collapsed;
            GitHubAccountText.Visibility = hasAccounts ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _suppressAccountSelection = false;
        }
    }

    private async void GitHubAccountCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAccountSelection) return;
        if (GitHubAccountCombo.SelectedItem is not GitHubAccount account || account.IsActive) return;

        StatusText.Text = $"Switching GitHub CLI to @{account.Login}…";
        GitHubAccountCombo.IsEnabled = false;
        try
        {
            var (ok, error) = await _githubService.SwitchAccountAsync(account.Host, account.Login);
            if (!ok)
            {
                StatusText.Text = $"Could not switch to @{account.Login}: {error}";
                await RefreshGitHubAccountsAsync();
                return;
            }

            StatusText.Text = $"GitHub CLI is now using @{account.Login}. Reloading repositories…";
            await LoadGitHubReposAsync(forceRefresh: true);
        }
        finally
        {
            GitHubAccountCombo.IsEnabled = true;
        }
    }

    private async void SignInGitHub_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new GitHubLoginWindow(_githubService) { Owner = this };
        var completed = dialog.ShowDialog() == true;

        if (!completed)
        {
            // Even a cancelled attempt can leave gh state unchanged; just make sure the list is current.
            await RefreshGitHubAccountsAsync();
            return;
        }

        StatusText.Text = string.IsNullOrWhiteSpace(dialog.SignedInLogin)
            ? "GitHub sign-in complete. Reloading repositories…"
            : $"Signed in as @{dialog.SignedInLogin}. Reloading repositories…";
        await LoadGitHubReposAsync(forceRefresh: true);
    }

    private async void SignOutGitHub_Click(object sender, RoutedEventArgs e)
    {
        if (GitHubAccountCombo.SelectedItem is not GitHubAccount account) return;

        var confirm = MessageBox.Show(
            this,
            $"Remove @{account.Login} ({account.Host}) from GitHub CLI on this machine?\n\nThis runs `gh auth logout`. You can sign back in at any time.",
            "Sign out of GitHub",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var (ok, error) = await _githubService.LogoutAsync(account.Host, account.Login);
        StatusText.Text = ok
            ? $"Signed out @{account.Login} from GitHub CLI."
            : $"Could not sign out @{account.Login}: {error}";

        _allGitHubRepos.Clear();
        await LoadGitHubReposAsync(forceRefresh: true);
    }

    private void LoginGitHubInCockpit_Click(object sender, RoutedEventArgs e)
    {
        ViewCockpitBtn_Click(sender, e);
        var target = _panes.FirstOrDefault() ?? CreateTerminalPane();
        if (!_panes.Contains(target)) { _panes.Add(target); RebuildTerminalLayout(); }

        target.StartSession("gh auth login", Environment.CurrentDirectory, $"Terminal {target.PaneIndex} · GitHub CLI Login", "GitHub Auth");
        StatusText.Text = $"Follow prompts in Terminal {target.PaneIndex} to complete GitHub authentication.";
    }

    private async void GitHubAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not GitHubRepository repo) return;

        if (repo.IsAlreadyAdded)
        {
            var local = _settings.Repositories.FirstOrDefault(r =>
                string.Equals(r.LocalPath, repo.LocalPath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.Name, repo.Name, StringComparison.OrdinalIgnoreCase));

            if (local != null)
            {
                ViewReposBtn_Click(sender, e);
                RepoList.SelectedItem = local;
                StatusText.Text = $"Selected {local.Name} in Local Repos";
            }
            return;
        }

        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = $"Choose the parent folder where '{repo.Name}' will be cloned",
            UseDescriptionForTitle = true,
            SelectedPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        };

        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;

        var destination = Path.Combine(dialog.SelectedPath, repo.Name);
        if (Directory.Exists(destination))
        {
            MessageBox.Show($"Destination folder already exists:\n{destination}", "AgentHub", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        StatusText.Text = $"Cloning {repo.NameWithOwner}…";
        var cloneRes = await _git.CloneAsync(repo.Url, destination);
        if (cloneRes.ExitCode != 0)
        {
            MessageBox.Show($"Git clone failed:\n{cloneRes.StdErr}\n{cloneRes.StdOut}", "Clone failed", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = "Clone failed.";
            return;
        }

        var newRepo = new RepositoryDefinition
        {
            Name = repo.Name,
            LocalPath = destination,
            RemoteUrl = repo.Url
        };

        _settings.Repositories.Add(newRepo);
        await _settingsService.SaveAsync(_settings);

        repo.IsAlreadyAdded = true;
        repo.LocalPath = destination;
        repo.LocalExists = true;

        RefreshRepoList();
        _ = RefreshAllRepoSnapshotsAsync();

        StatusText.Text = $"Cloned and registered {repo.Name} in AgentHub!";

        var answer = MessageBox.Show($"Successfully cloned {repo.Name}!\n\nWould you like to open it in Local Repositories?", "Repository Cloned", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (answer == MessageBoxResult.Yes)
        {
            ViewReposBtn_Click(sender, e);
            RepoList.SelectedItem = newRepo;
        }
    }

    private void LaunchCockpit1_Click(object sender, RoutedEventArgs e) => LaunchCockpitAtPane(0);
    private void LaunchCockpit2_Click(object sender, RoutedEventArgs e) => LaunchCockpitAtPane(1);
    private void LaunchCockpit3_Click(object sender, RoutedEventArgs e) => LaunchCockpitAtPane(2);
    private void LaunchCockpitLeft_Click(object sender, RoutedEventArgs e) => LaunchCockpitAtPane(0);
    private void LaunchCockpitRight_Click(object sender, RoutedEventArgs e) => LaunchCockpitAtPane(1);

    private void LaunchCockpitAtPane(int paneIndex)
    {
        if (_selectedRepo is null || AgentCombo.SelectedItem is not AgentDefinition agent) return;
        ViewCockpitBtn_Click(this, new RoutedEventArgs());

        bool added = false;
        while (_panes.Count <= paneIndex && _panes.Count < 6)
        {
            _panes.Add(CreateTerminalPane());
            added = true;
        }
        if (added)
        {
            RebuildTerminalLayout();
        }

        var target = _panes[Math.Min(paneIndex, _panes.Count - 1)];
        var cmd = string.IsNullOrWhiteSpace(agent.Arguments) ? agent.Command : $"{agent.Command} {agent.Arguments}";
        target.StartSession(cmd, _selectedRepo.LocalPath, $"Terminal {target.PaneIndex} · {agent.Name}", _selectedRepo.Name, isAgentSession: true);
        StatusText.Text = $"Launched {agent.Name} in Terminal {target.PaneIndex}";
    }

    // A coding CLI in a pane has gone quiet after working: the pane flashes itself; here we surface it
    // app-wide and flash the taskbar button when AgentHub is not the foreground window.
    private void OnPaneAttentionRequested(TerminalPaneControl pane)
    {
        StatusText.Text = $"Terminal {pane.PaneIndex} is waiting for your input.";
        if (!IsActive)
        {
            FlashTaskbarUntilForeground();
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    private void FlashTaskbarUntilForeground()
    {
        const uint FLASHW_TRAY = 0x2;
        const uint FLASHW_TIMERNOFG = 0xC;
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;

        var info = new FLASHWINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FLASHWINFO>(),
            hwnd = handle,
            dwFlags = FLASHW_TRAY | FLASHW_TIMERNOFG,
            uCount = 0,
            dwTimeout = 0
        };
        FlashWindowEx(ref info);
    }

    /// <summary>Lets WinForms dialogs (folder picker) treat this WPF window as their owner, so they open in front of it.</summary>
    private sealed class Win32Owner : Forms.IWin32Window
    {
        private readonly Window _window;
        public Win32Owner(Window window) => _window = window;
        public IntPtr Handle => new System.Windows.Interop.WindowInteropHelper(_window).Handle;
    }

    // Before letting go of hosted sessions, each pane saves its terminal exactly as shown (scrollback, colours, cursor and
    // the output offset it stands at), so the next start puts it back as it was instead of rebuilding it from raw output.
    // The close is held while the pages answer, two seconds at most; a second close during that is ignored.
    private bool _screensSaved;
    private bool _savingScreens;

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _screensSaved) return;
        var hosted = _panes.Where(p => p.IsHosted).ToList();
        if (hosted.Count == 0)
        {
            _screensSaved = true;
            return;
        }
        e.Cancel = true;
        if (_savingScreens) return;
        _savingScreens = true;
        try
        {
            await Task.WhenAll(hosted.Select(p => p.SaveScreenAsync(TimeSpan.FromSeconds(2))));
        }
        catch
        {
            // The next attach falls back to the host's replay for any pane whose screen was not saved.
        }
        _screensSaved = true;
        Close();
    }

    // Closing AgentHub never ends a session: hosted ones are detached and reattached by the next start from the saved
    // layout. Sessions running inside AgentHub (no host available) have nowhere to go and end here.
    protected override void OnClosed(EventArgs e)
    {
        _usageRefreshTimer.Stop();
        StopWorld(); // Godot keeps showing the last state; the files just stop changing
        StopStory(); // its place in each transcript is saved; the next start carries on from there
        // Runs under way are kept as paused: their sessions live on without AgentHub, their orchestrators do not.
        foreach (var run in _paneRuns.Values) run.Recorder.Close("AgentHub was closed while this run was under way.");
        _paneRuns.Clear();
        foreach (var o in _paneOrchestrators.Values) o.Dispose();
        _paneOrchestrators.Clear();
        _historyArchive?.Dispose();
        try
        {
            _settings.PaneLayout = _panes.Select(p => p.LayoutEntry()).ToList();
            _settingsService.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The sessions still show up next time: live hosts are listed from their own records.
        }
        foreach (var pane in _panes)
        {
            pane.Detach();
        }
        base.OnClosed(e);
    }
}
