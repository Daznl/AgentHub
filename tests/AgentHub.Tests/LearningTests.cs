using System.IO;
using AgentHub.Services;
using AgentHub.Services.Learning;
using AgentHub.Services.Orchestrator;
using Xunit;
using ScriptedBrain = AgentHub.Tests.TemplateRunTests.ScriptedBrain;
using ScriptedWorker = AgentHub.Tests.TemplateRunTests.ScriptedWorker;

namespace AgentHub.Tests;

/// <summary>The Learning record: every stop of a run written, safe to publish, and the lessons read back.</summary>
public class LearningTests : IDisposable
{
    // A folder with spaces, as the owner's are.
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AgentHub Learning " + Guid.NewGuid().ToString("n")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch { }
    }

    // ---- Redaction: the repository is public ----

    [Theory]
    [InlineData("tenant 0db5d73a-d327-4c5b-95c7-ba1234567890 refused", "tenant <id> refused")]
    [InlineData("sign in as cloudadmin-dwb first", "sign in as <admin account> first")]
    [InlineData("open https://login.microsoft.com/device and enter PBEEVRZF9", "open <url> and enter <code>")]
    [InlineData("mail daniel.someone@example.com.au now", "mail <email> now")]
    [InlineData(@"pictures in C:\Users\daniel.wallis-barker\shots", @"pictures in C:\Users\<user>\shots")]
    [InlineData("see /c/Users/someone/data", "see /c/Users/<user>/data")]
    [InlineData("dev at nice-stone-033cbd600.8.azurestaticapps.net works", "dev at <host> works")]
    [InlineData("key AbC123dEf456GhI789jKl012MnO345pQr678", "key <secret>")]
    public void Redact_takes_out_what_must_not_be_published(string text, string expected) =>
        Assert.Equal(expected, LearningText.Redact(text));

    [Theory]
    [InlineData("run 20261211-160800-emerging-risk-hands-off-u-to-3 at step u2-build")]
    [InlineData("commit 6592243 and c852317e5a1f0b2c3d4e5f60718293a4b5c6d7e8 merged; read docs/build-plan.md")]
    [InlineData("run scripts/admin-login.ps1; error AADSTS65001; PR #43")]
    public void Redact_keeps_what_says_what_happened(string text) => Assert.Equal(text, LearningText.Redact(text));

    [Fact]
    public void A_record_file_reads_back_as_written()
    {
        var text = LearningText.Format([new("id", "L01"), new("resumed", ""), new("applies", "planning, running")], "Body\nline two");
        var (header, body) = LearningText.Parse(text + "\n");
        Assert.Equal("L01", header["id"]);
        Assert.Equal("", header["resumed"]);
        Assert.Equal("planning, running", header["APPLIES"]);
        Assert.Equal("Body\nline two", body);
        Assert.Equal("open", LearningText.Parse("---\nstatus: open            # open | fixed\n---\n").Header["status"]);
    }

    // ---- Stops and runs, written as the run moves ----

    private static PaneOrchestrator Attach(ScriptedWorker worker, ScriptedBrain brain) =>
        new(worker, brain, "Staged build", advanced: TemplateRunTests.StagedBuild())
        { TurnSettle = TimeSpan.Zero, StopDelay = TimeSpan.Zero, StartupDelay = TimeSpan.Zero, LoopInterval = TimeSpan.FromMilliseconds(20) };

    private static RunRecord NewRecord(RunStore store)
    {
        var template = TemplateRunTests.StagedBuild();
        var now = DateTimeOffset.Now;
        return new RunRecord
        {
            Id = store.NewId(template.Name, now), Project = @"C:\Users\someone\My Project", TemplateId = "staged-build",
            TemplateName = template.Name, Template = template.Serialize(), StartedAt = now, Pane = "Terminal 1",
        };
    }

    [Fact]
    public async Task A_pause_is_written_as_a_stop_closed_when_the_run_goes_on_and_the_run_summed_up_when_taken_off()
    {
        var store = new RunStore(Path.Combine(_root, "runs"));
        var learning = new LearningStore(Path.Combine(_root, "Learning"));
        var worker = new ScriptedWorker();
        using var o = Attach(worker, new ScriptedBrain());
        var recorder = new RunRecorder(store, o, NewRecord(store), learning);
        var id = recorder.Record.Id;
        var stops = Path.Combine(learning.Root, "stops", id);

        await o.GoAsync();
        worker.EndTurn("Branch created.");
        await TemplateRunTests.Until(() => o.Run!.Current?.Step.Id == "s1-build");
        Assert.False(Directory.Exists(stops)); // running: nothing to learn yet

        o.PauseRun();
        var open = learning.OpenStopOf(id);
        Assert.NotNull(open);
        var (header, _) = LearningText.Parse(File.ReadAllText(open!));
        Assert.Equal(id, header["run"]);
        Assert.Equal("my project", header["project"]); // the folder name only, never the user's path
        Assert.Equal("s1-build", header["step"]);
        Assert.Equal("owner", header["cause"]);
        Assert.Equal("", header["resumed"]);

        await o.GoAsync();
        await TemplateRunTests.Until(() => learning.OpenStopOf(id) is null);
        header = LearningText.Parse(File.ReadAllText(open!)).Header;
        Assert.NotEqual("", header["resumed"]);
        Assert.Equal("0", header["waited-minutes"]);
        Assert.Single(Directory.GetFiles(stops)); // one stop, closed, not a second one

        recorder.Close("AgentHub was closed.");
        var run = LearningText.Parse(File.ReadAllText(Path.Combine(learning.Root, "runs", id + ".md"))).Header;
        Assert.Equal("paused", run["state"]);
        Assert.Equal("1", run["stops"]);
        Assert.Equal("10", run["steps"]);
        Assert.Null(recorder.LearningError);
    }

    [Fact]
    public void A_stop_keeps_the_reason_without_secrets_and_a_saved_run_closes_the_stop_it_left_open()
    {
        var learning = new LearningStore(_root);
        var record = new RunRecord
        {
            Id = "20261216-090000-x", Project = @"C:\Projects\Newsfeed\", State = RunState.Paused, Cause = PauseCause.Escalation,
            CurrentStepId = "p3-read", Reason = "Sign in as cloudadmin-dwb with code JMMKKGD86 on tenant 0db5d73a-d327-4c5b-95c7-ba1234567890.",
        };
        var path = learning.OpenStop(record, new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.FromHours(8)));
        var text = File.ReadAllText(path);
        Assert.Contains("Sign in as <admin account> with code <code> on tenant <id>.", text);
        Assert.Contains("project: newsfeed", text);
        Assert.Contains("cause: escalation", text);
        Assert.EndsWith("20261216-090000-p3-read.md", path);

        Assert.Equal(path, learning.OpenStopOf(record.Id)); // found again by a later AgentHub
        learning.CloseStop(path, new DateTimeOffset(2026, 12, 16, 9, 48, 0, TimeSpan.FromHours(8)));
        Assert.Contains("waited-minutes: 48", File.ReadAllText(path));
        Assert.Null(learning.OpenStopOf(record.Id));
    }

    // ---- The lessons in this repository ----

    [Fact]
    public void The_repositorys_own_lessons_read_with_their_uses()
    {
        var repo = AgentHubRepository.Stamped(typeof(AgentHubRepository).Assembly)!;
        var lessons = new LearningStore(Path.Combine(repo, "Learning")).Lessons();
        Assert.True(lessons.Count >= 12);
        var access = Assert.Single(lessons, l => l.Id == "L01");
        Assert.True(access.IsOpen);
        Assert.True(access.AppliesTo("before-go"));
        Assert.Contains("Check before Go", access.Body);
        Assert.False(Assert.Single(lessons, l => l.Id == "L05").IsOpen);
        Assert.All(lessons, l => Assert.False(string.IsNullOrWhiteSpace(l.Title)));
    }

    // ---- Foresight: the lessons in the prompts ----

    private static readonly Lesson[] Sample =
    [
        new("L01", "Access expires", "open", ["before-go"], "Check the sign-in."),
        new("L03", "Gates at night", "open", ["planning", "running"], "Gates at stage ends."),
        new("L05", "Owner talks to worker", "fixed", ["running"], "Built in."),
        new("L11", "Ambiguous answer", "open", ["running"], "Ask again."),
    ];

    [Fact]
    public void The_orchestrator_is_given_the_open_lessons_about_running_only()
    {
        var prompt = PaneOrchestrator.SystemPrompt(@"C:\p\My App", "Terminal 2", null, lessons: Sample);
        Assert.Contains("===== LESSONS FROM PAST RUNS =====", prompt);
        Assert.Contains("L03: Gates at night", prompt);
        Assert.Contains("L11: Ambiguous answer", prompt);
        Assert.DoesNotContain("L05", prompt); // fixed: built into AgentHub
        Assert.DoesNotContain("L01", prompt); // before Go: the helper's business
        Assert.DoesNotContain("LESSONS FROM PAST RUNS", PaneOrchestrator.SystemPrompt(@"C:\p\My App", "Terminal 2", null));
    }

    [Fact]
    public void The_template_helper_is_told_to_start_with_a_check_stage_built_from_the_planning_lessons()
    {
        var lessons = LearningGuide.PlanningSection(Sample);
        Assert.Contains("Check before Go", lessons);
        Assert.Contains("decision sweep", lessons);
        Assert.Contains("## L01: Access expires (before-go)", lessons);
        Assert.Contains("## L03: Gates at night", lessons);
        Assert.DoesNotContain("L11", lessons);
        Assert.DoesNotContain("L05", lessons);

        var prompt = TemplateHelper.PromptWith("Always add a review step.", lessons);
        Assert.StartsWith(TemplateHelper.SystemPrompt, prompt);
        Assert.True(prompt.IndexOf("Check before Go", StringComparison.Ordinal) < prompt.IndexOf("Always add a review step.", StringComparison.Ordinal));
        Assert.EndsWith("Always add a review step.\n", prompt); // the owner's own instructions stay last
        Assert.Equal("", LearningGuide.PlanningSection([]));
    }
}
