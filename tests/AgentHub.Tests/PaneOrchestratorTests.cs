using System.IO;
using System.Text.Json;
using AgentHub.Services.Context;
using AgentHub.Services.History;
using AgentHub.Services.Orchestrator;
using Xunit;

namespace AgentHub.Tests;

/// <summary>
/// The pane orchestrator: put on a running session, it gets every owner message and every worker turn end, and answers the
/// owner and/or instructs the worker. These tests drive it with a scripted worker and a scripted brain.
/// </summary>
public class PaneOrchestratorTests
{
    private sealed class ScriptedWorker : IBuildWorker
    {
        public string Label => "Terminal 1";
        public bool IsRunning { get; set; } = true;
        public bool IsAwaitingInput { get; set; } = true;
        public TimeSpan OutputSilentFor { get; set; } = TimeSpan.FromMinutes(1);
        public string? TranscriptPath => null;
        public string? LastReply { get; set; }
        public List<HistoryEntry> History { get; set; } = [];
        public List<string> Submitted { get; } = [];
        public List<string> Started { get; } = [];
        public int Stops { get; private set; }
        public ContextReading? LatestContextReading { get; private set; }
        public SessionLaunch? SessionLaunch { get; set; }
        public bool IsAtSecurityCheck { get; set; }
        public event Action? TurnEnded;
        public event Action? Exited;
        public event Action<ContextReading?>? ContextChanged;
        public void Start(string commandLine, string workingDirectory, string title, string sessionName) { Started.Add($"{commandLine} in {workingDirectory} as {sessionName}"); IsRunning = true; }
        public void Stop() { Stops++; IsRunning = false; Exited?.Invoke(); }
        public void Context(double used, long window = 100_000)
        {
            LatestContextReading = new ContextReading((long)(used * window), window, WindowIsAssumed: true, null, DateTimeOffset.Now, "test", "");
            ContextChanged?.Invoke(LatestContextReading);
        }
        /// <summary>How many instructions carried AgentHub's ask-in-your-reply note (kept out of <see cref="Submitted"/>).</summary>
        public int AskNotes { get; private set; }
        public Task SubmitAsync(string prompt)
        {
            var note = "\n\n" + OrchestratorMessages.AskInReplyNote;
            if (prompt.EndsWith(note, StringComparison.Ordinal)) { AskNotes++; prompt = prompt[..^note.Length]; }
            Submitted.Add(prompt);
            return Task.CompletedTask;
        }
        public string? ReadLastReply() => LastReply;
        /// <summary>The transcript's latest turn end with no prompt after it; null while a turn runs or with no transcript.</summary>
        public DateTimeOffset? TurnEndedAt { get; set; }
        public DateTimeOffset? ReadTurnEndedAt() => TurnEndedAt;
        /// <summary>A turn the worker started by itself and finished: only the transcript shows it, the terminal stays silent.</summary>
        public void EndTurnInTranscriptOnly(string reply) { LastReply = reply; TurnEndedAt = DateTimeOffset.Now; }
        public IReadOnlyList<HistoryEntry> ReadHistory() => History;
        public void EndTurn(string reply) { LastReply = reply; TurnEnded?.Invoke(); }
    }

    private sealed class ScriptedBrain : IPaneBrain
    {
        public List<string> Messages { get; } = [];
        public Func<string, PaneDecision> Answer { get; set; } = _ => new PaneDecision(null, null, "");
        /// <summary>What the brain's own transcript says it used; null for a brain without one.</summary>
        public ContextReading? Context { get; set; }
        /// <summary>How long each decision takes; zero answers at once.</summary>
        public TimeSpan Delay { get; set; }
        public async Task<PaneDecision> DecideAsync(string message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            return Answer(message);
        }
        public ContextReading? ReadContext() => Context;
    }

    private static async Task Until(Func<bool> done, int ms = 3000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!done() && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.True(done());
    }

