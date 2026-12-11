using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AgentHub.Services.Help;
using AgentHub.Services.Orchestrator;
using Xunit;

namespace AgentHub.Tests;

/// <summary>
/// 💾 Save in the Advanced templates window saves what the owner sees, after the Template helper changed it (owner,
/// 2026-12-11: "the agent should interact with the template the user is seeing and then when the user hit save that is
/// the one that is being saved. Last time it was lost"). The real window, never shown; the helper is a script standing in
/// for Claude Code (AGENTHUB_TEMPLATE_HELPER_COMMAND) that records what it was sent and replies with a set change.
/// </summary>
public sealed class TemplateSaveFlowTests : IDisposable
{
    private readonly string _root = Path.Combine(@"C:\data\agenthub\tests", "save flow " + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _project;
    private static volatile string _step = "start";
    private readonly string _helper;

    public TemplateSaveFlowTests()
    {
        _project = Path.Combine(_root, "project with spaces");
        _helper = Path.Combine(_root, "helper");
        Directory.CreateDirectory(_project);
        Directory.CreateDirectory(_helper);
        File.WriteAllText(Path.Combine(_helper, "helper.cmd"), "@echo off\r\nfindstr \"^\" > \"%~dp0request.txt\"\r\ntype \"%~dp0reply.json\"\r\n");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AGENTHUB_TEMPLATE_HELPER_COMMAND", null);
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [RenderWindowFact]
    public void Save_keeps_the_owners_edits_and_the_helpers_change() => OnSta(() =>
    {
        var store = new AdvancedTemplateStore(_project);
        var example = AdvancedTemplate.StagedBuildExample();
        // Off the window's thread: blocking on it here would deadlock (its continuation waits for this thread).
        Task.Run(() => store.SaveAsync(example)).GetAwaiter().GetResult();
        var id = example.Id;

        // The crab's frames are resources of AgentHub, not of the test runner.
        // (Under a test runner WPF has already taken the runner's assembly, and its setter refuses a second value.)
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, typeof(App).Assembly);
        _step = "creating the window";
        var app = new App();
        app.InitializeComponent();
        var window = new AdvancedTemplatesWindow(_project);
        Call(window, "Reload", id, true);

        // 🗑 Delete sits beside ✏ Edit while not editing (owner, 2026-12-11: "I cannot see a delete button anywhere").
        Assert.Equal(Visibility.Visible, ((FrameworkElement)Field(window, "DeleteTemplateBtn")!).Visibility);
        RenderTo(window, "templates-window.png");

        // Not editing: the helper changes the saved template; it opens as a draft, and Save saves exactly that.
        var first = store.Read(id);
        first.Description = "helper, from the saved file";
        Reply(first);
        _step = "asking the helper (not editing)";
        Ask(window, "Describe it");
        _step = "first save";
        Assert.Equal("helper, from the saved file", Draft(window).Description);
        Save(window, store, id);
        Assert.Equal("helper, from the saved file", store.Read(id).Description);
        Assert.False(store.HasDraft(id));

        // Editing: the owner renames it (not yet written: the 600 ms timer has not fired), then asks the helper.
        Call(window, "Reload", id, true);
        _step = "owner editing";
        Call(window, "StartEditing");
        Draft(window).Name = "Renamed by the owner";
        Call(window, "DraftChanged", true);

        var changed = Draft(window).Clone();
        changed.Stages[0].Steps.Add(new TemplateStep { Id = "review-added", Kind = StepKind.Instruct, Title = "Review", Text = "Review the build." });
        Reply(changed);
        _step = "asking the helper (editing)";
        Ask(window, "Add a review step");
        _step = "checking the helper's change";

        // The helper was given what the owner saw, rename included.
        var request = File.ReadAllText(Path.Combine(_helper, "request.txt"));
        Assert.Contains("Renamed by the owner", request);
        Assert.Contains("the draft waiting to be saved", request);

        // The editor shows the helper's version, and the draft on disk is the same.
        var shown = Draft(window);
        Assert.Equal("Renamed by the owner", shown.Name);
        Assert.Contains(shown.AllSteps, s => s.Id == "review-added");
        Assert.Equal(shown.Serialize(), store.ReadDraft(id)!.Serialize());

        // The owner changes it again and saves at once, before the draft timer writes it.
        _step = "second save";
        shown.Description = "owner, after the helper";
        Call(window, "DraftChanged", false);
        Save(window, store, id);

        var saved = store.Read(id);
        Assert.Equal("Renamed by the owner", saved.Name);
        Assert.Equal("owner, after the helper", saved.Description);
        Assert.Contains(saved.AllSteps, s => s.Id == "review-added");
        Assert.False(store.HasDraft(id));
        Assert.Null(Field(window, "_draft"));
        _step = "closing";
        window.Close();
    });

    private void Reply(AdvancedTemplate template)
    {
        var output = new
        {
            type = "result",
            is_error = false,
            structured_output = new { answer = "Done.", suggestions = Array.Empty<string>(), action = "change", template = JsonDocument.Parse(template.Serialize()).RootElement },
        };
        File.WriteAllText(Path.Combine(_helper, "reply.json"), JsonSerializer.Serialize(output));
        Environment.SetEnvironmentVariable("AGENTHUB_TEMPLATE_HELPER_COMMAND", Path.Combine(_helper, "helper.cmd"));
    }

    private static void Ask(AdvancedTemplatesWindow window, string question)
    {
        var task = (Task<HelpAnswer>)Call(window, "AnswerAsync", (IReadOnlyList<HelpTurn>)[], question, null, CancellationToken.None)!;
        PumpUntil(() => task.IsCompleted);
        var answer = task.GetAwaiter().GetResult();
        Assert.DoesNotContain("did not write", answer.Answer);
    }

    /// <summary>💾 Save as the button does it. Something changed on disk would put up a question; it must not.</summary>
    private static void Save(AdvancedTemplatesWindow window, AdvancedTemplateStore store, string id)
    {
        Assert.Null(Call(window, "ChangedOnDisk", id));
        var before = File.GetLastWriteTimeUtc(store.PathFor(id));
        Call(window, "SaveDraft_Click", window, new RoutedEventArgs());
        PumpUntil(() => Field(window, "_draft") is null && !store.HasDraft(id) && File.GetLastWriteTimeUtc(store.PathFor(id)) != before);
    }

    /// <summary>The window's content drawn off screen, saved under <c>AGENTHUB_RENDER_DIR</c> when set.</summary>
    private static void RenderTo(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("AGENTHUB_RENDER_DIR") is not { Length: > 0 } dir) return;
        var content = (FrameworkElement)window.Content;
        var size = new Size(1280, 800);
        content.Measure(size);
        content.Arrange(new Rect(size));
        content.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(1280, 800, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var back = new System.Windows.Shapes.Rectangle { Width = 1280, Height = 800, Fill = window.Background };
        back.Measure(size); back.Arrange(new Rect(size));
        bitmap.Render(back);
        bitmap.Render(content);
        Directory.CreateDirectory(dir);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(dir, name));
        png.Save(file);
    }

    private static AdvancedTemplate Draft(AdvancedTemplatesWindow window) => (AdvancedTemplate)(Field(window, "_draft") ?? throw new InvalidOperationException("Not editing."));

    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

    private static object? Call(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(target, args);

    /// <summary>Runs the window's dispatcher until <paramref name="done"/>, for at most 20 seconds.</summary>
    private static void PumpUntil(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(25), DispatcherPriority.Background, (_, _) =>
        {
            if (done() || DateTime.UtcNow > until) frame.Continue = false;
        }, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Assert.True(done(), "Timed out waiting for the window.");
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            // As in the app: awaits in the window come back to its thread.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try { action(); }
            catch (TargetInvocationException ex) when (ex.InnerException is not null) { failure = ex.InnerException; }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true; // a hung window thread must not keep the test run alive
        thread.Start();
        // A watchdog: a hang (a question box put up, a deadlock) fails the test with where it was, instead of stalling the run.
        if (!thread.Join(TimeSpan.FromSeconds(60))) throw new TimeoutException("The test hung after: " + _step);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
