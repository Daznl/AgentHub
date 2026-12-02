using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentHub.Services.History;
using AgentHub.Services.Instructions;
using AgentHub.Services.Story;

namespace AgentHub.Services.Projects;

/// <summary>One step of a session's task, and whether the session got it done.</summary>
public sealed record SessionStep(string Title, bool Done);

/// <summary>What a session was for, as a task: its title, its steps, whether its aim was reached, or nothing worth a task.</summary>
public sealed record SessionTask(string Title, bool Finished, IReadOnlyList<SessionStep> Steps, bool Skip);

/// <summary>One thing the owner said in a session, with the agent's last answer to it (what it did).</summary>
public sealed record SessionTurn(DateTimeOffset? Time, string Prompt, string? Answer);

/// <summary>
/// Turns one coding session into a task for the Projects window, the way the repository story writes its sentences:
/// Claude Code in print mode on the owner's login (small model, no tools, no settings), from a bounded digest of the
/// owner's prompts and the first lines of the agent's answers. Never the whole transcript.
/// </summary>
public static class SessionTasks
{
    public const int MaxTurns = 40;
    public const int FirstTurns = 8;
    public const int MaxPromptChars = 400;
    public const int MaxAnswerChars = 250;
    public const int MaxStepChars = 90;

    public const string SystemPrompt =
        "You turn one coding session (the owner working with Claude Code or Codex in one project) into a task for the owner's project tracker. " +
        "You get the owner's messages in order, each with the start of the agent's last answer to it, which says what was done. " +
        "Write: a title, what the session set out to do, starting with a verb, at most 8 words, concrete (\"Build the project roots window\", \"Fix the drill-hole load timeout\"); " +
        "steps, 1 to 6 sub-tasks the owner asked for, in order, each at most 10 words starting with a verb, done true when the answers show it was done; " +
        "finished, true when the session's main aim was reached. Plain words, no Markdown, never \"the user\". " +
        "Questions and decisions are steps only when they changed the work. " +
        "Leave out Git and GitHub housekeeping (branches, commits, pushes, pull requests, merges, checks): the owner tracks the work, not how it reached GitHub. " +
        "Set skip true when the session holds nothing worth a task: only a greeting, a test message, or abandoned at the first message.";

    public const string Schema =
        "{\"type\":\"object\",\"properties\":{" +
        "\"title\":{\"type\":\"string\"},\"finished\":{\"type\":\"boolean\"},\"skip\":{\"type\":\"boolean\"}," +
        "\"steps\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"title\":{\"type\":\"string\"},\"done\":{\"type\":\"boolean\"}},\"required\":[\"title\",\"done\"]}}}," +
        "\"required\":[\"title\",\"finished\",\"skip\",\"steps\"]}";

    /// <summary>The owner's messages of a transcript, each with the agent's last reply before the next message.</summary>
    public static List<SessionTurn> ReadTurns(SessionSummary session)
    {
        var (entries, _) = SessionHistoryReader.ReadEntries(session.FilePath, session.Agent);
        return Turns(entries);
    }

    public static List<SessionTurn> Turns(IEnumerable<HistoryEntry> entries)
    {
        var turns = new List<SessionTurn>();
        DateTimeOffset? time = null;
        string? prompt = null, answer = null;
        void Flush()
        {
            if (prompt is not null) turns.Add(new SessionTurn(time, prompt, answer));
            prompt = answer = null;
        }
        foreach (var e in entries)
        {
            if (e.IsSubAgent) continue;
            if (e.Kind == HistoryKind.Prompt && StoryWriter.IsOwnerMessage(e.Text))
            {
                Flush();
                prompt = e.Text;
                time = e.Timestamp;
            }
            // The last reply before the next message is where the agent says what it did: the plain part, not the working.
            else if (e.Kind == HistoryKind.Reply && prompt is not null && e.Text.Trim().Length > 0) answer = e.Text;
        }
        Flush();
        return turns;
    }

    /// <summary>The request: the project, the session's dates, and at most <see cref="MaxTurns"/> turns (the first few and the latest), each cut short.</summary>
    public static string BuildRequest(string project, SessionSummary session, IReadOnlyList<SessionTurn> turns)
    {
        var sb = new StringBuilder();
        sb.Append("Project: ").Append(project).Append('\n');
        sb.Append("Session: ").Append(session.Agent == Context.ContextSource.Codex ? "Codex" : "Claude Code")
          .Append(", ").Append(session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
          .Append(" to ").Append(session.LastActivity.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
          .Append(", ").Append(turns.Count).Append(" messages from the owner\n");
        var shown = turns.Count <= MaxTurns ? turns.Select((t, i) => (t, i)).ToList()
            : turns.Select((t, i) => (t, i)).Where(p => p.i < FirstTurns || p.i >= turns.Count - (MaxTurns - FirstTurns)).ToList();
        var last = -1;
        foreach (var (turn, i) in shown)
        {
            if (last >= 0 && i != last + 1) sb.Append("\n(").Append(i - last - 1).Append(" messages left out)\n");
            last = i;
            sb.Append("\n[").Append(i + 1).Append("] Owner: ").Append(StoryWriter.OneLine(turn.Prompt, MaxPromptChars)).Append('\n');
            if (turn.Answer is { Length: > 0 } a) sb.Append("    Agent: ").Append(StoryWriter.OneLine(a, MaxAnswerChars)).Append('\n');
        }
        return sb.ToString();
    }

    public static SessionTask Read(JsonElement reply)
    {
        string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        bool B(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        var steps = new List<SessionStep>();
        if (reply.TryGetProperty("steps", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var s in list.EnumerateArray())
                if (StoryWriter.OneLine(S(s, "title"), MaxStepChars) is { Length: > 0 } title) steps.Add(new SessionStep(title, B(s, "done")));
        var taskTitle = StoryWriter.OneLine(S(reply, "title"), MaxStepChars);
        return new SessionTask(taskTitle, B(reply, "finished"), steps, B(reply, "skip") || taskTitle.Length == 0);
    }

    /// <summary>Asks Claude Code; throws as <see cref="ClaudePrint.RunAsync"/> does.</summary>
    public static async Task<SessionTask> SummariseAsync(ProcessRunner runner, string claudeCommand, string? model, string request, CancellationToken cancel)
    {
        using var reply = await ClaudePrint.RunAsync(runner, claudeCommand, SystemPrompt, Schema, request, cancel, model, TimeSpan.FromMinutes(3));
        return Read(reply.RootElement);
    }
}