    [Fact]
    public async Task Owner_message_goes_to_the_orchestrator_which_answers_and_instructs_the_worker()
    {
        var worker = new ScriptedWorker
        {
            History =
            [
                new(HistoryKind.Prompt, "build a CSV importer", null),
                new(HistoryKind.Reply, "Importer built.", null),
                new(HistoryKind.Prompt, "fix the parser", null),
                new(HistoryKind.Reply, "Parser fixed, 12 tests pass.", null),
            ],
            LastReply = "Parser fixed, 12 tests pass.",
        };
        var brain = new ScriptedBrain { Answer = _ => new PaneDecision("On it: asked for tests on the edge cases.", "Add tests for empty and malformed input.", "testing the parser") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };

        await o.SendAsync("Make sure the parser has edge-case tests before we move on.");

        var message = Assert.Single(brain.Messages);
        Assert.Contains("[FROM OWNER]\nMake sure the parser", message);
        Assert.Contains("[CONVERSATION HISTORY]", message); // the first message carries the session from its start
        Assert.Contains("--- Message 1 to the worker ---\nbuild a CSV importer", message);
        Assert.Contains("Importer built.", message);
        Assert.Contains("--- Message 2 to the worker ---\nfix the parser", message);
        Assert.Contains("Parser fixed", message);
        Assert.True(message.IndexOf("[CONVERSATION HISTORY]") < message.IndexOf("[FROM OWNER]")); // background first, then the new request
        Assert.Contains("worker idle", message);
        Assert.Equal(["Add tests for empty and malformed input."], worker.Submitted);
        Assert.Equal(1, worker.AskNotes); // the session's first instruction says to ask in the reply
        Assert.Equal("testing the parser", o.Note);
        Assert.Equal([ExchangeKind.Steer, ExchangeKind.Reply, ExchangeKind.Sent], o.Conversation.Select(x => x.Kind));
        Assert.Equal("Orchestrator → you", o.Conversation[1].Label);
    }

    [Fact]
    public async Task Worker_turn_end_is_shown_to_the_orchestrator_once_and_the_owner_is_told()
    {
        var worker = new ScriptedWorker();
        var brain = new ScriptedBrain { Answer = m => m.Contains("[WORKER FINAL REPLY]") ? new PaneDecision("Done: the tests pass.", null, "done") : new PaneDecision(null, "go", "") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };
        await o.SendAsync("run the tests");
        Assert.Equal(["go"], worker.Submitted);

        worker.EndTurn("All 12 tests pass.");
        await Until(() => brain.Messages.Count == 2);
        Assert.Contains("worker_turn_ended", brain.Messages[1]);
        Assert.Contains("All 12 tests pass.", brain.Messages[1]);
        Assert.DoesNotContain("[CONVERSATION HISTORY]", brain.Messages[1]); // only the first message introduces the session
        Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Reply && x.Text == "Done: the tests pass.");

        worker.EndTurn("All 12 tests pass."); // the same turn signalled twice is not asked about twice
        await Task.Delay(150);
        Assert.Equal(2, brain.Messages.Count);

