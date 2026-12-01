using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AgentHub.Services;
using AgentHub.Services.Story;
using Xunit;

namespace AgentHub.Tests;

public class StoryWriterTests
{
    [Theory]
    [InlineData("Build the story agent", true)]
    [InlineData("yes", true)]
    [InlineData("/ship", true)]
    [InlineData("/code-review high", true)]
    [InlineData("/clear", false)]
    [InlineData("/model haiku", false)]
    [InlineData("! git status", false)]
    [InlineData("[image attached]", false)]
    [InlineData("[3 images attached]", false)]
    [InlineData("[AGENTHUB] Time to hand off", false)]
    [InlineData("   ", false)]
    public void Only_the_owners_own_messages_count(string text, bool expected) =>
        Assert.Equal(expected, StoryWriter.IsOwnerMessage(text));

    private static readonly StoryContext Context = new("raptor", @"C:\work\raptor wt", "feature/x", [], []);

    [Fact]
    public void A_short_message_carries_the_end_of_the_reply_before_it_and_a_clear_one_does_not()
    {
        var reply = new string('r', 2000) + " Shall I split the pull request?";
        var request = StoryWriter.BuildRequest(Context,
        [
            new StoryMessage(DateTimeOffset.UtcNow, "yes", reply),
            new StoryMessage(DateTimeOffset.UtcNow, new string('x', 300) + " build the thing properly with tests", "a reply that must not be sent"),
        ]);

        Assert.Contains("Shall I split the pull request?", request);
        Assert.DoesNotContain(new string('r', StoryWriter.MaxReplyChars + 1), request);
        Assert.DoesNotContain("a reply that must not be sent", request);
        Assert.Contains("branch feature/x", request);
        Assert.Contains("raptor wt", request);
    }

    [Fact]
    public void A_request_stays_small_however_much_was_pasted()
    {
        var huge = new string('p', 500_000);
        var messages = Enumerable.Range(0, 20).Select(_ => new StoryMessage(DateTimeOffset.UtcNow, huge, huge)).ToList();
        var long_story = Enumerable.Range(0, 50).Select(i => new string('s', 5000)).ToList();
        var request = StoryWriter.BuildRequest(Context with { SessionSoFar = long_story }, messages);

        // 8 messages at most, each cut, plus a few story lines
        var bound = StoryWriter.MaxMessagesPerRequest * (StoryWriter.MaxMessageChars + StoryWriter.MaxReplyChars + 200)
                    + StoryWriter.StorySoFar * (StoryWriter.MaxSentenceChars + 10) + 500;
        Assert.True(request.Length < bound, $"request was {request.Length} characters");
        Assert.Contains("[8]", request);
        Assert.DoesNotContain("[9]", request);
    }

    [Fact]
    public void A_new_session_gets_the_repositorys_story_so_far_and_a_continuing_one_its_own()
    {
        var fresh = StoryWriter.BuildRequest(Context with { RepoSoFar = ["Fixed the login bug in another session"] }, [new StoryMessage(DateTimeOffset.UtcNow, "carry on", null)]);
        Assert.Contains("A new session", fresh);
        Assert.Contains("Fixed the login bug", fresh);

        var continuing = StoryWriter.BuildRequest(Context with { SessionSoFar = ["Asked for a story agent"], RepoSoFar = ["Fixed the login bug"] },
            [new StoryMessage(DateTimeOffset.UtcNow, "carry on", null)]);
        Assert.Contains("Asked for a story agent", continuing);
        Assert.DoesNotContain("Fixed the login bug", continuing);
    }

    [Fact]
    public void The_reply_maps_sentences_to_messages_and_drops_empty_ones()
    {
        using var doc = JsonDocument.Parse("""{"sentences":[{"n":2,"sentence":"Approved\nthe plan."},{"n":1,"sentence":""},{"n":9,"sentence":"stray"}]}""");
        var sentences = StoryWriter.ReadReply(doc.RootElement, 3);
        Assert.Equal(new[] { null, "Approved the plan.", null }, sentences);
    }

