using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AgentHub.Controls;
using AgentHub.Services.Instructions;
using AgentHub.Services.Projects;
using AgentHub.Services.Todo;
using Forms = System.Windows.Forms;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using TextBox = System.Windows.Controls.TextBox;

namespace AgentHub;

/// <summary>
/// Every project's to-do list in one place, drawn as roots on a time line (<see cref="ProjectRoots"/>): a project is a
/// root, its tasks branch off it when they are added and its sub-tasks off them, each gets a tick when done, and the dates
/// run down the left, oldest at the top and now at the bottom. Rows can be closed to hide what is under them. Projects are
/// kept by <see cref="ProjectStore"/>, one file each under <c>C:\data\agenthub\projects</c>; every change is written at once.
/// </summary>
public partial class ProjectsWindow : Window, IProjectRowHost
{
    private const string ShowActive = "active", ShowAll = "all";

    private readonly ProjectStore _store;
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private string _show = ShowActive;
    /// <summary>The selected node and its project, kept by id so it survives a rebuild and a reread of the file.</summary>
    private (string Project, string Node)? _selected;
    private bool _rebuilding;

    private readonly Func<IReadOnlyList<(string Name, string Folder)>> _repositories;
    private readonly Services.ProcessRunner _runner = new();

    /// <param name="repositories">The registered repositories, read when ⬇ Repositories is pressed.</param>
    public ProjectsWindow(ProjectStore? store = null, Func<IReadOnlyList<(string Name, string Folder)>>? repositories = null)
    {
        InitializeComponent();
        Controls.DarkTitleBar.Apply(this);
        Controls.WindowPlacement.KeepOnScreen(this);
        _store = store ?? new ProjectStore();
        _repositories = repositories ?? (() => []);
        var unreadable = _store.Load();
        LoadCollapsed();
        FillShowCombo();
        Rebuild(scrollToNow: true);
        if (unreadable.Count > 0) StatusText.Text = "Could not read: " + string.Join(", ", unreadable.Select(Path.GetFileName));
        else StatusText.Text = $"Saved as you go, one file per project in {_store.Root}.";
        Activated += (_, _) =>
        {
            // Another copy of AgentHub, or a hand edit, may have changed a project meanwhile.
            if (_store.Refresh()) { FillShowCombo(); Rebuild(); }
        };
    }

    // ---- Drawing -------------------------------------------------------------------------------------------

    private void Rebuild(bool scrollToNow = false, string? reveal = null)
    {
        _rebuilding = true;
        var scroller = FindScroller();
        var offset = scroller?.VerticalOffset ?? 0;

        var options = new RootOptions(_collapsed, IncludeArchived: _show != ShowActive, OnlyProject: _show is ShowActive or ShowAll ? null : _show);
        var layout = ProjectRoots.Build(_store.Projects, options);
        var views = layout.Rows.Select(r => new RootRowView(r, layout.Lanes, this)).ToList();
        RootList.ItemsSource = views;
        EmptyHint.Visibility = _store.Projects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RootRowView? selectedView = _selected is { } s ? views.FirstOrDefault(v => v.Row.Kind == RootRowKind.Start && v.Node?.Id == s.Node) : null;
        RootList.SelectedItem = selectedView;
        _rebuilding = false;

        RootList.UpdateLayout();
        var target = reveal is not null ? views.LastOrDefault(v => v.Row.Kind == RootRowKind.Start && v.Node?.Id == reveal) : null;
        if (scrollToNow && views.Count > 0) RootList.ScrollIntoView(views[^1]);
        else if (target is not null) RootList.ScrollIntoView(target);
        else scroller?.ScrollToVerticalOffset(offset);

        ShowDetails();
        ShowSummary();
    }

    private ScrollViewer? FindScroller()
    {
        if (System.Windows.Media.VisualTreeHelper.GetChildrenCount(RootList) == 0) return null;
        var border = System.Windows.Media.VisualTreeHelper.GetChild(RootList, 0);
        return border is null || System.Windows.Media.VisualTreeHelper.GetChildrenCount(border) == 0 ? null
            : System.Windows.Media.VisualTreeHelper.GetChild(border, 0) as ScrollViewer;
    }