        // After the orchestrator's next message the terminal goes quiet mid-turn (a long tool run): the old reply is still the
        // transcript's last one, so it is not a turn end either (live run 2026-11-07: a duplicate report reached the orchestrator).
        brain.Answer = _ => new PaneDecision(null, "now step 2", "");
        await o.SendAsync("carry on");
        Assert.Equal(3, brain.Messages.Count);
        worker.EndTurn("All 12 tests pass.");
        await Task.Delay(150);
        Assert.Equal(3, brain.Messages.Count);
        worker.EndTurn("Step 2 done.");
        await Until(() => brain.Messages.Count == 4);
    }

    [Fact]
    public async Task Nothing_to_say_and_nothing_to_send_is_a_wait()
    {
        var worker = new ScriptedWorker { IsAwaitingInput = false };
        var brain = new ScriptedBrain { Answer = _ => new PaneDecision(null, null, "worker is mid-task") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator");

        await o.SendAsync("how is it going?");

        Assert.Contains("mid-turn", brain.Messages[0]);
        Assert.Empty(worker.Submitted);
        Assert.Equal(ExchangeKind.Wait, o.Conversation.Last().Kind);
    }

    [Fact]
    public async Task A_failed_decision_is_shown_in_the_box_and_the_orchestrator_stays_attached()
    {
        var worker = new ScriptedWorker();
        var brain = new ScriptedBrain { Answer = _ => throw new OrchestratorBrainException("no usable reply") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator");

        await o.SendAsync("hello");

        Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Note && x.Text.Contains("no usable reply"));
        Assert.False(o.IsThinking);
        Assert.Equal(0, o.Decisions);
    }

    [Fact]
    public async Task Detached_orchestrator_is_not_asked_again()
    {
        var worker = new ScriptedWorker();
        var brain = new ScriptedBrain();
        var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };
        o.Dispose();

        worker.EndTurn("done");
        await Task.Delay(100);
        Assert.Empty(brain.Messages);
    }

    [Fact]
    public async Task Full_context_window_hands_off_and_a_fresh_session_is_briefed_from_the_handoff()
    {
        var dir = Path.Combine(Path.GetTempPath(), "agenthub-pane-handoff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, ".agenthub"));
        await File.WriteAllTextAsync(Path.Combine(dir, ".agenthub", "handoff.md"), "# Notes\nParser done; tests next.");
        try
        {
            var worker = new ScriptedWorker { SessionLaunch = new SessionLaunch("claude --x", dir, "Pane Test", "Pane Test") };
            var brain = new ScriptedBrain { Answer = m => m.Contains("new_worker_session") ? new PaneDecision("Fresh session briefed.", "Read .agenthub/handoff.md, then write the tests.", "session 2") : new PaneDecision(null, "go", "") };
            using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero, StopDelay = TimeSpan.Zero, StartupDelay = TimeSpan.Zero };
            await o.SendAsync("build it");

            worker.Context(0.30); // the session's starting size
            Assert.False(o.IsHandingOff);
            worker.Context(0.80); // over the 75% limit
            await Until(() => o.IsHandingOff);
            Assert.Equal(OrchestratorMessages.HandoffPrompt, worker.Submitted.Last());
            Assert.Equal("HANDING OFF", OrchestratorBoxView.For(o).State);

            // The owner can still talk to it, but nothing is typed into a session that is writing its notes.
            brain.Answer = m => m.Contains("new_worker_session") ? new PaneDecision("Fresh session briefed.", "Read .agenthub/handoff.md, then write the tests.", "session 2") : new PaneDecision("Handing off now.", "also do X", "");
            await o.SendAsync("status?");
            Assert.Equal(OrchestratorMessages.HandoffPrompt, worker.Submitted.Last());
            Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Note && x.Text.StartsWith("Held:"));

            worker.EndTurn("Handoff written and committed.");
            await Until(() => o.Session == 2 && worker.Submitted.Last().StartsWith("Read .agenthub/handoff.md"));
            Assert.Equal(1, worker.Stops);
            Assert.Equal([$"claude --x --disallowedTools AskUserQuestion in {dir} as Pane Test"], worker.Started); // the question box is off
            Assert.Equal(2, worker.AskNotes); // once for each session: "build it" went to session 1, the briefing to session 2
            var briefing = brain.Messages.Last();
            Assert.Contains("new_worker_session", briefing);
            Assert.Contains("[HANDOFF.MD]\n# Notes\nParser done; tests next.", briefing);
            Assert.DoesNotContain("[WORKER FINAL REPLY]", briefing);
            Assert.False(o.IsHandingOff);
            Assert.Contains("session #2", OrchestratorBoxView.For(o).Title);

            // The new session's own first reading is its baseline, not a reason to hand off again.
            worker.Context(0.80);
            await Task.Delay(100);
            Assert.False(o.IsHandingOff);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task The_orchestrator_can_start_a_fresh_session_early_but_not_again_before_it_has_worked()
    {
        var dir = Path.Combine(Path.GetTempPath(), "agenthub-pane-new-session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, ".agenthub"));
        await File.WriteAllTextAsync(Path.Combine(dir, ".agenthub", "handoff.md"), "# Notes\nTask 1 done.");
        try
        {
            var worker = new ScriptedWorker { SessionLaunch = new SessionLaunch("claude --x", dir, "Pane Test", "Pane Test") };
            // Asked for a fresh session per task: after task 1 it asks for one, with a to_worker that must not reach the old session.
            var brain = new ScriptedBrain
            {
                Answer = m => m.Contains("new_worker_session")
                    ? new PaneDecision(null, "Read .agenthub/handoff.md, then do task 2.", "task 2", NewSession: "again, straight away")
                    : m.Contains("[WORKER FINAL REPLY]")
                    ? new PaneDecision("Task 1 done; fresh session for task 2 as you asked.", "start task 2", "task 1 done", NewSession: "owner wants a fresh session per task")
                    : new PaneDecision(null, "do task 1", ""),
            };
            using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero, StopDelay = TimeSpan.Zero, StartupDelay = TimeSpan.Zero };
            await o.SendAsync("Fresh session for each task, please. Start with task 1.");
            Assert.Equal(["do task 1"], worker.Submitted);

            worker.EndTurn("Task 1 done.");
            await Until(() => o.IsHandingOff);
            Assert.Equal(["do task 1", OrchestratorMessages.HandoffPrompt], worker.Submitted);
            Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Note && x.Text.Contains("early: owner wants a fresh session per task"));

            worker.EndTurn("Handoff written.");
            await Until(() => o.Session == 2 && worker.Submitted.Last().StartsWith("Read .agenthub/handoff.md"));
            // The fresh session's briefing asked for yet another session: refused, its instruction delivered instead.
            Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Note && x.Text.Contains("session #2 has not finished any work yet"));
            Assert.False(o.IsHandingOff);
            Assert.Equal(1, worker.Stops);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task New_work_on_a_full_context_goes_to_a_fresh_session_with_the_instruction_carried_over()
    {
        var dir = Path.Combine(Path.GetTempPath(), "agenthub-pane-fresh-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, ".agenthub"));
        await File.WriteAllTextAsync(Path.Combine(dir, ".agenthub", "handoff.md"), "# Notes\nStage J done.");
        try
        {
            var worker = new ScriptedWorker { SessionLaunch = new SessionLaunch("claude --x", dir, "Pane Test", "Pane Test") };
            var brain = new ScriptedBrain
            {
                Answer = m => m.Contains("new_worker_session")
                    ? new PaneDecision(null, "Read .agenthub/handoff.md, then run the review pass.", "review")
                    : m.Contains("fresh-session mark")
                    ? new PaneDecision("Stage J is done and the context is large: fresh session for the review.", "Run the review pass over stage J.", "", NewSession: "new work on a full context")
                    : new PaneDecision(null, null, ""),
            };
            using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero, StopDelay = TimeSpan.Zero, StartupDelay = TimeSpan.Zero, ContextThreshold = 0.40 };
            worker.Context(0.08, 1_000_000); // baseline, 80k
            worker.Context(0.187, 1_000_000); // stage J finished at 187k: over the 150k mark, under the 400k limit
            Assert.False(o.IsHandingOff);

            await o.SendAsync("Now click through everything and test it.");
            var asked = brain.Messages.Last();
            Assert.Contains("187,000 tokens, over the 150,000-token fresh-session mark", asked);
            Assert.Contains("worker context 187k tokens (19% of 1,000k), handoff at 40%, fresh session for new work from 150k", asked);
            await Until(() => o.IsHandingOff);
            Assert.Equal([OrchestratorMessages.HandoffPrompt], worker.Submitted); // the review never reached the full session

            worker.EndTurn("Handoff written.");
            await Until(() => o.Session == 2 && worker.Submitted.Count == 2);
            var briefing = brain.Messages.Last();
            Assert.Contains("new_worker_session", briefing);
            Assert.Contains("\"\"\"\nRun the review pass over stage J.\n\"\"\"", briefing);
            Assert.Equal("Read .agenthub/handoff.md, then run the review pass.", worker.Submitted.Last());
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task Under_the_fresh_session_mark_no_hint_is_given()
    {
        var worker = new ScriptedWorker { SessionLaunch = new SessionLaunch("claude --x", "C:\\x", "Pane Test", "Pane Test") };
        var brain = new ScriptedBrain { Answer = _ => new PaneDecision(null, "go", "") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };
        worker.Context(0.05, 1_000_000);
        worker.Context(0.12, 1_000_000); // 120k, under 150k
        await o.SendAsync("next feature please");
        Assert.DoesNotContain("fresh-session mark", brain.Messages.Last());
        Assert.Contains("fresh session for new work from 150k", brain.Messages.Last());

        // A small window: half the handoff limit is the mark (100k x 75% / 2 = 37.5k).
        Assert.Equal(37_500, o.FreshSessionMark(new ContextReading(0, 100_000, true, null, DateTimeOffset.Now, "test", "")));
    }

    [Fact]
    public void The_prompt_lets_the_orchestrator_start_a_fresh_session_for_new_work_on_its_own()
    {
        var prompt = PaneOrchestrator.SystemPrompt(@"C:\p\My App", "Terminal 2", null);
        Assert.DoesNotContain("Never on your own judgement", prompt);
        Assert.Contains("(b) on your own, when the next thing to do", prompt);
        Assert.Contains("a review or test pass over\n", prompt.Replace("\r\n", "\n"));
    }

    [Fact]
    public void The_worker_reports_to_the_orchestrator_never_to_the_owner()
    {
        var prompt = PaneOrchestrator.SystemPrompt(@"C:\p\My App", "Terminal 2", null);
        Assert.Contains("You are the worker's only contact", prompt);
        Assert.Contains("\"tell me\"", prompt);
    }

    [Fact]
    public async Task A_fresh_session_request_is_refused_when_the_launch_is_unknown()
    {
        var worker = new ScriptedWorker();
        var brain = new ScriptedBrain { Answer = _ => new PaneDecision("Starting fresh.", "go", "", NewSession: "owner asked") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };
        await o.SendAsync("start a fresh session");
        Assert.False(o.IsHandingOff);
        Assert.Empty(worker.Submitted); // written for the fresh session the owner asked for: not typed into the old one
        Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Note && x.Text.Contains("cannot start it again") && x.Text.Contains("Not sent: go"));
        Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Reply && x.Text.StartsWith("[AgentHub] No fresh session was started"));
    }

    [Fact]
    public async Task Lowering_the_handoff_limit_below_the_current_context_hands_off_at_once()
    {
        var worker = new ScriptedWorker { SessionLaunch = new SessionLaunch("claude --x", "C:\\x", "Pane Test", "Pane Test") };
        var brain = new ScriptedBrain { Answer = _ => new PaneDecision(null, "go", "") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };
        await o.SendAsync("build it");
        Assert.Equal(0.75, o.ContextThreshold);
        Assert.Equal(0.75, OrchestratorBoxView.For(o).HandoffThreshold);

        worker.Context(0.20); // baseline
        worker.Context(0.55); // under 75%
        Assert.False(o.IsHandingOff);
        Assert.Equal("55% of 100k", OrchestratorBoxView.For(o).ContextUsed);

        o.ContextThreshold = 0.50; // the owner lowers the limit in the box: checked against the latest reading, no new reading needed
        await Until(() => o.IsHandingOff);
        Assert.Equal(OrchestratorMessages.HandoffPrompt, worker.Submitted.Last());
        Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Note && x.Text == "Handoff limit set to 50% of the context window.");
        Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Note && x.Text.Contains("limit 50%"));
    }

    [Fact]
    public async Task The_orchestrators_own_context_is_read_after_each_decision_for_its_bar()
    {
        var worker = new ScriptedWorker();
        var brain = new ScriptedBrain { Answer = _ => new PaneDecision("ok", null, "") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };
        Assert.Null(o.OrchestratorContext);
        Assert.Null(OrchestratorBoxView.For(o).OrchestratorContext);

        brain.Context = new ContextReading(12_000, 200_000, WindowIsAssumed: true, "sonnet", DateTimeOffset.Now, "test", "brain.jsonl");
        await o.SendAsync("hello");
        Assert.Equal(12_000, o.OrchestratorContext!.UsedTokens);
        Assert.Equal(0.06, OrchestratorBoxView.For(o).OrchestratorContext!.UsedFraction, 3);

        brain.Context = null; // a read that fails keeps the last reading rather than blanking the bar
        await o.SendAsync("again");
        Assert.Equal(12_000, o.OrchestratorContext!.UsedTokens);
    }

    [Fact]
    public void The_handoff_limit_is_clamped_and_a_workflow_sets_it_without_a_note()
    {
        var worker = new ScriptedWorker();
        using var o = new PaneOrchestrator(worker, new ScriptedBrain(), "Orchestrator", new OrchestratorWorkflow { Name = "w", ContextThreshold = 0.60 });
        Assert.Equal(0.60, o.ContextThreshold);
        Assert.Empty(o.Conversation);

        o.ContextThreshold = 0.10;
        Assert.Equal(PaneOrchestrator.MinContextThreshold, o.ContextThreshold);
        o.ContextThreshold = 1.5;
        Assert.Equal(PaneOrchestrator.MaxContextThreshold, o.ContextThreshold);
        Assert.Equal(2, o.Conversation.Count(x => x.Kind == ExchangeKind.Note && x.Text.StartsWith("Handoff limit set to")));
    }

    [Fact]
    public async Task Nothing_is_typed_into_a_security_check_the_message_waits_for_the_owner()
    {
        var worker = new ScriptedWorker { IsAtSecurityCheck = true };
        var brain = new ScriptedBrain { Answer = _ => new PaneDecision("Sent step 1.", "Create todo.py.", "step 1") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { LoopInterval = TimeSpan.FromMilliseconds(30), TurnSettle = TimeSpan.Zero };

        await o.SendAsync("build it");
        Assert.Empty(worker.Submitted);
        Assert.Equal("Create todo.py.", o.HeldForWorker);
        Assert.Equal("WAITING FOR YOU", OrchestratorBoxView.For(o).State);
        Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Note && x.Text.StartsWith("Held: the session is showing a security check"));

        worker.EndTurn("ignored: a dialog is not a turn end");
        await Task.Delay(100);
        Assert.Single(brain.Messages);

        worker.IsAtSecurityCheck = false; // the owner answered it
        await Until(() => worker.Submitted.Count == 1);
        Assert.Equal("Create todo.py.", worker.Submitted[0]);
        Assert.Null(o.HeldForWorker);
        Assert.Equal("ATTACHED", OrchestratorBoxView.For(o).State);
    }

    [Fact]
    public async Task A_session_without_a_known_launch_never_hands_off()
    {
        var worker = new ScriptedWorker();
        using var o = new PaneOrchestrator(worker, new ScriptedBrain(), "Orchestrator");
        worker.Context(0.30);
        worker.Context(0.90);
        await Task.Delay(100);
        Assert.False(o.IsHandingOff);
        Assert.Empty(worker.Submitted);
    }

    [Fact]
    public void Decision_parses_blank_strings_as_nothing()
    {
        using var doc = JsonDocument.Parse("""{"to_owner":"  ","to_worker":" Run the tests. ","note":"n","new_session":" "}""");
        var d = PaneDecision.Parse(doc.RootElement);
        Assert.Null(d.ToOwner);
        Assert.Equal("Run the tests.", d.ToWorker);
        Assert.Equal("n", d.Note);
        Assert.Null(d.NewSession);
        using var fresh = JsonDocument.Parse("""{"to_owner":null,"to_worker":null,"note":"n","new_session":" task done "}""");
        Assert.Equal("task done", PaneDecision.Parse(fresh.RootElement).NewSession);
        using var schema = JsonDocument.Parse(PaneDecision.Schema);
        Assert.Equal(["to_owner", "to_worker", "note", "new_session"], schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void System_prompt_names_the_folder_and_adds_a_workflow_as_context()
    {
        var plain = PaneOrchestrator.SystemPrompt(@"C:\p\My App", "Terminal 2", null);
        Assert.Contains(@"C:\p\My App", plain);
        Assert.DoesNotContain("CONTEXT:", plain);

        var w = OrchestratorWorkflow.Parse("---\nname: Data Processing\ndescription: Runs a pipeline.\ninput.pipeline: C:\\pipe\n---\n# Orchestrator instructions\nWork through {{pipeline}}.\n# Worker rules\nnone", "dp");
        var with = PaneOrchestrator.SystemPrompt(@"C:\p\My App", "Terminal 2", w);
        Assert.Contains("CONTEXT: Data Processing", with);
        Assert.Contains(@"Work through C:\pipe.", with);
    }

    [Fact]
    public void A_fresh_box_listens_and_carries_the_handoff_limit()
    {
        var worker = new ScriptedWorker();
        using var o = new PaneOrchestrator(worker, new ScriptedBrain(), "Reviewer");
        var view = OrchestratorBoxView.For(o);
        Assert.Equal("LISTENING", view.State);
        Assert.Equal("🧭 Reviewer", view.Title);
        Assert.Equal(0.75, view.HandoffThreshold);
        Assert.Null(view.ContextUsed);
    }

    [Fact]
    public async Task A_turn_the_worker_starts_by_itself_after_a_wait_reaches_the_orchestrator()
    {
        // Live run 2026-11-13: the worker said "waiting on the deploy", the orchestrator waited, the deploy's notification woke
        // the worker, it finished the part and stopped, and nothing told the orchestrator for 21 minutes.
        var worker = new ScriptedWorker();
        var brain = new ScriptedBrain { Answer = m => m.Contains("[FROM OWNER]") ? new PaneDecision(null, "build part d", "") : new PaneDecision(null, null, "waiting") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero, LoopInterval = TimeSpan.FromMilliseconds(20) };
        await o.SendAsync("build parts a to e");

        worker.TurnEndedAt = DateTimeOffset.Now;
        worker.EndTurn("Deploy running; I will finish once it reports.");
        await Until(() => brain.Messages.Count == 2);
        await Task.Delay(100);
        Assert.Equal(2, brain.Messages.Count); // the terminal and the transcript both saw that turn: asked once
        Assert.Equal(["build part d"], worker.Submitted); // a wait: nothing typed, so the terminal is not re-armed

        await Task.Delay(20);
        worker.EndTurnInTranscriptOnly("Part d is built and deployed. Stopped for a fresh session.");
        await Until(() => brain.Messages.Count == 3);
        Assert.Contains("worker_turn_ended", brain.Messages[2]);
        Assert.Contains("Part d is built and deployed.", brain.Messages[2]);
        Assert.Contains("worker idle", brain.Messages[2]);
    }

    [Fact]
    public async Task Turns_that_ended_before_the_orchestrator_was_attached_are_not_reported()
    {
        var worker = new ScriptedWorker { LastReply = "Old work done.", TurnEndedAt = DateTimeOffset.Now.AddMinutes(-5) };
        var brain = new ScriptedBrain();
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero, LoopInterval = TimeSpan.FromMilliseconds(20) };
        await Task.Delay(150);
        Assert.Empty(brain.Messages);
    }

    [Fact]
    public async Task One_turn_end_signalled_twice_while_the_first_is_decided_is_asked_once()
    {
        // Live run 2026-11-13: one turn end reached the orchestrator twice, 12 s apart.
        var worker = new ScriptedWorker();
        var brain = new ScriptedBrain { Delay = TimeSpan.FromMilliseconds(100) };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };
        worker.EndTurn("Deploy running.");
        worker.EndTurn("Deploy running.");
        await Until(() => o.Decisions == 1);
        await Task.Delay(250);
        Assert.Single(brain.Messages);
    }

    [Fact]
    public async Task A_worker_idle_long_after_a_wait_is_put_to_the_orchestrator_a_few_times_then_left()
    {
        var worker = new ScriptedWorker { OutputSilentFor = TimeSpan.FromMinutes(30) };
        var brain = new ScriptedBrain { Answer = m => m.Contains("[FROM OWNER]") ? new PaneDecision(null, "deploy it", "") : new PaneDecision(null, null, "waiting") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator")
        { TurnSettle = TimeSpan.Zero, LoopInterval = TimeSpan.FromMilliseconds(10), IdleNudge = TimeSpan.FromMilliseconds(30), MaxIdleNudges = 2 };
        await o.SendAsync("deploy");
        worker.EndTurn("Waiting on the deploy.");
        // By content, not position: with a 10 ms loop an idle check can land before the turn end is reported.
        List<string> AfterTurnEnd() => brain.Messages.ToList().SkipWhile(m => !m.Contains("worker_turn_ended")).Skip(1).ToList();
        await Until(() => AfterTurnEnd().Count(m => m.Contains("worker_idle")) == 2);
        Assert.All(AfterTurnEnd(), m => Assert.Contains("worker_idle", m));
        Assert.All(AfterTurnEnd(), m => Assert.DoesNotContain("[WORKER FINAL REPLY]", m));
        var settled = brain.Messages.Count;
        await Task.Delay(300);
        Assert.Equal(settled, brain.Messages.Count); // at most MaxIdleNudges for one silence

        await o.SendAsync("status?"); // anything new starts the count again
        await Until(() => brain.Messages.Count == settled + 2);
        Assert.Contains("worker_idle", brain.Messages[^1]);
    }

    [Fact]
    public async Task A_missed_turn_end_without_a_transcript_signal_is_found_by_the_idle_check()
    {
        // A worker whose turn end no signal records (a CLI without a transcript turn marker): its new reply is still read.
        var worker = new ScriptedWorker { OutputSilentFor = TimeSpan.FromMinutes(30) };
        var brain = new ScriptedBrain { Answer = m => m.Contains("[FROM OWNER]") ? new PaneDecision(null, "go", "") : new PaneDecision(null, null, "waiting") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator")
        { TurnSettle = TimeSpan.Zero, LoopInterval = TimeSpan.FromMilliseconds(10), IdleNudge = TimeSpan.FromMilliseconds(200) };
        await o.SendAsync("build it");
        worker.EndTurn("Deploying.");
        await Until(() => brain.Messages.Count == 2);
        worker.LastReply = "Built and deployed.";
        await Until(() => brain.Messages.Count == 3);
        Assert.Contains("worker_turn_ended", brain.Messages[2]);
        Assert.Contains("Built and deployed.", brain.Messages[2]);
        Assert.Contains(o.Conversation, x => x.Kind == ExchangeKind.Note && x.Text.StartsWith("A worker turn end was missed"));
    }

    [Fact]
    public async Task The_transcript_decides_idle_when_the_terminal_still_reads_busy()
    {
        // The terminal's flag is cleared by any keystroke (a click in the pane) and only set again by a quiet spell after typing.
        var worker = new ScriptedWorker { IsAwaitingInput = false, TurnEndedAt = DateTimeOffset.Now };
        var brain = new ScriptedBrain();
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };
        await o.SendAsync("why did you stop?");
        Assert.Contains("The worker is idle at its prompt.", brain.Messages[0]);
        Assert.Contains("worker idle", brain.Messages[0]);
    }

    [Fact]
    public async Task Only_a_sessions_first_instruction_carries_the_ask_in_your_reply_note()
    {
        var worker = new ScriptedWorker { SessionLaunch = new SessionLaunch("claude", @"C:\p\My App", "My App", "My App") };
        var brain = new ScriptedBrain { Answer = _ => new PaneDecision(null, "next step", "") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };

        await o.SendAsync("go");
        await o.SendAsync("and then?");

        Assert.Equal(["next step", "next step"], worker.Submitted);
        Assert.Equal(1, worker.AskNotes);
    }

    [Fact]
    public async Task A_codex_worker_gets_no_question_box_note()
    {
        var worker = new ScriptedWorker { SessionLaunch = new SessionLaunch("codex", @"C:\p\My App", "My App", "My App") };
        var brain = new ScriptedBrain { Answer = _ => new PaneDecision(null, "next step", "") };
        using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero };

        await o.SendAsync("go");

        Assert.Equal(["next step"], worker.Submitted);
        Assert.Equal(0, worker.AskNotes);
    }

    [Theory]
    [InlineData("claude", "claude --disallowedTools AskUserQuestion")]
    [InlineData("claude --resume 6c7dc2bd-1bd5-49f7-8093-e366e0ee0e0e", "claude --resume 6c7dc2bd-1bd5-49f7-8093-e366e0ee0e0e --disallowedTools AskUserQuestion")]
    [InlineData(@"""C:\Program Files\Claude\claude.exe"" --model opus ", @"""C:\Program Files\Claude\claude.exe"" --model opus --disallowedTools AskUserQuestion")]
    [InlineData("claude --disallowedTools AskUserQuestion", "claude --disallowedTools AskUserQuestion")] // already off: not added twice
    [InlineData("codex resume abc", "codex resume abc")] // other CLIs have no question box
    public void Claude_launches_have_the_question_box_turned_off(string command, string expected) =>
        Assert.Equal(expected, OrchestratorMessages.WithoutQuestionBox(command));

    [Theory]
    [InlineData("claude --resume 82baefee-5279-47b3-aef6-855e45902dde --disallowedTools AskUserQuestion", "claude --disallowedTools AskUserQuestion")]
    [InlineData("claude -r 82baefee-5279-47b3-aef6-855e45902dde", "claude")]
    [InlineData("claude --resume=82baefee-5279-47b3-aef6-855e45902dde --model opus", "claude --model opus")]
    [InlineData("claude --resume --model opus", "claude --model opus")] // the picker: no id
    [InlineData("claude --continue --fork-session", "claude")]
    [InlineData("claude -c --model opus", "claude --model opus")]
    [InlineData(@"""C:\Program Files\Claude\claude.exe"" --resume abc  --model opus", @"""C:\Program Files\Claude\claude.exe"" --model opus")]
    [InlineData("claude  --model opus", "claude  --model opus")] // nothing to take out: left exactly as it was
    [InlineData("codex resume 0199a213-81c0-7800-8aa1-bbab2a035a53", "codex")]
    [InlineData("codex resume --last -m gpt-5", "codex -m gpt-5")]
    [InlineData("codex -c model=o3", "codex -c model=o3")] // Codex's -c is a setting, not continue
    [InlineData("pwsh -c claude --resume x", "pwsh -c claude --resume x")] // not an agent CLI: unchanged
    public void A_fresh_session_does_not_reopen_the_earlier_conversation(string command, string expected) =>
        Assert.Equal(expected, OrchestratorMessages.WithoutResume(command));

    [Fact]
    public async Task A_fresh_sessions_first_instruction_waits_until_the_cli_has_gone_quiet()
    {
        var dir = Path.Combine(Path.GetTempPath(), "agenthub-pane-quiet-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, ".agenthub"));
        await File.WriteAllTextAsync(Path.Combine(dir, ".agenthub", "handoff.md"), "# Notes");
        try
        {
            var worker = new ScriptedWorker { SessionLaunch = new SessionLaunch("claude", dir, "Pane Test", "Pane Test") };
            var brain = new ScriptedBrain { Answer = m => m.Contains("new_worker_session") ? new PaneDecision(null, "Read .agenthub/handoff.md.", "") : new PaneDecision(null, "go", "") };
            using var o = new PaneOrchestrator(worker, brain, "Orchestrator") { TurnSettle = TimeSpan.Zero, StopDelay = TimeSpan.Zero, StartupDelay = TimeSpan.Zero, StartupQuiet = TimeSpan.FromSeconds(2) };
            await o.SendAsync("build it");
            worker.Context(0.10);
            worker.Context(0.80);
            await Until(() => o.IsHandingOff);

            worker.OutputSilentFor = TimeSpan.Zero; // the fresh CLI is still loading
            worker.EndTurn("Handoff written.");
            await Until(() => worker.Started.Count == 1);
            await Task.Delay(300);
            Assert.Equal(OrchestratorMessages.HandoffPrompt, worker.Submitted.Last()); // nothing typed into it yet

            worker.OutputSilentFor = TimeSpan.FromSeconds(3); // its prompt is up
            await Until(() => worker.Submitted.Last() == "Read .agenthub/handoff.md.");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void The_prompt_says_worker_questions_come_in_its_reply()
    {
        var prompt = PaneOrchestrator.SystemPrompt(@"C:\p\My App", "Terminal 2", null);
        Assert.Contains("cannot use Claude Code's question box", prompt);
        Assert.Contains("questions come in [WORKER FINAL REPLY]", prompt);
    }
}