    [LiveFact("claude", "AGENTHUB_LIVE_REVIEW")]
    public async Task Live_haiku_writes_one_plain_sentence_per_message()
    {
        var context = Context with { SessionSoFar = ["Asked for a story keeper that writes a sentence per message into each repository's story"] };
        var sentences = await StoryWriter.WriteAsync(new ProcessRunner(), "claude", "haiku", context,
        [
            new StoryMessage(DateTimeOffset.UtcNow, "yes", "I can show the story on each session card in the Timeline, or in a separate window. Which do you want?"),
            new StoryMessage(DateTimeOffset.UtcNow, "thanks", "Done."),
            new StoryMessage(DateTimeOffset.UtcNow, "The tests are flaky on state.json, antivirus holds it. Use SharedFile like run.json does.", null),
        ], CancellationToken.None);

        Assert.Equal(3, sentences.Length);
        Assert.NotNull(sentences[0]);
        Assert.NotNull(sentences[2]);
        Assert.Contains("SharedFile", sentences[2]!, StringComparison.OrdinalIgnoreCase);
        foreach (var s in sentences.Where(s => s is not null)) Assert.True(s!.Length <= StoryWriter.MaxSentenceChars && !s.Contains('\n'));
        File.WriteAllLines(Path.Combine(@"C:\data\agenthub\tests", "story-live.txt"), sentences.Select(s => s ?? "(none)"));
    }

    [Theory]
    [InlineData("https://github.com/Daznl/AgentHub.git")]
    [InlineData("git@github.com:Daznl/AgentHub.git")]
    [InlineData("ssh://git@github.com/Daznl/AgentHub")]
    [InlineData("https://someone@github.com/daznl/agenthub/")]
    public void Every_form_of_a_remote_names_the_same_repository(string url) =>
        Assert.Equal("github.com/daznl/agenthub", StoryStore.NormaliseRemote(url));
}

public class StoryServiceTests : IDisposable
{
    // Visible data folder, spaces on purpose (Cockpit folders often have them)
    private readonly string _root = Path.Combine(@"C:\data\agenthub\tests", "story test " + Guid.NewGuid().ToString("N")[..8]);
    private string Projects => Path.Combine(_root, "claude projects");
    private string Codex => Path.Combine(_root, "codex sessions");
    private string Stories => Path.Combine(_root, "stories");
    private string Repo => Path.Combine(_root, "raptor main");
    private string Worktree => Path.Combine(_root, "raptor wt");