    private void ShowSummary()
    {
        var projects = _store.Projects;
        var active = projects.Count(p => !p.Archived);
        var all = projects.SelectMany(p => p.SelfAndDescendants().Skip(1)).ToList();
        var open = all.Count(n => !n.IsDone);
        var since = DateTimeOffset.Now.AddDays(-30);
        var recent = all.Count(n => n.Done is { } d && d >= since);
        SummaryText.Text = projects.Count == 0
            ? "Each project is a root. Tasks branch off it when you add them and get a tick when done. Oldest at the top, now at the bottom."
            : $"{active} active project{(active == 1 ? "" : "s")}{(projects.Count > active ? $", {projects.Count - active} archived" : "")} · {open} open · {recent} done in the last 30 days";
    }

    private void FillShowCombo()
    {
        var keep = _show;
        _rebuilding = true;
        ShowCombo.Items.Clear();
        ShowCombo.Items.Add(new ComboBoxItem { Content = "Active projects", Tag = ShowActive });
        ShowCombo.Items.Add(new ComboBoxItem { Content = "All projects, archived too", Tag = ShowAll });
        foreach (var p in _store.Projects)
            ShowCombo.Items.Add(new ComboBoxItem { Content = "Only " + (p.Title.Length > 40 ? p.Title[..40] + "…" : p.Title), Tag = p.Id });
        var match = ShowCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == keep) ?? (ComboBoxItem)ShowCombo.Items[0];
        ShowCombo.SelectedItem = match;
        _show = (string)match.Tag;
        _rebuilding = false;
    }

    private void ShowCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rebuilding || ShowCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        _show = tag;
        Rebuild(scrollToNow: true);
    }

    // ---- Selection and the details panel ------------------------------------------------------------------

    private (PlanNode Project, PlanNode Node, PlanNode? Parent)? Selected()
    {
        if (_selected is not { } s || _store.Get(s.Project) is not { } project || project.Find(s.Node) is not { } found) return null;
        return (project, found.Node, found.Parent);
    }

    private void RootList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rebuilding) return;
        if (RootList.SelectedItem is RootRowView { Node: { } node, Row.Project: { } project, Row.Kind: RootRowKind.Start or RootRowKind.End } view)
        {
            _selected = (project.Id, node.Id);
            // A done row stands for its task: select the task's own row when it is in the list.
            if (view.Row.Kind == RootRowKind.End)
            {
                var start = RootList.Items.Cast<RootRowView>().FirstOrDefault(v => v.Row.Kind == RootRowKind.Start && v.Node?.Id == node.Id);
                if (start is not null)
                {
                    _rebuilding = true;
                    RootList.SelectedItem = start;
                    _rebuilding = false;
                }
            }
        }
        else if (RootList.SelectedItem is RootRowView)
        {
            // Month and Now rows are headings, not things to select.
            _rebuilding = true;
            RootList.SelectedItem = e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null;
            _rebuilding = false;
            return;
        }
        else _selected = null;
        ShowDetails();
    }

    private void ShowDetails()
    {
        var sel = Selected();
        if (sel is null) _selected = null;
        NoSelectionText.Visibility = sel is null ? Visibility.Visible : Visibility.Collapsed;
        DetailsPanel.Visibility = sel is null ? Visibility.Collapsed : Visibility.Visible;
        ShowAddTarget();
        if (sel is not { } s) return;

        var (project, node, parent) = s;
        var isProject = ReferenceEquals(project, node);
        KindText.Text = isProject ? "PROJECT" : parent is not null && !ReferenceEquals(parent, project) ? "SUB-TASK" : "TASK";
        PathText.Text = isProject ? "" : string.Join(" › ", PathTo(project, node.Id).Select(n => n.Title));
        PathText.Visibility = isProject ? Visibility.Collapsed : Visibility.Visible;
        SetText(TitleBox, node.Title);
        SetText(NotesBox, node.Notes ?? "");
        SetText(StartedBox, Format(node.Created));
        DoneCheck.IsChecked = node.IsDone;
        SetText(DoneBox, node.Done is { } d ? Format(d) : "");
        DoneBox.IsEnabled = node.IsDone;

        ProjectFields.Visibility = isProject ? Visibility.Visible : Visibility.Collapsed;
        if (isProject)
        {
            FolderText.Text = string.IsNullOrWhiteSpace(project.Folder) ? "None" : project.Folder;
            ClearFolderBtn.IsEnabled = !string.IsNullOrWhiteSpace(project.Folder);
            ImportTodoBtn.IsEnabled = !string.IsNullOrWhiteSpace(project.Folder) && Directory.Exists(project.Folder);
            ArchivedCheck.IsChecked = project.Archived;
        }
        AddChildBtn.Content = isProject ? "＋ Add a task" : "＋ Add a sub-task";

        var under = node.SelfAndDescendants().Skip(1).ToList();
        var took = node.Done is { } done ? $"Done after {ProjectRootRow.Span(done - node.Created)}. " : $"Open for {ProjectRootRow.Span(DateTimeOffset.Now - node.Created)}. ";
        StatsText.Text = took + (under.Count == 0 ? "Nothing under it yet." : $"{under.Count} under it, {under.Count(n => n.IsDone)} done.");
    }

    private static void SetText(TextBox box, string text)
    {
        if (box.Text != text) box.Text = text;
    }

    private static List<PlanNode> PathTo(PlanNode root, string id)
    {
        if (root.Id == id) return [root];
        foreach (var child in root.Children)
            if (PathTo(child, id) is { Count: > 0 } path) return [root, .. path];
        return [];
    }

    private void ShowAddTarget()
    {
        if (Selected() is { } s)
        {
            var isProject = ReferenceEquals(s.Project, s.Node);
            AddTargetText.Text = (isProject ? "New task in › " : "New sub-task under › ") + Short(s.Node.Title, 40);
            AddTargetText.Foreground = RootGutter.ProjectBrush(ColourOf(s.Project));
            AddBtn.ToolTip = isProject ? "Add a task to the selected project" : "Add a sub-task under the selected task";
        }
        else
        {
            AddTargetText.Text = "New project";
            AddTargetText.Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush");
            AddBtn.ToolTip = "Start a new project";
        }
    }

    private int ColourOf(PlanNode project) => Math.Max(0, _store.Projects.ToList().FindIndex(p => p.Id == project.Id));

    // ---- Changes --------------------------------------------------------------------------------------------

    /// <summary>Changes the node in its project's file, reading the file again first when it changed elsewhere.</summary>
    private bool ChangeNode(string projectId, string nodeId, Action<PlanNode, PlanNode, PlanNode?> change, string? status = null)
    {
        var found = false;
        try
        {
            found = _store.Change(projectId, p =>
            {
                if (p.Find(nodeId) is not { } f) return;
                found = true;
                change(p, f.Node, f.Parent);
            }) is not null && found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save the project:\n{ex.Message}", "AgentHub - Projects", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!found) StatusText.Text = "That item is gone: it was removed elsewhere. Showing the projects as they are now.";
        else if (status is not null) StatusText.Text = status;
        return found;
    }

    public void ToggleCollapsed(PlanNode node)
    {
        if (!_collapsed.Remove(node.Id)) _collapsed.Add(node.Id);
        SaveCollapsed();
        Rebuild();
    }

    public void SetDone(PlanNode project, PlanNode node, bool done)
    {
        ChangeNode(project.Id, node.Id, (_, n, _) => n.Done = done ? PlanNode.Now() : null,
            done ? $"Ticked off “{Short(node.Title, 50)}”." : $"“{Short(node.Title, 50)}” is open again.");
        Rebuild();
    }

    public void AddUnder(PlanNode project, PlanNode node)
    {
        _selected = (project.Id, node.Id);
        Rebuild();
        NewBox.Focus();
    }

    private void Add_Click(object sender, RoutedEventArgs e) => AddNew();

    private void NewBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AddNew();
        }
        else if (e.Key == Key.Escape && NewBox.Text.Length == 0)
        {
            e.Handled = true;
            RootList.Focus();
        }
    }

    private void AddNew()
    {
        var text = string.Join(' ', NewBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Trim();
        if (text.Length == 0) return;
        string? reveal;
        if (Selected() is { } s)
        {
            PlanNode? added = null;
            if (!ChangeNode(s.Project.Id, s.Node.Id, (_, n, _) => added = n.AddChild(text))) { Rebuild(); return; }
            _collapsed.Remove(s.Node.Id);
            SaveCollapsed();
            reveal = added?.Id;
            StatusText.Text = $"Added “{Short(text, 50)}” under “{Short(s.Node.Title, 40)}”. Enter adds another there.";
        }
        else
        {
            PlanNode project;
            try { project = _store.Create(text); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"Could not save the project:\n{ex.Message}", "AgentHub - Projects", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _selected = (project.Id, project.Id);
            if (_show is not ShowActive and not ShowAll) _show = ShowActive;
            FillShowCombo();
            reveal = project.Id;
            StatusText.Text = $"Started project “{Short(text, 50)}”. Now add its tasks: Enter adds them to it.";
        }
        NewBox.Clear();
        Rebuild(reveal: reveal);
        NewBox.Focus();
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        _selected = null;
        RootList.SelectedItem = null;
        ShowDetails();
        NewBox.Focus();
    }

    private void AddChild_Click(object sender, RoutedEventArgs e) => NewBox.Focus();

    private void CommitOnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Commit((TextBox)sender);
    }

    private void TitleBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Commit(TitleBox);
    private void NotesBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Commit(NotesBox);
    private void StartedBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Commit(StartedBox);
    private void DoneBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Commit(DoneBox);

    /// <summary>Writes one field of the details panel, when it differs from what the project holds.</summary>
    private void Commit(TextBox box)
    {
        if (Selected() is not { } s) return;
        var node = s.Node;
        if (box == TitleBox)
        {
            var title = box.Text.Trim();
            if (title.Length == 0 || title == node.Title) { SetText(box, node.Title); return; }
            ChangeNode(s.Project.Id, node.Id, (_, n, _) => n.Title = title, "Renamed.");
            if (ReferenceEquals(s.Project, node)) FillShowCombo();
        }
        else if (box == NotesBox)
        {
            var notes = box.Text.Trim();
            if (notes == (node.Notes ?? "")) return;
            ChangeNode(s.Project.Id, node.Id, (_, n, _) => n.Notes = notes.Length == 0 ? null : notes, "Notes saved.");
        }
        else if (box == StartedBox)
        {
            if (!TryParse(box.Text, out var when)) { Refuse(box, Format(node.Created)); return; }
            if (when == node.Created) return;
            ChangeNode(s.Project.Id, node.Id, (_, n, _) => n.Created = when, "Start date changed.");
        }
        else if (box == DoneBox)
        {
            if (node.Done is null) return;
            if (!TryParse(box.Text, out var when)) { Refuse(box, Format(node.Done.Value)); return; }
            if (when == node.Done) return;
            ChangeNode(s.Project.Id, node.Id, (_, n, _) => n.Done = when, "Done date changed.");
        }
        Rebuild();
    }

    private void Refuse(TextBox box, string was)
    {
        StatusText.Text = $"“{box.Text}” is not a date. Use yyyy-MM-dd HH:mm, for example {Format(PlanNode.Now())}.";
        SetText(box, was);
    }

    private void DoneCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is { } s) SetDone(s.Project, s.Node, DoneCheck.IsChecked == true);
    }

    private void ArchivedCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } s) return;
        var archived = ArchivedCheck.IsChecked == true;
        ChangeNode(s.Project.Id, s.Project.Id, (p, _, _) => p.Archived = archived,
            archived ? "Archived: shown under “All projects”, kept with all its history." : "Active again.");
        Rebuild();
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } s) return;
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = $"The folder of “{s.Project.Title}”",
            UseDescriptionForTitle = true,
            SelectedPath = s.Project.Folder is { Length: > 0 } f && Directory.Exists(f) ? f : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
        var folder = dialog.SelectedPath;
        ChangeNode(s.Project.Id, s.Project.Id, (p, _, _) => p.Folder = folder, "Folder set.");
        Rebuild();
    }

    private void ClearFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } s) return;
        ChangeNode(s.Project.Id, s.Project.Id, (p, _, _) => p.Folder = null, "Folder cleared.");
        Rebuild();
    }

    private void ImportTodo_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { Project.Folder: { Length: > 0 } folder } s) return;
        var path = TodoDocument.FindPath(folder);
        if (!File.Exists(path))
        {
            StatusText.Text = $"No to-do file in {folder} (looked for {string.Join(", ", TodoDocument.FileNames.Distinct(StringComparer.OrdinalIgnoreCase))}).";
            return;
        }
        TodoDocument todo;
        try { todo = TodoDocument.Parse(InstructionFiles.Load(path).Text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Could not read {path}: {ex.Message}";
            return;
        }
        var added = 0;
        ChangeNode(s.Project.Id, s.Project.Id, (p, _, _) => added = TodoImport.Into(p, todo, PlanNode.Now()));
        StatusText.Text = added == 0 ? $"Nothing new in {Path.GetFileName(path)}: every task is already here." : $"Imported {added} task{(added == 1 ? "" : "s")} from {path}.";
        Rebuild();
    }

    private async void ImportRepos_Click(object sender, RoutedEventArgs e)
    {
        var repos = _repositories().Where(r => !string.IsNullOrWhiteSpace(r.Folder)).ToList();
        if (repos.Count == 0)
        {
            StatusText.Text = "No registered repositories. Add them under 📁 Local Repos first.";
            return;
        }
        var choice = MessageBox.Show(this,
            $"Make a project for each of the {repos.Count} registered repositories, with the tasks of its TODO.md?\n" +
            "A repository that already has a project gets only what is new; its name, dates and archived state stay yours.\n\n" +
            "Also bring in every merged pull request as a done task (dated when it was opened and merged)?\n\n" +
            "Yes: projects, to-do tasks and pull requests.\nNo: projects and to-do tasks only.\nCancel: nothing.",
            "AgentHub - Import repositories", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
        if (choice == MessageBoxResult.Cancel) return;
        var pullRequests = choice == MessageBoxResult.Yes;

        ImportReposBtn.IsEnabled = false;
        var results = new List<RepoImportResult>();
        try
        {
            for (var i = 0; i < repos.Count; i++)
            {
                var (name, folder) = repos[i];
                StatusText.Text = $"Reading {name} ({i + 1} of {repos.Count})…";
                if (!Directory.Exists(folder))
                {
                    results.Add(new RepoImportResult(name, false, false, 0, 0, "folder missing"));
                    continue;
                }
                RepoFacts facts;
                try { facts = await RepoProjectImport.ReadAsync(_runner, name, folder, pullRequests); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
                {
                    results.Add(new RepoImportResult(name, false, false, 0, 0, ex.Message));
                    continue;
                }
                results.Add(Import(facts, pullRequests));
            }
        }
        finally
        {
            ImportReposBtn.IsEnabled = true;
        }
        FillShowCombo();
        Rebuild(scrollToNow: true);

        var created = results.Count(r => r.Created);
        var archived = results.Count(r => r.Created && r.Archived);
        var problems = results.Where(r => r.Problem is not null).ToList();
        StatusText.Text = $"Repositories: {created} new project{(created == 1 ? "" : "s")}{(archived > 0 ? $" ({archived} archived as quiet for 90 days; Show → All projects)" : "")}, " +
                          $"{results.Sum(r => r.TodoTasks)} to-do task{(results.Sum(r => r.TodoTasks) == 1 ? "" : "s")}" +
                          (pullRequests ? $", {results.Sum(r => r.PullRequests)} merged pull requests" : "") + " added." +
                          (problems.Count > 0 ? " Skipped: " + string.Join("; ", problems.Select(p => $"{p.Name} ({p.Problem})")) + "." : "");
    }

    private RepoImportResult Import(RepoFacts facts, bool pullRequests)
    {
        var now = PlanNode.Now();
        try
        {
            var existing = RepoProjectImport.ProjectFor(_store.Projects, facts.Folder);
            var created = existing is null;
            var project = existing ?? _store.Create(facts.Name, folder: facts.Folder);
            (int Todo, int PullRequests, PlanNode? NewGroup) added = (0, 0, null);
            var archived = false;
            _store.Change(project.Id, p =>
            {
                if (created) RepoProjectImport.Start(p, facts, now);
                added = RepoProjectImport.AddWork(p, facts, now);
                archived = p.Archived;
            });
            if (added.NewGroup is { } group)
            {
                _collapsed.Add(group.Id);
                SaveCollapsed();
            }
            var problem = pullRequests && facts.PullRequests is null ? "pull requests not read: gh failed or no GitHub remote" : null;
            return new RepoImportResult(facts.Name, created, archived, added.Todo, added.PullRequests, problem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new RepoImportResult(facts.Name, false, false, 0, 0, ex.Message);
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    private void DeleteSelected()
    {
        if (Selected() is not { } s) return;
        var under = s.Node.SelfAndDescendants().Count() - 1;
        var isProject = ReferenceEquals(s.Project, s.Node);
        var what = isProject ? $"the project “{s.Node.Title}”" : $"“{s.Node.Title}”";
        var message = $"Delete {what}{(under > 0 ? $" and the {under} item{(under == 1 ? "" : "s")} under it" : "")}?" +
                      (isProject
                          ? $"\n\nIts file is moved to {Path.Combine(_store.Root, "deleted")}, not erased. To keep it in the history instead, archive it."
                          : "\n\nTo keep it in the history instead, tick it off.");
        if (MessageBox.Show(this, message, "AgentHub - Projects", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        if (isProject)
        {
            try { _store.Delete(s.Project.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, $"Could not delete the project:\n{ex.Message}", "AgentHub - Projects", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _selected = null;
            if (_show == s.Project.Id) _show = ShowActive;
            FillShowCombo();
            StatusText.Text = $"Deleted the project; its file is in {Path.Combine(_store.Root, "deleted")}.";
        }
        else
        {
            var parentId = s.Parent?.Id;
            ChangeNode(s.Project.Id, s.Node.Id, (_, n, parent) => parent?.Children.Remove(n), "Deleted.");
            _selected = parentId is null ? null : (s.Project.Id, parentId);
        }
        Rebuild();
    }

    private void RootList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Selected() is null || e.OriginalSource is DependencyObject d && FindParent<System.Windows.Controls.Primitives.ButtonBase>(d) is not null) return;
        TitleBox.Focus();
        TitleBox.SelectAll();
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null and not T) d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private void RootList_KeyDown(object sender, KeyEventArgs e)
    {
        if (Selected() is not { } s) return;
        switch (e.Key)
        {
            case Key.Space:
                SetDone(s.Project, s.Node, !s.Node.IsDone);
                break;
            case Key.Delete:
                DeleteSelected();
                break;
            case Key.Left when s.Node.Children.Count > 0 && !_collapsed.Contains(s.Node.Id):
            case Key.Right when _collapsed.Contains(s.Node.Id):
                ToggleCollapsed(s.Node);
                break;
            case Key.Enter:
                NewBox.Focus();
                break;
            case Key.F2:
                TitleBox.Focus();
                TitleBox.SelectAll();
                break;
            default:
                return;
        }
        e.Handled = true;
        // Keep the keyboard on the list after a change rebuilt it.
        if (e.Key is Key.Space or Key.Left or Key.Right && RootList.SelectedItem is { } item && RootList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container)
            container.Focus();
    }

    private void CollapseAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var p in _store.Projects) if (p.Children.Count > 0) _collapsed.Add(p.Id);
        SaveCollapsed();
        Rebuild(scrollToNow: true);
    }

    private void ExpandAll_Click(object sender, RoutedEventArgs e)
    {
        _collapsed.Clear();
        SaveCollapsed();
        Rebuild(scrollToNow: true);
    }

    private void Now_Click(object sender, RoutedEventArgs e)
    {
        if (RootList.Items.Count > 0) RootList.ScrollIntoView(RootList.Items[^1]);
    }

    // ---- Which rows are closed, kept between openings --------------------------------------------------------

    private string CollapsedPath => Path.Combine(_store.Root, "view", "collapsed.json");

    private void LoadCollapsed()
    {
        try
        {
            if (File.Exists(CollapsedPath) && JsonSerializer.Deserialize<List<string>>(File.ReadAllText(CollapsedPath)) is { } ids)
                _collapsed.UnionWith(ids);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private void SaveCollapsed()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CollapsedPath)!);
            File.WriteAllText(CollapsedPath, JsonSerializer.Serialize(_collapsed.Order(StringComparer.Ordinal).ToList()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---- Dates ------------------------------------------------------------------------------------------------

    private static string Format(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static readonly string[] DateFormats = ["yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm"];

    /// <summary>A typed date: yyyy-MM-dd with an optional time, else the computer's own date format. Local time.</summary>
    public static bool TryParse(string text, out DateTimeOffset when)
    {
        text = text.Trim();
        if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var exact)
            || DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out exact))
        {
            when = new DateTimeOffset(exact.Year, exact.Month, exact.Day, exact.Hour, exact.Minute, exact.Second, TimeZoneInfo.Local.GetUtcOffset(exact));
            return true;
        }
        when = default;
        return false;
    }

    private static string Short(string text, int max) => text.Length > max ? text[..max] + "…" : text;
}
