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
using Button = System.Windows.Controls.Button;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;

namespace AgentHub;

/// <summary>
/// Every project's to-do list in one place (<see cref="ProjectRoots"/>): each project has its own column, its tasks going
/// down beneath it on the day they started and its sub-tasks under them, each with a tick when done, and the dates run down
/// the left, oldest at the top and now at the bottom. Boxes can be closed to hide what is under them. Projects are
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
    // The details panel starts closed so the tree gets the width; clicking a box or creating one opens it,
    // and ✕, Esc or Enter in the Name box close it again.
    private bool _detailsHidden = true;
    private bool _rebuilding;
    /// <summary>How big the rows are drawn (1 full size), which project states are hidden, and whether the rows follow the
    /// time line (off: each project's tasks packed from the top); all kept in <c>view\view.json</c>.</summary>
    private double _zoom = 1;
    private bool _timeline = true;
    private readonly HashSet<TaskState> _hidden = [];
    private RootLayout _layout = new([], []);

    /// <param name="sources">Where ⬇ Repositories reads from: the registered repositories and how to ask Claude Code.</param>
    public ProjectsWindow(ProjectStore? store = null, ProjectSources? sources = null)
    {
        InitializeComponent();
        Controls.DarkTitleBar.Apply(this);
        Controls.WindowPlacement.KeepOnScreen(this);
        _store = store ?? new ProjectStore();
        _sources = sources ?? new ProjectSources(() => [], "claude", null, null);
        Closed += (_, _) => _import?.Cancel();
        var unreadable = _store.Load();
        LoadCollapsed();
        LoadView();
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

        var options = new RootOptions(_collapsed, IncludeArchived: _show != ShowActive, OnlyProject: _show is ShowActive or ShowAll ? null : _show, HiddenStates: HiddenNow(), Timeline: _timeline);
        ShowStatesButton();
        ShowTimelineButton();
        var across = scroller?.HorizontalOffset ?? 0;
        _layout = ProjectRoots.Build(_store.Projects, options);
        var views = _layout.Rows.Select(r => new RootRowView(r, _layout, this)).ToList();
        RootList.ItemsSource = views;
        var header = ProjectRootRow.Header(_layout, p => Select(p, p));
        header.LayoutTransform = new System.Windows.Media.ScaleTransform(_zoom, _zoom);
        HeaderScroller.Content = header;
        HeaderScroller.Margin = new Thickness(ProjectRootRow.DatesWidth(_layout) * _zoom, 0, 0, 0);
        ProjectRootRow.SetZoom(RootList, _zoom);
        ZoomText.Content = $"{Math.Round(_zoom * 100)}%";
        EmptyHint.Visibility = _store.Projects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_store.Projects.Count > 0 && _layout.Lanes.Count == 0 && _hidden.Count > 0)
            StatusText.Text = "Every project is hidden by its state: tick more under States ▾.";
        _rebuilding = false;

        RootList.UpdateLayout();
        // On the time line "now" is the bottom; without it every project starts at the top.
        if (scrollToNow && views.Count > 0 && _timeline) RootList.ScrollIntoView(views[^1]);
        else if (scrollToNow) scroller?.ScrollToVerticalOffset(0);
        else if (reveal is not null) Reveal(reveal);
        else scroller?.ScrollToVerticalOffset(offset);
        if (reveal is null) scroller?.ScrollToHorizontalOffset(across);

        ShowDetails();
        ShowSummary();
        DrawArrows();
    }

    /// <summary>The arrows between waiting tasks, for the rows as now scrolled.</summary>
    private void DrawArrows()
    {
        if (FindScroller() is not { } s) { Arrows.Show(_layout, 0, 0, RootList.ActualWidth, RootList.ActualHeight); return; }
        Arrows.Show(_layout, s.HorizontalOffset, s.VerticalOffset, s.ViewportWidth, s.ViewportHeight, _zoom);
    }

    /// <summary>Scrolls a node's box into view, down and across.</summary>
    private void Reveal(string nodeId)
    {
        if (_layout.Find(nodeId) is not { } at || RootList.ItemsSource is not IList<RootRowView> views) return;
        RootList.ScrollIntoView(views[at.Row]);
        if (FindScroller() is not { } scroller) return;
        var left = _layout.Lanes.Take(at.Lane).Sum(ProjectRootRow.LaneWidth) * _zoom;
        var width = ProjectRootRow.LaneWidth(_layout.Lanes[at.Lane]) * _zoom;
        var view = scroller.ViewportWidth - ProjectRootRow.DatesWidth(_layout) * _zoom;
        if (left < scroller.HorizontalOffset) scroller.ScrollToHorizontalOffset(left);
        else if (left + width > scroller.HorizontalOffset + view) scroller.ScrollToHorizontalOffset(Math.Max(0, left + width - view));
    }

    private void RootList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        DrawArrows();
        if (e.HorizontalChange == 0 && e.ExtentWidthChange == 0) return;
        ProjectRootRow.SetShift(RootList, e.HorizontalOffset);
        HeaderScroller.ScrollToHorizontalOffset(e.HorizontalOffset);
    }

    private void Timeline_Click(object sender, RoutedEventArgs e)
    {
        _timeline = !_timeline;
        SaveView();
        Rebuild(scrollToNow: _selected is null, reveal: _selected?.Node);
        StatusText.Text = _timeline
            ? "Time line on: each task on the day it started, the dates down the left."
            : "Time line off: each project's tasks packed from the top, whatever their dates.";
    }

    /// <summary>The Time line button shows whether it is on, and ⤓ Now only means something when it is.</summary>
    private void ShowTimelineButton()
    {
        TimelineBtn.Content = _timeline ? "🕒 Time line: on" : "🕒 Time line: off";
        TimelineBtn.ToolTip = _timeline
            ? "On: each task on the day it started, dates down the left. Click to pack every project's tasks at the top instead."
            : "Off: every project's tasks packed from the top, so nothing is pushed down by dates. Click to put them back on the days they started.";
        NowBtn.Visibility = _timeline ? Visibility.Visible : Visibility.Collapsed;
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
        var states = all.Select(_layout.States.Of).ToList();
        var since = DateTimeOffset.Now.AddDays(-30);
        var recent = all.Count(n => n.Done is { } d && d >= since);
        SummaryText.Text = projects.Count == 0
            ? "Each project has its own column. Its tasks go down beneath it, on the day they started, sub-tasks under them. Oldest at the top, now at the bottom."
            : $"{active} project{(active == 1 ? "" : "s")}{(projects.Count > active ? $" (+{projects.Count - active} archived)" : "")} · tasks: "
              + $"{states.Count(s => s == TaskState.Active)} active · {states.Count(s => s == TaskState.Waiting)} dependent · {states.Count(s => s == TaskState.OnHold)} on hold · {recent} done in 30 d";
        SummaryText.ToolTip = SummaryText.Text;
    }

    private void FillShowCombo()
    {
        var keep = _show;
        _rebuilding = true;
        ShowCombo.Items.Clear();
        ShowCombo.Items.Add(new ComboBoxItem { Content = "Active projects", Tag = ShowActive, ToolTip = "Not archived and not on hold" });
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

    public string? SelectedNode => _selected?.Node;

    public void Select(PlanNode project, PlanNode node)
    {
        if (_linking is { } from)
        {
            _linking = null;
            Link(from, node);
            return;
        }
        _selected = (project.Id, node.Id);
        _detailsHidden = false;
        ShowSelection();
        RootList.Focus();
    }

    public void Edit(PlanNode project, PlanNode node)
    {
        Select(project, node);
        TitleBox.Focus();
        TitleBox.SelectAll();
    }

    /// <summary>Marks the selected box in the rows on screen and fills the details panel, without building the rows again.</summary>
    private void ShowSelection()
    {
        foreach (var row in FindAll<ProjectRootRow>(RootList)) row.ShowSelected(_selected?.Node);
        ShowDetails();
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T t) yield return t;
            else foreach (var d in FindAll<T>(child)) yield return d;
        }
    }

    /// <summary>The node before or after the selected one in its project's column.</summary>
    private void Step(int by)
    {
        if (_selected is not { } s || _layout.Find(s.Node) is not { } at) return;
        for (var r = at.Row + by; r >= 0 && r < _layout.Rows.Count; r += by)
            if (_layout.Rows[r].Cells[at.Lane] is { Node: { } node } cell)
            {
                // Stepping with the arrows keeps a closed details panel closed.
                var hidden = _detailsHidden;
                Select(cell.Project, node);
                if (hidden) { _detailsHidden = true; ShowDetails(); }
                Reveal(node.Id);
                return;
            }
    }

    private void ShowDetails()
    {
        var sel = Selected();
        if (sel is null) _selected = null;
        NoSelectionText.Visibility = sel is null ? Visibility.Visible : Visibility.Collapsed;
        DetailsPanel.Visibility = sel is null ? Visibility.Collapsed : Visibility.Visible;
        DetailsCard.Visibility = _detailsHidden ? Visibility.Collapsed : Visibility.Visible;
        DetailsGap.Width = new GridLength(_detailsHidden ? 0 : 12);
        DetailsColumn.Width = new GridLength(_detailsHidden ? 0 : 320);
        ShowAddTarget();
        if (sel is not { } s) return;

        var (project, node, parent) = s;
        var isProject = ReferenceEquals(project, node);
        var state = _layout.States.Of(node);
        KindText.Text = (isProject ? "PROJECT" : parent is not null && !ReferenceEquals(parent, project) ? "SUB-TASK" : "TASK") + " · " + TaskPaint.Name(state).ToUpperInvariant();
        PathText.Text = isProject ? "" : string.Join(" › ", PathTo(project, node.Id).Select(n => n.Title));
        PathText.Visibility = isProject ? Visibility.Collapsed : Visibility.Visible;
        SetText(TitleBox, node.Title);
        SetText(NotesBox, node.Notes ?? "");
        SetText(StartedBox, Format(node.Created));
        DoneCheck.IsChecked = node.IsDone;
        SetText(DoneBox, node.Done is { } d ? Format(d) : "");
        // A task with sub-tasks takes its done date from them.
        DoneBox.IsEnabled = node.IsDone && node.Children.Count == 0;
        ShowWaits(project, node);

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
        var reopened = new List<string>();
        try
        {
            var doneBefore = PlanCascade.DoneIds(_store.Projects);
            found = _store.Change(projectId, p =>
            {
                if (p.Find(nodeId) is not { } f) return;
                found = true;
                change(p, f.Node, f.Parent);
            }) is not null && found;
            // Whatever opened again (an untick, a new sub-task under a complete task) opens the finished tasks that waited on it.
            doneBefore.ExceptWith(PlanCascade.DoneIds(_store.Projects));
            if (found && doneBefore.Count > 0) reopened = PlanCascade.ReopenWaiters(_store, doneBefore);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not save the project:\n{ex.Message}", "AgentHub - Projects", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!found) StatusText.Text = "That item is gone: it was removed elsewhere. Showing the projects as they are now.";
        else if (status is not null) StatusText.Text = status;
        if (reopened.Count > 0)
            StatusText.Text += $" Opened again, as {(reopened.Count == 1 ? "it waited" : "they waited")} on it: {string.Join(", ", reopened.Take(4).Select(t => $"“{Short(t, 40)}”"))}{(reopened.Count > 4 ? $" and {reopened.Count - 4} more" : "")}.";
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
        var under = node.SelfAndDescendants().Skip(1).Count(n => !n.IsDone);
        ChangeNode(project.Id, node.Id, (_, n, _) =>
            {
                if (done) PlanStates.Finish(n, PlanNode.Now());
                else PlanStates.Reopen(n);
            },
            done ? $"Ticked off “{Short(node.Title, 50)}”{(under > 0 ? $" and the {under} open under it" : "")}."
                 : $"“{Short(node.Title, 50)}” is open again, and so is every task above it.");
        Rebuild();
    }

    // ---- Waiting --------------------------------------------------------------------------------------------

    /// <summary>The node that waits on the next box clicked (Waits on…), or null.</summary>
    private (string Project, string Node)? _linking;

    public void StartLink(PlanNode project, PlanNode node)
    {
        _selected = (project.Id, node.Id);
        ShowSelection();
        _linking = (project.Id, node.Id);
        StatusText.Text = $"Click the task “{Short(node.Title, 50)}” waits on. Esc cancels.";
        RootList.Focus();
    }

    private void Link((string Project, string Node) from, PlanNode to)
    {
        if (_store.Get(from.Project)?.Find(from.Node)?.Node is not { } source) { Rebuild(); return; }
        if (_layout.States.CannotLink(source, to) is { } why)
        {
            StatusText.Text = why;
            return;
        }
        ChangeNode(from.Project, from.Node, (_, n, _) => (n.WaitsOn ??= []).Add(to.Id),
            $"“{Short(source.Title, 40)}” waits on “{Short(to.Title, 40)}”{(to.IsDone ? ", which is already complete" : ": red until that one is complete")}.");
        _selected = from;
        Rebuild();
    }

    public void SetWaiting(PlanNode project, PlanNode node, bool waiting)
    {
        ChangeNode(project.Id, node.Id, (_, n, _) => n.Waiting = waiting,
            waiting ? $"“{Short(node.Title, 50)}” is waiting on something else." : $"“{Short(node.Title, 50)}” is no longer waiting on something else.");
        Rebuild();
    }

    public void SetOnHold(PlanNode project, PlanNode node, bool onHold)
    {
        if (node.IsDone && onHold) { StatusText.Text = "A complete task cannot go on hold: untick it first."; return; }
        ChangeNode(project.Id, node.Id, (_, n, _) => n.OnHold = onHold,
            onHold ? $"“{Short(node.Title, 50)}” is on hold, with everything open under it. H takes it off hold." : $"“{Short(node.Title, 50)}” is off hold.");
        Rebuild();
    }

    private void HoldCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is { } s) SetOnHold(s.Project, s.Node, HoldCheck.IsChecked == true);
    }

    public void ClearWaits(PlanNode project, PlanNode node)
    {
        ChangeNode(project.Id, node.Id, (_, n, _) => { n.Waiting = false; n.WaitsOn = null; }, $"“{Short(node.Title, 50)}” no longer waits.");
        Rebuild();
    }

    private void Unlink(PlanNode project, PlanNode node, string targetId)
    {
        ChangeNode(project.Id, node.Id, (_, n, _) =>
        {
            n.WaitsOn?.RemoveAll(id => id == targetId);
            if (n.WaitsOn is { Count: 0 }) n.WaitsOn = null;
        }, "Link removed.");
        Rebuild();
    }

    /// <summary>The details panel's Waits on: the hand-set wait and one line per link, each with ✕ to remove it.</summary>
    private void ShowWaits(PlanNode project, PlanNode node)
    {
        WaitingCheck.IsChecked = node.Waiting;
        HoldCheck.IsChecked = node.OnHold;
        HoldCheck.IsEnabled = !node.IsDone;
        WaitsOnList.Children.Clear();
        foreach (var target in _layout.States.Targets(node))
        {
            var where = _layout.States.ProjectOf(target) is { } p && p.Id != project.Id ? $" ({Short(p.Title, 24)})" : "";
            var remove = new Button { Content = "✕", Padding = new Thickness(6, 1, 6, 1), FontSize = 10, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove this link" };
            remove.Click += (_, _) => Unlink(project, node, target.Id);
            System.Windows.Automation.AutomationProperties.SetName(remove, "Remove link to " + target.Title);
            var text = new TextBlock
            {
                Text = (target.IsDone ? "✓ " : "⇠ ") + Short(target.Title, 44) + where, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                Foreground = target.IsDone ? TaskPaint.ArrowDone : TaskPaint.ArrowOpen, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = target.Title + (target.IsDone ? "\nComplete: no longer holds it up" : "\nNot complete yet: holds it up"), Cursor = Cursors.Hand,
            };
            text.MouseLeftButtonDown += (_, e) =>
            {
                if (_layout.States.ProjectOf(target) is { } tp) { Select(tp, target); Reveal(target.Id); }
                e.Handled = true;
            };
            var line = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(remove, Dock.Right);
            line.Children.Add(remove);
            line.Children.Add(text);
            WaitsOnList.Children.Add(line);
        }
    }

    private void WaitingCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is { } s) SetWaiting(s.Project, s.Node, WaitingCheck.IsChecked == true);
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is { } s) StartLink(s.Project, s.Node);
    }

    /// <summary>Adds a new task under the node and selects it, so the details panel shows the new task (blank notes),
    /// not the one it went under, with its name ready to type over.</summary>
    public void AddUnder(PlanNode project, PlanNode node)
    {
        var title = ReferenceEquals(project, node) ? "New task" : "New sub-task";
        PlanNode? added = null;
        if (!ChangeNode(project.Id, node.Id, (_, n, _) => added = n.AddChild(title)) || added is null) { Rebuild(); return; }
        _collapsed.Remove(node.Id);
        SaveCollapsed();
        _selected = (project.Id, added.Id);
        _detailsHidden = false;
        StatusText.Text = $"Added a {title.ToLowerInvariant()} under “{Short(node.Title, 40)}”. Type its name, then Enter.";
        Rebuild(reveal: added.Id);
        TitleBox.Focus();
        TitleBox.SelectAll();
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
        _detailsHidden = false;
        ShowSelection();
        NewBox.Focus();
    }

    private void AddChild_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is { } s) AddUnder(s.Project, s.Node);
    }

    private void CommitOnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Commit((TextBox)sender);
    }

    /// <summary>Enter saves the name and closes the details panel (a new task's name is typed, then done);
    /// the keyboard goes back to the tree, where arrows, Space and the rest act on the task.</summary>
    private void TitleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Commit(TitleBox);
        HideDetails();
    }

    private void CloseDetails_Click(object sender, RoutedEventArgs e) => HideDetails();

    /// <summary>Closes the details panel and gives the keyboard back to the tree.</summary>
    private void HideDetails()
    {
        _detailsHidden = true;
        ShowDetails();
        RootList.Focus();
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

    private void RootList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _linking is not null)
        {
            _linking = null;
            StatusText.Text = "Not linked.";
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && !_detailsHidden)
        {
            HideDetails();
            e.Handled = true;
            return;
        }
        if (Selected() is not { } s) return;
        switch (e.Key)
        {
            case Key.H:
                SetOnHold(s.Project, s.Node, !s.Node.OnHold);
                break;
            case Key.W:
                StartLink(s.Project, s.Node);
                break;
            case Key.Up:
                Step(-1);
                break;
            case Key.Down:
                Step(1);
                break;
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
                _detailsHidden = false;
                ShowDetails();
                TitleBox.Focus();
                TitleBox.SelectAll();
                break;
            default:
                return;
        }
        e.Handled = true;
        // Keep the keyboard on the list after a change rebuilt it.
        if (e.Key is Key.Space or Key.Left or Key.Right) RootList.Focus();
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

    // ---- Dragging a task: up and down for when, sideways for its level and project ------------------------------

    /// <summary>The dragged node, where it is now, and where it would land; null when the drag is not one of ours or cannot land there.</summary>
    private (PlanNode Project, PlanNode Node, PlanNode? Parent, int FromRow, int Row, int Lane, DropPlan Plan)? DragTarget(DragEventArgs e)
    {
        if (e.Data.GetData(ProjectRootRow.DragFormat) is not string key || key.Split('|') is not [var projectId, var nodeId, var grab]) return null;
        if (_store.Get(projectId) is not { } project || project.Find(nodeId) is not { } found || _layout.Find(nodeId) is not { } at) return null;
        if (FindScroller() is not { } scroller || _layout.Rows.Count == 0) return null;
        var mouse = e.GetPosition(RootList);
        var row = Math.Clamp((int)Math.Floor((scroller.VerticalOffset + mouse.Y) / (ProjectRootRow.RowHeight * _zoom)), 0, _layout.Rows.Count - 1);
        // Across: the column under the mouse, and the level where the box's left edge now is.
        var x = (scroller.HorizontalOffset + mouse.X) / _zoom;
        var lane = 0;
        var laneX = ProjectRootRow.DatesWidth(_layout);
        while (lane < _layout.Lanes.Count - 1 && x > laneX + ProjectRootRow.LaneWidth(_layout.Lanes[lane]))
            laneX += ProjectRootRow.LaneWidth(_layout.Lanes[lane++]);
        var left = x - double.Parse(grab, CultureInfo.InvariantCulture) - laneX;
        var depth = (int)Math.Round((left - ProjectRootRow.BoxLeft(0)) / RootGutter.ColumnWidth);
        if (PlanDrops.Plan(_layout, found.Node, at.Row, row, lane, depth) is not { } plan) return null;
        return (project, found.Node, found.Parent, at.Row, row, lane, plan);
    }

    private void RootList_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        // Near the top or bottom edge the list scrolls, so a box can travel further than the screen.
        if (FindScroller() is { } scroller)
        {
            var y = e.GetPosition(RootList).Y;
            if (y < 30) scroller.ScrollToVerticalOffset(scroller.VerticalOffset - 12);
            else if (y > scroller.ViewportHeight - 30) scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 12);
        }
        if (DragTarget(e) is not { } t)
        {
            e.Effects = DragDropEffects.None;
            Arrows.ShowDrop(null);
            return;
        }
        e.Effects = DragDropEffects.Move;
        if (Unchanged(t))
        {
            Arrows.ShowDrop(null);
            return;
        }
        var where = ReferenceEquals(t.Plan.Parent, t.Plan.Project) ? $"in “{Short(t.Plan.Project.Title, 30)}”" : $"under “{Short(t.Plan.Parent.Title, 30)}”";
        Arrows.ShowDrop((t.Row, t.Lane, t.Plan.Depth, $"{where} · {Format(t.Plan.Start)}"));
    }

    /// <summary>Same parent, same start, and already just before the sibling it would go before: nothing to do.</summary>
    private static bool Unchanged((PlanNode Project, PlanNode Node, PlanNode? Parent, int FromRow, int Row, int Lane, DropPlan Plan) t)
    {
        if (t.Plan.Parent.Id != t.Parent?.Id || t.Plan.Start != t.Node.Created) return false;
        var order = ProjectRoots.Ordered(t.Plan.Parent).ToList();
        var at = order.FindIndex(n => n.Id == t.Node.Id);
        return (at + 1 < order.Count ? order[at + 1].Id : null) == t.Plan.Before?.Id;
    }

    private void RootList_DragLeave(object sender, DragEventArgs e) => Arrows.ShowDrop(null);

    private void RootList_Drop(object sender, DragEventArgs e)
    {
        Arrows.ShowDrop(null);
        e.Handled = true;
        if (DragTarget(e) is not { } t || Unchanged(t)) return;
        var plan = t.Plan;
        var moved = t.Node.Id;
        var under = t.Node.SelfAndDescendants().Count() - 1;
        var sameParent = plan.Parent.Id == t.Parent?.Id;
        DateTimeOffset got = default;
        if (sameParent)
            ChangeNode(t.Project.Id, moved, (_, n, parent) =>
            {
                if (parent is not null) plan.Place(parent, n);
                got = PlanMoves.Move(n, parent, plan.Start);
            });
        else if (plan.Project.Id == t.Project.Id)
            ChangeNode(t.Project.Id, moved, (p, n, parent) =>
            {
                if (p.Find(plan.Parent.Id)?.Node is not { } newParent || n.Find(newParent.Id) is not null) return;
                parent?.Children.Remove(n);
                plan.Place(newParent, n);
                got = PlanMoves.Move(n, newParent, plan.Start);
            });
        else if (!MoveToProject(t.Project, t.Node, plan, out got)) return;
        _collapsed.Remove(plan.Parent.Id);
        SaveCollapsed();
        var where = ReferenceEquals(plan.Parent, plan.Project) ? $"a task of “{Short(plan.Project.Title, 40)}”" : $"under “{Short(plan.Parent.Title, 40)}”";
        StatusText.Text = $"“{Short(t.Node.Title, 50)}” is now {where}, starting {Format(got)}"
                          + (under > 0 ? $", with the {under} under it" : "") + "." + (StatusText.Text.Contains("Opened again") ? " " + StatusText.Text[StatusText.Text.IndexOf("Opened again", StringComparison.Ordinal)..] : "");
        _selected = (plan.Project.Id, moved);
        Rebuild(reveal: moved);
    }

    /// <summary>Moves a task, with everything under it, into another project: added there first, then taken out of its own, so a failure never loses it.</summary>
    private bool MoveToProject(PlanNode from, PlanNode node, DropPlan plan, out DateTimeOffset got)
    {
        DateTimeOffset start = default;
        var added = false;
        StatusText.Text = "";
        try
        {
            var doneBefore = PlanCascade.DoneIds(_store.Projects);
            _store.Change(plan.Project.Id, p =>
            {
                if (p.Find(plan.Parent.Id)?.Node is not { } newParent || p.Find(node.Id) is not null) return;
                plan.Place(newParent, node);
                start = PlanMoves.Move(node, newParent, plan.Start);
                added = true;
            });
            if (added)
                _store.Change(from.Id, p =>
                {
                    if (p.Find(node.Id) is { Parent: { } parent } found) parent.Children.Remove(found.Node);
                });
            doneBefore.ExceptWith(PlanCascade.DoneIds(_store.Projects));
            if (doneBefore.Count > 0 && PlanCascade.ReopenWaiters(_store, doneBefore) is { Count: > 0 } reopened)
                StatusText.Text = "Opened again, as they waited on it: " + string.Join(", ", reopened.Take(4).Select(r => $"“{Short(r, 40)}”")) + ".";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not move the task:\n{ex.Message}", "AgentHub - Projects", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        got = start;
        return added;
    }

    // ---- Zoom and which project states show, kept between openings -------------------------------------------

    /// <summary>Zoom steps: down to a fifth, where a year of boxes reads as bands of colour.</summary>
    private static readonly double[] ZoomSteps = [0.2, 0.3, 0.4, 0.5, 0.67, 0.8, 1, 1.25, 1.5];

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomBy(-1);
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ZoomBy(1);
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => ZoomTo(1);

    private void ZoomBy(int steps, Point? anchor = null)
    {
        var i = Array.FindIndex(ZoomSteps, z => z >= _zoom - 0.001);
        if (i < 0) i = ZoomSteps.Length - 1;
        ZoomTo(ZoomSteps[Math.Clamp(i + steps, 0, ZoomSteps.Length - 1)], anchor);
    }

    /// <summary>Changes the zoom, keeping the spot under <paramref name="anchor"/> (the mouse; the middle of the list by default) where it was.</summary>
    private void ZoomTo(double zoom, Point? anchor = null)
    {
        if (Math.Abs(zoom - _zoom) < 0.001) return;
        var scroller = FindScroller();
        var at = anchor ?? new Point((scroller?.ViewportWidth ?? 0) / 2, (scroller?.ViewportHeight ?? 0) / 2);
        var ratio = zoom / _zoom;
        var x = ((scroller?.HorizontalOffset ?? 0) + at.X) * ratio - at.X;
        var y = ((scroller?.VerticalOffset ?? 0) + at.Y) * ratio - at.Y;
        _zoom = zoom;
        SaveView();
        Rebuild();
        if (scroller is null) return;
        scroller.ScrollToHorizontalOffset(Math.Max(0, x));
        scroller.ScrollToVerticalOffset(Math.Max(0, y));
        StatusText.Text = $"Zoom {Math.Round(zoom * 100)}%. Ctrl + mouse wheel zooms, Ctrl + 0 goes back to full size.";
    }

    private void RootList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        e.Handled = true;
        ZoomBy(e.Delta > 0 ? 1 : -1, e.GetPosition(RootList));
    }

    /// <summary>Ctrl + −, Ctrl + + (or =), Ctrl + 0. True when the key was a zoom key.</summary>
    private bool ZoomKey(Key key)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return false;
        switch (key)
        {
            case Key.OemMinus or Key.Subtract: ZoomBy(-1); return true;
            case Key.OemPlus or Key.Add: ZoomBy(1); return true;
            case Key.D0 or Key.NumPad0: ZoomTo(1); return true;
            default: return false;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ZoomKey(e.Key)) e.Handled = true;
    }

    private void States_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = StatesBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var state in new[] { TaskState.Active, TaskState.Waiting, TaskState.OnHold, TaskState.Complete })
        {
            var item = new MenuItem
            {
                Header = $"Projects {TaskPaint.Name(state)}", IsCheckable = true, IsChecked = !HiddenNow().Contains(state), StaysOpenOnClick = true,
                IsEnabled = !(state == TaskState.OnHold && _show == ShowActive),
                ToolTip = state == TaskState.OnHold && _show == ShowActive ? "Active projects leaves out the ones on hold: pick All projects under Show to see them" : null,
                Icon = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = TaskPaint.Fill(state) },
            };
            item.Click += (_, _) =>
            {
                if (item.IsChecked) _hidden.Remove(state);
                else _hidden.Add(state);
                SaveView();
                ShowStatesButton();
                Rebuild();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>The States button says when some states are hidden.</summary>
    private void ShowStatesButton()
    {
        var hidden = HiddenNow();
        StatesBtn.Content = hidden.Count == 0 ? "States ▾" : $"States ({4 - hidden.Count} of 4) ▾";
        StatesBtn.ToolTip = hidden.Count == 0
            ? "Which projects to show by their state: hide the ones on hold, complete, and so on"
            : "Hidden: projects " + string.Join(", ", hidden.Order().Select(TaskPaint.Name)) + ". Picking one project under Show shows it whatever its state.";
    }

    /// <summary>The project states left out now: those unticked under States, and on hold too under Active projects (on hold is not active).</summary>
    private HashSet<TaskState> HiddenNow()
    {
        var hidden = new HashSet<TaskState>(_hidden);
        if (_show == ShowActive) hidden.Add(TaskState.OnHold);
        return hidden;
    }

    private string ViewPath => Path.Combine(_store.Root, "view", "view.json");

    private sealed record ViewSettings(double Zoom, List<string> HiddenStates, bool Timeline = true);

    private void LoadView()
    {
        try
        {
            if (File.Exists(ViewPath) && JsonSerializer.Deserialize<ViewSettings>(File.ReadAllText(ViewPath)) is { } v)
            {
                _zoom = ZoomSteps.MinBy(z => Math.Abs(z - v.Zoom));
                _timeline = v.Timeline;
                foreach (var name in v.HiddenStates ?? [])
                    if (Enum.TryParse<TaskState>(name, out var s)) _hidden.Add(s);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        ShowStatesButton();
    }

    private void SaveView()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ViewPath)!);
            File.WriteAllText(ViewPath, JsonSerializer.Serialize(new ViewSettings(_zoom, _hidden.Order().Select(s => s.ToString()).ToList(), _timeline)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
