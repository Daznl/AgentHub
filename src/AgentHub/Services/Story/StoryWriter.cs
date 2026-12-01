using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentHub.Services.Instructions;

namespace AgentHub.Services.Story;

/// <summary>One message the owner sent, waiting for its sentence: the text, and the end of the agent's reply just before it.</summary>
public sealed record StoryMessage(DateTimeOffset Time, string Text, string? ReplyBefore);

/// <summary>What the writer is told about where the messages were sent, so a sentence can carry on the story.</summary>
public sealed record StoryContext(string RepoName, string Folder, string? Branch, IReadOnlyList<string> SessionSoFar, IReadOnlyList<string> RepoSoFar);

/// <summary>
/// Turns the owner's messages into one sentence each, through Claude Code in print mode on the owner's login (no API
/// key, no tools). Every request is small and stands alone: the messages themselves (pastes cut), the end of the
/// agent's previous reply only for a message too short to say what it means ("yes", "do it"), and the last few
/// sentences of the story so far. Never a transcript, so a long session can never swamp it.
/// </summary>
public static class StoryWriter
{
    /// <summary>Messages per request; more are sent in further requests.</summary>
    public const int MaxMessagesPerRequest = 8;
    /// <summary>Start of a message kept (a pasted log or document is cut).</summary>
    public const int MaxMessageChars = 1200;
    /// <summary>End of the previous reply kept: where an agent sums up and asks its question.</summary>
    public const int MaxReplyChars = 600;
    /// <summary>A message shorter than this may not say what it means alone, so the reply before it goes with it.</summary>
    public const int UnclearBelowChars = 200;
    /// <summary>Sentences of the story so far sent for continuity.</summary>
    public const int StorySoFar = 4;
    public const int MaxSentenceChars = 300;