    public StoryServiceTests()
    {
        // A repository with an origin and a second worktree, as git lays them out
        Directory.CreateDirectory(Path.Combine(Repo, ".git", "worktrees", "wt"));
        File.WriteAllText(Path.Combine(Repo, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(Repo, ".git", "config"), "[core]\n\tbare = false\n[remote \"origin\"]\n\turl = git@github.com:igo/Raptor.git\n");
        File.WriteAllText(Path.Combine(Repo, ".git", "worktrees", "wt", "HEAD"), "ref: refs/heads/feature/maps\n");
        File.WriteAllText(Path.Combine(Repo, ".git", "worktrees", "wt", "commondir"), "../..\n");
        Directory.CreateDirectory(Worktree);
        File.WriteAllText(Path.Combine(Worktree, ".git"), $"gitdir: {Path.Combine(Repo, ".git", "worktrees", "wt")}\n");
        Directory.CreateDirectory(Projects);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static string Line(string type, string cwd, DateTimeOffset at, string text) => type == "user"
        ? JsonSerializer.Serialize(new { type, timestamp = at.ToString("O"), cwd, message = new { role = "user", content = text } })
        : JsonSerializer.Serialize(new { type, timestamp = at.ToString("O"), cwd, message = new { role = "assistant", content = new[] { new { type = "text", text } } } });

    private string Transcript(string name, string cwd)
    {
        var dir = Path.Combine(Projects, "C--" + Path.GetFileName(cwd).Replace(' ', '-'));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name + ".jsonl");
    }

    private static void Say(string path, string cwd, string type, string text) =>
        File.AppendAllText(path, Line(type, cwd, DateTimeOffset.UtcNow, text) + "\n");

    private sealed class FakeWriter
    {
        public List<(StoryContext Context, List<StoryMessage> Messages)> Calls { get; } = [];
        public bool Fail { get; set; }

        public Task<string?[]> Write(StoryContext context, IReadOnlyList<StoryMessage> messages, CancellationToken token)
        {
            if (Fail) throw new InvalidOperationException("usage limit");
            Calls.Add((context, messages.ToList()));
            return Task.FromResult(messages.Select(m => m.Text == "thanks" ? null : "Did: " + m.Text).ToArray());
        }
    }

    private StoryService Service(FakeWriter writer) => new(writer.Write, Stories, claudeProjectsDir: Projects, codexSessionsDir: Codex)
    {
        SettleTime = TimeSpan.Zero,
        Backoff = TimeSpan.Zero,
        FirstStartSince = DateTimeOffset.UtcNow.AddHours(-1),
        SkipFolder = _ => false,
    };

    /// <summary>
    /// The real story keeper over this computer's live transcripts, from sessions begun in the last two hours, into
    /// C:\data\agenthub\tests\story-real (never the real story folder). Look at the .ndjson files it writes.
    /// </summary>
    [LiveFact("claude", "AGENTHUB_LIVE_STORY")]
    public async Task Live_the_story_keeper_writes_up_this_computers_live_sessions()
    {
        var root = @"C:\data\agenthub\tests\story-real";
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        using var service = new StoryService((c, m, t) => StoryWriter.WriteAsync(new ProcessRunner(), "claude", "haiku", c, m, t), root)
        {
            FirstStartSince = DateTimeOffset.UtcNow.AddHours(-2),
        };
        var written = await service.RunOnceAsync();
        Assert.Null(service.Problem);
        Assert.True(written > 0, "no live session with messages from the last two hours");
    }

    [Fact]
    public void Worktrees_of_one_repository_share_one_story_named_after_it()
    {
        var main = StoryStore.RepoOf(Repo);
        var wt = StoryStore.RepoOf(Worktree);
        Assert.Equal(main, wt);
        Assert.Equal("raptor", main.Name);
        Assert.Equal("feature/maps", GitFolder.Branch(Worktree));
        Assert.Equal(Repo, GitFolder.MainRoot(Worktree));
    }

    [Fact]
    public async Task Parallel_sessions_each_write_their_own_lines_into_the_repositorys_story()
    {
        var a = Transcript("session-a", Repo);
        var b = Transcript("session-b", Worktree);
        Say(a, Repo, "user", "Add a map layer for drill holes");
        Say(b, Worktree, "user", "Fix the flaky export test");
        var writer = new FakeWriter();
        using var service = Service(writer);

        Assert.Equal(2, await service.RunOnceAsync());

        Say(a, Repo, "assistant", "Done. Shall I also add a legend?");
        Say(a, Repo, "user", "yes");
        Say(b, Worktree, "user", "thanks");
        await service.RunOnceAsync();

        var story = StoryStore.BySession(Worktree, Stories);
        Assert.Equal(["Did: Add a map layer for drill holes", "Did: yes"], story["session-a.jsonl"].Select(e => e.Sentence));
        Assert.Equal(["Did: Fix the flaky export test"], story["session-b.jsonl"].Select(e => e.Sentence));
        Assert.Equal("feature/maps", story["session-b.jsonl"][0].Branch);

        // The bare "yes" went with the reply before it, and session A was reminded of its own story, not B's
        var yes = writer.Calls.Single(c => c.Messages.Any(m => m.Text == "yes"));
        Assert.Equal("Done. Shall I also add a legend?", yes.Messages.Single().ReplyBefore);
        Assert.Equal(["Did: Add a map layer for drill holes"], yes.Context.SessionSoFar);
    }

    [Fact]
    public async Task A_restart_carries_on_where_the_story_stopped_without_writing_anything_twice()
    {
        var a = Transcript("session-a", Repo);
        Say(a, Repo, "user", "First thing");
        var writer = new FakeWriter();
        using (var first = Service(writer)) await first.RunOnceAsync();

        Say(a, Repo, "user", "Second thing");
        using (var second = Service(writer)) await second.RunOnceAsync();

        Assert.Equal(["Did: First thing", "Did: Second thing"], StoryStore.BySession(Repo, Stories)["session-a.jsonl"].Select(e => e.Sentence));
    }

    [Fact]
    public async Task A_new_session_in_the_repository_is_told_the_story_so_far()
    {
        var a = Transcript("session-a", Repo);
        Say(a, Repo, "user", "Plan the reporting module");
        var writer = new FakeWriter();
        using var service = Service(writer);
        await service.RunOnceAsync();

        var c = Transcript("session-c", Worktree);
        Say(c, Worktree, "user", "Carry on from the handoff");
        await service.RunOnceAsync();

        var call = writer.Calls.Last();
        Assert.Empty(call.Context.SessionSoFar);
        Assert.Equal(["Did: Plan the reporting module"], call.Context.RepoSoFar);
    }

    [Fact]
    public async Task When_the_model_cannot_be_asked_nothing_is_lost_and_nothing_doubled()
    {
        var a = Transcript("session-a", Repo);
        Say(a, Repo, "user", "Keep me");
        var writer = new FakeWriter { Fail = true };
        using var service = Service(writer);

        Assert.Equal(0, await service.RunOnceAsync());
        Assert.Equal("usage limit", service.Problem);

        writer.Fail = false;
        Assert.Equal(1, await service.RunOnceAsync());
        Assert.Equal(0, await service.RunOnceAsync());
        Assert.Single(StoryStore.BySession(Repo, Stories)["session-a.jsonl"]);
    }

    [Fact]
    public async Task Messages_an_orchestrator_typed_and_housekeeping_commands_are_left_out()
    {
        var a = Transcript("session-a", Repo);
        Say(a, Repo, "user", "/clear");
        Say(a, Repo, "user", "Run the tests and report");
        Say(a, Repo, "user", "Owner's own words");
        var writer = new FakeWriter();
        using var service = new StoryService(writer.Write, Stories, text => text.StartsWith("Run the tests"), Projects, Codex)
        {
            SettleTime = TimeSpan.Zero,
            FirstStartSince = DateTimeOffset.UtcNow.AddHours(-1),
            SkipFolder = _ => false,
        };
        await service.RunOnceAsync();

        Assert.Equal(["Did: Owner's own words"], StoryStore.BySession(Repo, Stories)["session-a.jsonl"].Select(e => e.Sentence));
    }

    [Fact]
    public async Task A_session_begun_before_the_first_start_is_followed_from_its_end()
    {
        var a = Transcript("session-a", Repo);
        File.AppendAllText(a, Line("user", Repo, DateTimeOffset.UtcNow.AddDays(-2), "Old work, not written up") + "\n");
        File.AppendAllText(a, Line("assistant", Repo, DateTimeOffset.UtcNow.AddDays(-2), "Want me to merge it?") + "\n");
        var writer = new FakeWriter();
        using var service = Service(writer);
        await service.RunOnceAsync();
        Assert.Empty(writer.Calls);

        Say(a, Repo, "user", "go");
        await service.RunOnceAsync();
        var call = Assert.Single(writer.Calls);
        Assert.Equal("Want me to merge it?", call.Messages.Single().ReplyBefore);
    }

    [Fact]
    public async Task Only_one_copy_of_AgentHub_keeps_the_story_at_a_time()
    {
        var a = Transcript("session-a", Repo);
        Say(a, Repo, "user", "Something");
        var writer = new FakeWriter();
        using var first = Service(writer);
        using var second = Service(writer);
        await first.RunOnceAsync();
        Say(a, Repo, "user", "Something else");
        Assert.Equal(0, await second.RunOnceAsync());
        first.Dispose();
        Assert.Equal(1, await second.RunOnceAsync());
    }
}
