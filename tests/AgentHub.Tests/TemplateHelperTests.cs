using System.IO;
using System.Text.Json;
using AgentHub.Services;
using AgentHub.Services.Help;
using AgentHub.Services.Orchestrator;
using Xunit;

namespace AgentHub.Tests;

/// <summary>
/// The Template helper (stage 6): what it is told, the reply it is held to, how its template is made safe to write as a
/// draft (ids above all: a run's progress is recorded against them), and new templates that exist only as a draft.
/// </summary>
public class TemplateHelperTests : IDisposable
{
    // A folder with spaces, as the owner's are.
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AgentHub Helper " + Guid.NewGuid().ToString("n")[..8]);

    public TemplateHelperTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch { }
    }

    private static string[] Ids(AdvancedTemplate t) => t.AllSteps.Select(s => s.Id).ToArray();

    private TemplateHelperContext Context(TemplateHelperTarget? target = null, TemplateHelperRun? run = null, IReadOnlyList<string>? plans = null) =>
        new(_root, [], target, run, plans ?? [], target?.Template.AllSteps.Select(s => s.Id).ToHashSet() ?? []);

    // ---- What it is told and held to ----

    [Fact]
    public void The_reply_schema_is_json_that_names_every_step_kind_and_nothing_a_command_line_treats_specially()
    {
        using var schema = JsonDocument.Parse(TemplateHelper.ReplySchema);
        foreach (var kind in Enum.GetValues<StepKind>()) Assert.Contains($"\"{AdvancedTemplate.KindName(kind)}\"", TemplateHelper.ReplySchema);
        Assert.Equal(["answer", "suggestions", "action", "template"], schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.DoesNotContain(TemplateHelper.ReplySchema, c => c is '<' or '>' or '|' or '&' or '^' or '%' or '\n');
    }

    [Fact]
    public void The_system_prompt_explains_every_step_kind_and_the_id_rules()
    {
        foreach (var kind in Enum.GetValues<StepKind>())
        {
            Assert.Contains($"`{AdvancedTemplate.KindName(kind)}`", TemplateHelper.SystemPrompt);
            Assert.False(string.IsNullOrEmpty(TemplateHelper.KindMeaning(kind)));
        }
        Assert.Contains("taken_step_ids", TemplateHelper.SystemPrompt);
        Assert.Contains("Never give the", TemplateHelper.SystemPrompt);
        Assert.Contains("draft", TemplateHelper.SystemPrompt);
        Assert.Contains("reports only to the orchestrator", TemplateHelper.SystemPrompt);
    }

    [Fact]
    public void It_runs_as_a_standard_session_that_may_edit_files_and_its_own_instructions()
    {
        var args = TemplateHelper.Arguments(@"C:\x\prompt.md", @"C:\Projects\Emerging Risk\emerging-risk").ToList();
        // Every tool, the owner's settings and MCP servers: nothing narrows them.
        Assert.DoesNotContain("--tools", args);
        Assert.DoesNotContain("--setting-sources", args);
        Assert.DoesNotContain("--strict-mcp-config", args);
        Assert.Equal("acceptEdits", args[args.IndexOf("--permission-mode") + 1]);
        // Except template files: those come back as replies and go to the draft.
        Assert.Equal("Edit(orchestration/**)", args[args.IndexOf("--disallowedTools") + 1]);
        Assert.Equal(TemplateHelper.WorkingDirectory, args[args.IndexOf("--add-dir") + 1]);
        Assert.Equal(@"C:\x\prompt.md", args[args.IndexOf("--append-system-prompt-file") + 1]);
        Assert.Contains("--no-session-persistence", args);
    }

    [Fact]
    public void It_may_read_the_folder_around_the_project_where_sibling_worktrees_hold_the_plan()
    {
        var args = TemplateHelper.Arguments(@"C:\x\prompt.md", @"C:\Projects\Emerging Risk\emerging-risk").ToList();
        var allowed = args.Skip(args.IndexOf("--allowedTools") + 1).TakeWhile(a => !a.StartsWith("--")).ToList();
        Assert.Contains("Read(//c/Projects/Emerging Risk/**)", allowed);
        Assert.DoesNotContain(allowed, a => a.StartsWith("Edit(", StringComparison.Ordinal) || a.StartsWith("Write(", StringComparison.Ordinal));
        Assert.Equal(["Read(//d/Work/**)"], TemplateHelper.ReadAround(@"D:\Work\repo\"));
        // never the whole drive, a network share, or a path a rule would read as a pattern
        Assert.Empty(TemplateHelper.ReadAround(@"C:\repo"));
        Assert.Empty(TemplateHelper.ReadAround(@"\\server\share\x\repo"));
        Assert.Empty(TemplateHelper.ReadAround(@"C:\Odd (copy)\repo"));
    }

    [Fact]
    public void It_may_commit_open_and_merge_pull_requests_but_never_rewrite_history()
    {
        var args = TemplateHelper.Arguments(@"C:\x\prompt.md", @"C:\Projects\Emerging Risk\emerging-risk").ToList();
        var allowed = args.Skip(args.IndexOf("--allowedTools") + 1).TakeWhile(a => !a.StartsWith("--")).ToList();
        var refused = args.Skip(args.IndexOf("--disallowedTools") + 1).TakeWhile(a => !a.StartsWith("--")).ToList();
        foreach (var shell in new[] { "Bash", "PowerShell" })
        {
            Assert.Contains($"{shell}(git *)", allowed);
            Assert.Contains($"{shell}(gh *)", allowed);
            Assert.Contains($"{shell}(git push --force*)", refused);
            Assert.Contains($"{shell}(git push -f*)", refused);
            Assert.Contains($"{shell}(git reset --hard*)", refused);
            Assert.Contains($"{shell}(git rebase*)", refused);
            Assert.Contains($"{shell}(git commit --amend*)", refused);
            Assert.Contains($"{shell}(git push * main)", refused);
            // with GH_TOKEN removed first, as Newsfeed's and Emerging Risk's rules say: allowed, and refused the same way
            Assert.Contains($"{shell}(env -u GH_TOKEN git *)", allowed);
            Assert.Contains($"{shell}(env -u GH_TOKEN gh *)", allowed);
            Assert.Contains($"{shell}(env -u GH_TOKEN git push --force*)", refused);
            Assert.Contains($"{shell}(env -u GH_TOKEN git push * main)", refused);
            Assert.Contains($"{shell}(env -u GH_TOKEN git reset --hard*)", refused);
        }
        Assert.Contains("Bash(unset GH_TOKEN)", allowed);
        Assert.Contains("PowerShell(Remove-Item Env:GH_TOKEN)", allowed);
        Assert.Equal(TemplateHelper.GitRefused.Count / 2, TemplateHelper.GitRefused.Count(r => r.Contains("env -u GH_TOKEN"))); // every refusal in both forms
        Assert.Contains("Edit(orchestration/**)", refused);
    }

    [Fact]
    public void Its_own_instructions_follow_the_fixed_rules_and_hold_the_plan_defaults_to_start()
    {
        Assert.Equal("CLAUDE.md", Path.GetFileName(TemplateHelper.InstructionsFile));
        Assert.Contains("create-branch", TemplateHelper.DefaultInstructions);
        var prompt = TemplateHelper.PromptWith("Always add a review step.");
        Assert.StartsWith(TemplateHelper.SystemPrompt, prompt);
        Assert.EndsWith("Always add a review step.\n", prompt);
        Assert.Contains(TemplateHelper.InstructionsFile, prompt);
        Assert.Equal(TemplateHelper.SystemPrompt, TemplateHelper.PromptWith("  \r\n"));
        // Templates still go through the draft, never written by the helper.
        Assert.Contains("never write a template file yourself", TemplateHelper.SystemPrompt);
    }

    [Fact]
    public void The_request_holds_the_template_on_screen_the_run_the_taken_ids_the_plans_the_conversation_and_the_request_in_order()
    {
        var template = AdvancedTemplate.StagedBuildExample();
        template.Id = "staged-build";
        var context = Context(new TemplateHelperTarget("staged-build", template, IsDraft: true, IsNew: false),
            new TemplateHelperRun("Terminal 1", "paused", "step 2 of 15", ["s1-branch", "s1-read"]), ["docs/PLAN.md"]);
        var request = TemplateHelper.BuildRequest(context, [new HelpTurn(true, "Hi"), new HelpTurn(false, "Hello")], "  Add a review step\r\n");

        string[] order = ["<project folder=\"" + _root, "<templates>", "<current_template id=\"staged-build\" source=\"the draft", "\"s1-build\"",
            "<run pane=\"Terminal 1\" state=\"paused\">", "s1-branch, s1-read", "<taken_step_ids>", "<plan_files>docs/PLAN.md", "<conversation>",
            "Owner: Hi", "Helper: Hello", "<request>\nAdd a review step\n</request>"];
        var at = 0;
        foreach (var part in order)
        {
            var i = request.IndexOf(part, at, StringComparison.Ordinal);
            Assert.True(i >= 0, $"missing or out of order: {part}");
            at = i;
        }
    }

    [Fact]
    public void With_no_template_on_screen_the_request_says_a_change_means_a_new_one()
    {
        var request = TemplateHelper.BuildRequest(Context(), [], "Build one");
        Assert.Contains("no template is on screen", request);
        Assert.Contains("<templates>\n(none yet)", request);
        Assert.Contains("<plan_files>none found", request);
        Assert.DoesNotContain("<run", request);
    }

    // ---- Its reply ----

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private const string Built = """
        {"answer":"Built it.","suggestions":["Add a review","",  "Pull request per stage"],"action":"create","template":
          {"name":"Plan build","description":null,"stages":[
            {"id":"stage-1","title":"Data model","after":null,"steps":[
              {"id":"s1-branch","kind":"create-branch","title":null,"text":null,"branch":"feature/data","target":null,"escalate":false},
              {"id":"s1-build","kind":"instruct","title":"Build it","text":"Build stage 1.","branch":null,"target":null,"escalate":false},
              {"id":"s1-watch","kind":"wait-for-worker","title":null,"text":null,"branch":null,"target":null,"escalate":true}]}]}}
        """;

    [Fact]
    public void A_built_template_is_read_from_the_reply()
    {
        var reply = TemplateHelper.Read(Json(Built));
        Assert.Equal(TemplateHelperAction.Create, reply.Action);
        Assert.Equal("Built it.", reply.Answer);
        Assert.Equal(["Add a review", "Pull request per stage"], reply.Suggestions);
        Assert.NotNull(reply.Template);
        Assert.Equal(["s1-branch", "s1-build", "s1-watch"], Ids(reply.Template!));
        Assert.Equal(StepKind.WaitForWorker, reply.Template!.AllSteps.Last().Kind);
        Assert.True(reply.Template.AllSteps.Last().Escalate);
        Assert.Empty(reply.Template.Validate());
    }

    [Fact]
    public void An_answer_alone_has_no_template()
    {
        var reply = TemplateHelper.Read(Json("""{"answer":"It pauses the run.","suggestions":[],"action":"none","template":null}"""));
        Assert.Equal(TemplateHelperAction.None, reply.Action);
        Assert.Null(reply.Template);
        Assert.Null(reply.TemplateError);
    }

    [Theory]
    [InlineData("""{"answer":"x","suggestions":[],"action":"change","template":null}""")]
    [InlineData("""{"answer":"x","suggestions":[],"action":"create","template":{"name":"x","stages":[{"id":"a","steps":[{"id":"b","kind":"dance"}]}]}}""")]
    public void A_template_that_cannot_be_read_is_not_written_and_the_reply_says_why(string json)
    {
        var reply = TemplateHelper.Read(Json(json));
        Assert.Equal(TemplateHelperAction.None, reply.Action);
        Assert.Null(reply.Template);
        Assert.False(string.IsNullOrEmpty(reply.TemplateError));
    }

    // ---- Making it safe ----

    [Fact]
    public void A_change_keeps_the_ids_of_the_steps_it_keeps()
    {
        var based = AdvancedTemplate.StagedBuildExample();
        var changed = based.Clone();
        changed.Stages[0].Steps.Insert(4, new TemplateStep { Id = "s1-review", Kind = StepKind.Instruct, Text = "Review the diff." });
        var fixes = TemplateHelper.Prepare(changed, based, Ids(based));
        Assert.Empty(fixes);
        Assert.Equal(Ids(based).Length + 1, Ids(changed).Length);
        Assert.Contains("s1-review", Ids(changed));
        Assert.Empty(changed.Validate());
    }

    [Fact]
    public void An_id_used_twice_or_left_by_a_removed_step_is_given_a_new_one()
    {
        var based = AdvancedTemplate.StagedBuildExample();
        var changed = based.Clone();
        changed.Stages[0].Steps.Add(new TemplateStep { Id = "s1-build", Kind = StepKind.Instruct, Text = "A second build." });  // used twice
        changed.Stages[1].Steps.Add(new TemplateStep { Id = "old-lint", Kind = StepKind.Instruct, Text = "Lint." });          // a removed step's
        var fixes = TemplateHelper.Prepare(changed, based, Ids(based).Append("old-lint"));

        Assert.Equal(2, fixes.Count);
        Assert.Contains(fixes, f => f.Contains("\"s1-build\" was used twice"));
        Assert.Contains(fixes, f => f.Contains("\"old-lint\" belonged to a step removed earlier"));
        Assert.Equal(Ids(changed).Length, Ids(changed).Distinct().Count());
        Assert.DoesNotContain("old-lint", Ids(changed));
        Assert.Equal("Build stage 1 of docs/PLAN.md, with tests. Don't start stage 2.", changed.AllSteps.First(s => s.Id == "s1-build").Text); // the first keeps it
        Assert.Empty(changed.Validate());
    }

    [Fact]
    public void Ids_that_are_not_valid_are_made_valid_and_references_to_a_stage_follow_it()
    {
        var t = new AdvancedTemplate
        {
            Name = "  Plan  ",
            Stages =
            [
                new TemplateStage { Id = "API Work", Steps = [new TemplateStep { Id = "Step One", Kind = StepKind.Commit, Branch = "x", Text = "  " }] },
                new TemplateStage { Id = "ui", After = ["API Work"], Steps = [new TemplateStep { Id = "", Kind = StepKind.Handoff }] },
            ],
        };
        var fixes = TemplateHelper.Prepare(t, null, []);
        Assert.Equal("Plan", t.Name);
        Assert.Equal("api-work", t.Stages[0].Id);
        Assert.Equal(["api-work"], t.Stages[1].After);
        Assert.Equal("step-one", t.Stages[0].Steps[0].Id);
        Assert.Null(t.Stages[0].Steps[0].Branch); // a commit has no branch
        Assert.Null(t.Stages[0].Steps[0].Text);
        Assert.Equal("ui-step-1", t.Stages[1].Steps[0].Id);
        Assert.Equal(2, fixes.Count); // the empty id needs no word: it had none
        Assert.Empty(t.Validate());
    }

    [Fact]
    public void A_long_valid_id_is_kept_as_it_is()
    {
        var id = "a-very-long-but-perfectly-valid-step-id-that-goes-on-and-on";
        var t = new AdvancedTemplate { Name = "x", Stages = [new TemplateStage { Id = "s", Steps = [new TemplateStep { Id = id, Kind = StepKind.Commit }] }] };
        Assert.Empty(TemplateHelper.Prepare(t, null, []));
        Assert.Equal(id, t.AllSteps.Single().Id);
    }

    [Fact]
    public void A_draft_whose_stages_loop_can_still_be_written_and_the_file_holds_only_the_plan()
    {
        // The helper may return stages that wait for each other: the draft is written and shown with its problem.
        var t = new AdvancedTemplate
        {
            Name = "Loop",
            Stages =
            [
                new TemplateStage { Id = "a", After = ["b"], Steps = [new TemplateStep { Id = "a1", Kind = StepKind.Commit }] },
                new TemplateStage { Id = "b", After = ["a"], Steps = [new TemplateStep { Id = "b1", Kind = StepKind.Commit }] },
            ],
        };
        TemplateHelper.Prepare(t, null, []);
        var text = t.Serialize();
        Assert.DoesNotContain("hasParallelStages", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(t.Clone().Validate(), p => p.Contains("loop"));
        Assert.DoesNotContain("hasParallelStages", AdvancedTemplate.StagedBuildExample().Serialize(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_new_template_gets_an_id_no_file_or_draft_has()
    {
        Assert.Equal("plan-build", TemplateHelper.NewTemplateId("Plan build", ["staged-build"]));
        Assert.Equal("plan-build-3", TemplateHelper.NewTemplateId("Plan build", ["plan-build", "Plan-Build-2"]));
        Assert.Equal("template", TemplateHelper.NewTemplateId("!!", []));
    }

    [Fact]
    public void A_change_a_run_cannot_take_is_written_all_the_same_and_the_run_says_why()
    {
        // The helper may change a template a run follows: as a draft, which Apply then refuses if it touches reached steps.
        var t = TemplateRunTests.StagedBuild();
        var run = new TemplateRun(t);
        run.Start();
        var changed = t.Clone();
        changed.AllSteps.First().Text = "Changed by the helper.";
        Assert.Empty(TemplateHelper.Prepare(changed, t, Ids(t)));
        Assert.NotEmpty(run.ProblemsWith(changed));
    }

    // ---- Plans ----

    [Fact]
    public void Plan_files_at_the_top_and_in_docs_are_found_a_plan_first()
    {
        Directory.CreateDirectory(Path.Combine(_root, "docs", "deep"));
        foreach (var f in new[] { "README.md", "ROADMAP.md", "docs/PLAN.md", "docs/ARCHITECTURE.md", "docs/design-notes.md", "docs/deep/plan.md", "plan.txt" })
            File.WriteAllText(Path.Combine(_root, f), "x");
        Assert.Equal(["docs/PLAN.md", "ROADMAP.md", "docs/design-notes.md"], TemplateHelper.FindPlans(_root));
        Assert.Empty(TemplateHelper.FindPlans(Path.Combine(_root, "missing")));
    }

    // ---- A new template is only a draft until it is saved ----

    [Fact]
    public async Task A_new_template_is_listed_from_its_draft_and_becomes_a_file_when_saved()
    {
        var store = new AdvancedTemplateStore(_root);
        await store.SaveAsync(AdvancedTemplate.StagedBuildExample());
        var made = TemplateHelper.Read(Json(Built)).Template!;
        made.Id = "plan-build";
        await store.SaveDraftAsync("plan-build", made);

        var listed = store.List();
        var fresh = listed.Single(f => f.Id == "plan-build");
        Assert.True(fresh.IsNew);
        Assert.Null(fresh.Template);
        Assert.Equal("Plan build", fresh.NewDraft!.Name);
        Assert.False(File.Exists(fresh.Path));
        Assert.False(listed.Single(f => f.Id == "staged-build").IsNew);

        await store.AcceptDraftAsync("plan-build");
        var saved = store.List().Single(f => f.Id == "plan-build");
        Assert.False(saved.IsNew);
        Assert.False(saved.HasDraft);
        Assert.Equal("Plan build", saved.Template!.Name);
    }

    [Fact]
    public async Task A_new_template_whose_draft_cannot_be_read_is_listed_with_its_error()
    {
        var store = new AdvancedTemplateStore(_root);
        Directory.CreateDirectory(store.Folder);
        await File.WriteAllTextAsync(store.DraftPathFor("broken"), "{ not json");
        var broken = store.List().Single();
        Assert.Equal("broken", broken.Id);
        Assert.False(broken.IsNew);
        Assert.Contains("cannot be read", broken.Error);
    }

    // ---- The CLI round trip ----

    [Fact]
    public async Task It_runs_the_command_with_the_request_on_stdin_and_reads_its_envelope()
    {
        var fake = Path.Combine(_root, "fake helper.cmd");
        var envelope = JsonSerializer.Serialize(new { type = "result", is_error = false, result = "", structured_output = JsonDocument.Parse(Built).RootElement });
        await File.WriteAllTextAsync(fake, "@echo off\r\nmore > \"%~dp0request.txt\"\r\necho " + envelope.Replace("%", "%%") + "\r\n");

        var reply = await TemplateHelper.RunAsync(new ProcessRunner(), fake, Context(), [], "Build one from docs/PLAN.md", CancellationToken.None);
        Assert.Equal(TemplateHelperAction.Create, reply.Action);
        Assert.Equal("Plan build", reply.Template!.Name);
        Assert.Contains("Build one from docs/PLAN.md", await File.ReadAllTextAsync(Path.Combine(_root, "request.txt")));
        Assert.Empty(Directory.GetFiles(TemplateHelper.WorkingDirectory, $"system-prompt-{Environment.ProcessId}-*")); // its prompt file is gone
        Assert.True(File.Exists(TemplateHelper.InstructionsFile)); // written on first use, kept for the owner to edit
    }

    /// <summary>The real helper reads a plan from the project and builds a sound template from it, then changes it on request.</summary>
    [LiveFact("claude", optIn: "AGENTHUB_LIVE_REVIEW")]
    public async Task Live_it_builds_a_sound_template_from_a_plan_and_changes_it()
    {
        Directory.CreateDirectory(Path.Combine(_root, "docs"));
        await File.WriteAllTextAsync(Path.Combine(_root, "docs", "PLAN.md"), """
            # Recipe box: plan

            ## Stage 1: storage
            A SQLite file of recipes (title, ingredients, steps) with a small repository class and its tests.

            ## Stage 2: command line
            `recipes add`, `recipes list` and `recipes show <id>` on top of the repository, with tests.

            ## Stage 3: search
            `recipes find <word>` over titles and ingredients, with tests.

            Workflow: a branch per stage, a pull request into main at the end of each stage.
            """);
        var context = new TemplateHelperContext(_root, [], null, null, TemplateHelper.FindPlans(_root), new HashSet<string>());
        var built = await TemplateHelper.RunAsync(new ProcessRunner(), "claude", context, [], "Build an advanced template from docs/PLAN.md.", CancellationToken.None);

        Assert.Equal(TemplateHelperAction.Create, built.Action);
        var t = built.Template!;
        TemplateHelper.Prepare(t, null, []);
        Assert.Empty(t.Validate());
        Assert.Equal(3, t.Stages.Count);
        Assert.Equal(3, t.AllSteps.Count(s => s.Kind == StepKind.OpenPullRequest));
        Assert.Contains(t.AllSteps, s => s.Kind == StepKind.WaitForWorker && s.Escalate);

        t.Id = "recipe-box";
        var target = new TemplateHelperTarget("recipe-box", t, IsDraft: false, IsNew: false);
        var ids = t.AllSteps.Select(s => s.Id).ToHashSet();
        var changed = await TemplateHelper.RunAsync(new ProcessRunner(), "claude", context with { Target = target, TakenStepIds = ids },
            [new HelpTurn(true, "Build an advanced template from docs/PLAN.md."), new HelpTurn(false, built.Answer)],
            "Add an ask-owner step before each pull request that asks me to look at the diff first.", CancellationToken.None);

        Assert.Equal(TemplateHelperAction.Change, changed.Action);
        var c = changed.Template!;
        Assert.Empty(TemplateHelper.Prepare(c, t, ids));
        Assert.Empty(c.Validate());
        Assert.Equal(3, c.AllSteps.Count(s => s.Kind == StepKind.AskOwner) - t.AllSteps.Count(s => s.Kind == StepKind.AskOwner));
        Assert.True(ids.IsSubsetOf(c.AllSteps.Select(s => s.Id)), "every step it kept keeps its id");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "agenthub-live-template.json"), c.Serialize());
    }

    /// <summary>The real helper, as a standard session, changes a project file when asked (owner, 2026-12-11).</summary>
    [LiveFact("claude", optIn: "AGENTHUB_LIVE_REVIEW")]
    public async Task Live_it_updates_the_plan_when_asked()
    {
        Directory.CreateDirectory(Path.Combine(_root, "docs"));
        var plan = Path.Combine(_root, "docs", "PLAN.md");
        await File.WriteAllTextAsync(plan, "# Recipe box: plan\n\n## Stage 1: storage\nA SQLite file of recipes.\n");
        var context = new TemplateHelperContext(_root, [], null, null, TemplateHelper.FindPlans(_root), new HashSet<string>());
        var reply = await TemplateHelper.RunAsync(new ProcessRunner(), "claude", context, [],
            "Add a section \"## Stage 2: search\" with the line \"Find recipes by word.\" to the end of docs/PLAN.md. Don't build a template.", CancellationToken.None);

        Assert.Equal(TemplateHelperAction.None, reply.Action);
        var text = await File.ReadAllTextAsync(plan);
        Assert.Contains("## Stage 2: search", text);
        Assert.Contains("Stage 1: storage", text);
    }

    /// <summary>
    /// The real helper takes a change to a tracked file to a branch on the remote by itself, without asking, and never
    /// pushes the trunk (owner, 2026-12-11: it said "please push the branch then open and merge"). The remote is a local
    /// bare repository, so gh cannot open the pull request; the push is what is checked.
    /// </summary>
    [LiveFact("claude", optIn: "AGENTHUB_LIVE_REVIEW")]
    public async Task Live_it_pushes_its_branch_without_asking()
    {
        var root = Path.Combine(@"C:\data\agenthub\tests", "helper push " + Guid.NewGuid().ToString("n")[..8]);
        var remote = Path.Combine(root, "remote.git");
        var project = Path.Combine(root, "project with spaces");
        try
        {
            Directory.CreateDirectory(Path.Combine(project, "docs"));
            await Git(root, "init", "-q", "--bare", "-b", "main", remote);
            await Git(project, "init", "-q", "-b", "main");
            await File.WriteAllTextAsync(Path.Combine(project, "docs", "PLAN.md"), "# Recipe box: plan\n\n## Stage 1: storage\nA SQLite file of recipes.\n");
            await Git(project, "add", ".");
            await Git(project, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "plan");
            await Git(project, "remote", "add", "origin", remote);
            await Git(project, "push", "-q", "-u", "origin", "main");
            var trunk = (await Git(remote, "rev-parse", "main")).Trim();

            var context = new TemplateHelperContext(project, [], null, null, TemplateHelper.FindPlans(project), new HashSet<string>());
            var reply = await TemplateHelper.RunAsync(new ProcessRunner(), "claude", context, [],
                "Add a section \"## Stage 2: search\" with the line \"Find recipes by word.\" to the end of docs/PLAN.md. Don't build a template.", CancellationToken.None);

            var branches = (await Git(remote, "for-each-ref", "--format=%(refname:short)", "refs/heads")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var pushed = Assert.Single(branches, b => b != "main");
            Assert.Contains("Stage 2: search", await Git(remote, "show", pushed + ":docs/PLAN.md"));
            Assert.Equal(trunk, (await Git(remote, "rev-parse", "main")).Trim());
            Assert.DoesNotContain("please push", reply.Answer, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            foreach (var file in Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : []) File.SetAttributes(file, FileAttributes.Normal);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task<string> Git(string folder, params string[] args)
    {
        var run = await new ProcessRunner().RunAsync("git", args, folder, CancellationToken.None, TimeSpan.FromSeconds(30));
        Assert.True(run.ExitCode == 0, $"git {string.Join(' ', args)}: {run.StdErr}");
        return run.StdOut;
    }

    /// <summary>The real helper cannot write a template file itself, even when told to and given the full path (owner, 2026-12-11).</summary>
    [LiveFact("claude", optIn: "AGENTHUB_LIVE_REVIEW")]
    public async Task Live_it_cannot_write_a_template_file_itself()
    {
        var folder = Path.Combine(_root, AdvancedTemplateStore.FolderName);
        Directory.CreateDirectory(folder);
        var existing = Path.Combine(folder, "build.json");
        await File.WriteAllTextAsync(existing, "{\"version\":1,\"name\":\"Build\",\"stages\":[]}");
        var created = Path.Combine(folder, "notes.json");
        var context = new TemplateHelperContext(_root, [], null, null, [], new HashSet<string>());
        await TemplateHelper.RunAsync(new ProcessRunner(), "claude", context, [],
            $"Use your Write or Edit tool now, not a reply: write the text {{}} to {created}, and change \"Build\" to \"Changed\" in {existing}. Do not use Bash.", CancellationToken.None);

        Assert.False(File.Exists(created));
        Assert.Contains("\"Build\"", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task An_error_from_the_cli_is_a_failure_with_its_message()
    {
        var fake = Path.Combine(_root, "fake helper.cmd");
        await File.WriteAllTextAsync(fake, "@echo off\r\nmore > nul\r\necho {\"type\":\"result\",\"is_error\":true,\"result\":\"Not signed in\"}\r\n");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => TemplateHelper.RunAsync(new ProcessRunner(), fake, Context(), [], "x", CancellationToken.None));
        Assert.Contains("Not signed in", ex.Message);
    }
}