    /// <summary>Client commands that change nothing in the work itself: no sentence.</summary>
    private static readonly HashSet<string> QuietCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "/clear", "/compact", "/model", "/config", "/resume", "/exit", "/quit", "/help", "/cost", "/status", "/login", "/logout",
        "/fast", "/context", "/usage", "/permissions", "/doctor", "/theme", "/vim", "/terminal-setup", "/ide", "/statusline",
        "/mcp", "/agents", "/hooks", "/memory", "/export", "/rewind", "/approvals", "/skills", "/plugin", "/feedback", "/release-notes",
    };

    /// <summary>
    /// Whether a prompt is something the owner said to the agent: not AgentHub's own messages, shell commands, image
    /// notes or client housekeeping commands.
    /// </summary>
    public static bool IsOwnerMessage(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return false;
        if (t.StartsWith("[AGENTHUB]", StringComparison.Ordinal)) return false;
        if (t.StartsWith("! ", StringComparison.Ordinal)) return false;
        if (t.StartsWith('[') && t.EndsWith("attached]", StringComparison.Ordinal)) return false;
        if (t.StartsWith('/'))
        {
            var command = t.Split([' ', '\n'], 2)[0];
            if (QuietCommands.Contains(command)) return false;
        }
        return true;
    }

    public static bool IsUnclear(string text) => text.Trim().Length < UnclearBelowChars;

    public const string SystemPrompt =
        "You keep a running story of what the owner of a code repository is doing with their coding agents (Claude Code, Codex). " +
        "You are given the owner's latest messages to an agent, numbered. For each, write ONE sentence on what the owner did with it: " +
        "what they asked for, decided, approved, corrected or reported. Past tense, start with the verb, no subject " +
        "(\"Asked for a story agent beside every session that…\", \"Approved the plan to split the pull request\", \"Reported that the tree was empty on first open\"). " +
        "Plain words, at most 25 words, concrete: name the feature, file, bug or decision. Never \"the user\", never quote the message whole, no Markdown. " +
        "A short message (\"yes\", \"do it\", \"option 2\") comes with the end of the agent's reply before it: use that reply to say what was agreed. " +
        "Use the story so far only to keep the thread and avoid repeating it; describe only the new messages. " +
        "Some messages carry nothing worth a line (thanks, a lone \"continue\" with nothing to continue, a typo): give them an empty sentence. " +
        "Reply with one item per numbered message.";

    public const string Schema =
        "{\"type\":\"object\",\"properties\":{\"sentences\":{\"type\":\"array\",\"items\":{\"type\":\"object\"," +
        "\"properties\":{\"n\":{\"type\":\"integer\"},\"sentence\":{\"type\":\"string\"}},\"required\":[\"n\",\"sentence\"]}}},\"required\":[\"sentences\"]}";

    /// <summary>The request for up to <see cref="MaxMessagesPerRequest"/> messages, bounded whatever they hold.</summary>
    public static string BuildRequest(StoryContext context, IReadOnlyList<StoryMessage> messages)
    {
        var sb = new StringBuilder();
        sb.Append("Repository: ").Append(context.RepoName).Append('\n');
        sb.Append("Session folder: ").Append(Path.GetFileName(context.Folder.TrimEnd('\\', '/')));
        if (context.Branch is { Length: > 0 } branch) sb.Append(" · branch ").Append(branch);
        sb.Append("\n\n");

        if (context.SessionSoFar.Count > 0)
        {
            sb.Append("This session's story so far (latest last):\n");
            foreach (var s in context.SessionSoFar.TakeLast(StorySoFar)) sb.Append("- ").Append(OneLine(s, MaxSentenceChars)).Append('\n');
            sb.Append('\n');
        }
        else if (context.RepoSoFar.Count > 0)
        {
            sb.Append("A new session. The repository's story so far, from earlier sessions (latest last):\n");
            foreach (var s in context.RepoSoFar.TakeLast(StorySoFar)) sb.Append("- ").Append(OneLine(s, MaxSentenceChars)).Append('\n');
            sb.Append('\n');
        }

        sb.Append("New messages from the owner:\n");
        for (var i = 0; i < messages.Count && i < MaxMessagesPerRequest; i++)
        {
            var m = messages[i];
            sb.Append($"\n[{i + 1}] {m.Time.ToLocalTime().ToString("ddd HH:mm", CultureInfo.InvariantCulture)}\n");
            if (IsUnclear(m.Text) && m.ReplyBefore is { Length: > 0 } reply)
                sb.Append("Agent's reply just before (end of it): ").Append(Tail(reply, MaxReplyChars)).Append('\n');
            sb.Append("Owner's message: ").Append(Head(m.Text, MaxMessageChars)).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>The sentence for each message (by position), from the writer's reply; null where it gave none or an empty one.</summary>
    public static string?[] ReadReply(JsonElement reply, int count)
    {
        var sentences = new string?[count];
        if (!reply.TryGetProperty("sentences", out var list) || list.ValueKind != JsonValueKind.Array) return sentences;
        foreach (var item in list.EnumerateArray())
        {
            if (!item.TryGetProperty("n", out var n) || n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out var index)) continue;
            if (index < 1 || index > count) continue;
            var text = item.TryGetProperty("sentence", out var s) && s.ValueKind == JsonValueKind.String ? OneLine(s.GetString() ?? "", MaxSentenceChars) : "";
            sentences[index - 1] = text.Length == 0 ? null : text;
        }
        return sentences;
    }

    /// <summary>Asks Claude Code for the sentences; throws as <see cref="ClaudePrint.RunAsync"/> does.</summary>
    public static async Task<string?[]> WriteAsync(ProcessRunner runner, string claudeCommand, string? model, StoryContext context,
        IReadOnlyList<StoryMessage> messages, CancellationToken cancellationToken)
    {
        using var reply = await ClaudePrint.RunAsync(runner, claudeCommand, SystemPrompt, Schema, BuildRequest(context, messages), cancellationToken,
            model, TimeSpan.FromMinutes(3));
        return ReadReply(reply.RootElement, Math.Min(messages.Count, MaxMessagesPerRequest));
    }

    public static string OneLine(string text, int max)
    {
        var flat = string.Join(' ', text.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return flat.Length <= max ? flat : flat[..max].TrimEnd() + "…";
    }

    private static string Head(string text, int max)
    {
        var t = text.Trim();
        return t.Length <= max ? t : t[..max].TrimEnd() + $" …(cut, {t.Length - max:N0} more characters)";
    }

    private static string Tail(string text, int max)
    {
        var t = OneLine(text, int.MaxValue);
        return t.Length <= max ? t : "…" + t[^max..].TrimStart();
    }
}
