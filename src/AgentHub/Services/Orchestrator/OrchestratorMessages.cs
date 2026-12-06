namespace AgentHub.Services.Orchestrator;

/// <summary>Texts AgentHub itself types into a worker session, and the cuts applied to what the orchestrator is sent.</summary>
public static class OrchestratorMessages
{
    /// <summary>Longest worker reply passed on; the end of a reply carries the summary, so the middle is cut.</summary>
    public const int MaxWorkerReplyChars = 8000;
    public const int MaxHandoffChars = 8000;

    /// <summary>Sent to the worker by AgentHub (not the orchestrator) when a handoff is due.</summary>
    public const string HandoffPrompt =
        "[AGENTHUB] Time to hand off: this session ends after this turn and a fresh session continues from your notes. Stop starting new work. " +
        "Run the tests, commit, and rewrite .agenthub/handoff.md so a newcomer can continue: what was built, architecture notes, test status, " +
        "decisions made, and the next tasks in order. Then end your turn.";

    /// <summary>
    /// Added by AgentHub to the first instruction each Claude Code worker session gets. Claude Code's question box
    /// (AskUserQuestion) waits on screen for a key press: it ends no turn and is not in the transcript until answered, so the
    /// orchestrator never sees it (live run 2026-12-06, Stage 4d Oil shocks: a "Stale rule" question sat unseen for 8 hours).
    /// A question in the reply ends the turn, and the orchestrator answers it or takes it to the owner.
    /// </summary>
    public const string AskInReplyNote =
        "[AGENTHUB] Don't use the question box (AskUserQuestion) in this session. When something needs a decision, put the question " +
        "in your reply, with the options and your recommendation, and end your turn; the answer comes as your next message.";

    /// <summary>The Claude Code tool the worker may not use: its questions must come in its reply.</summary>
    public const string QuestionBoxTool = "AskUserQuestion";

    /// <summary>
    /// <paramref name="commandLine"/> with Claude Code's question box turned off (<c>--disallowedTools AskUserQuestion</c>, added
    /// at the end because the flag takes a list); unchanged for other CLIs or when the tool is already named.
    /// </summary>
    public static string WithoutQuestionBox(string commandLine)
    {
        if (Context.SessionContextReader.DetectSource(commandLine) != Context.ContextSource.ClaudeCode) return commandLine;
        if (commandLine.Contains(QuestionBoxTool, StringComparison.OrdinalIgnoreCase)) return commandLine;
        return commandLine.TrimEnd() + " --disallowedTools " + QuestionBoxTool;
    }

    /// <summary>Shortens text to about <paramref name="max"/> characters, keeping the start (and the end, when <paramref name="keepTail"/>).</summary>
    public static string Cut(string text, int max, bool keepTail)
    {
        if (text.Length <= max) return text;
        if (!keepTail) return text[..max].TrimEnd() + "\n…(cut)";
        var head = max / 4;
        var tail = max - head;
        return text[..head].TrimEnd() + "\n…(middle cut)…\n" + text[^tail..].TrimStart();
    }

    /// <summary>A file-name-safe slug of <paramref name="text"/>: lower-case letters and digits, dashes between words, at most 40 characters.</summary>
    public static string Slug(string text)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        return slug.Length == 0 ? "orchestrator" : slug;
    }
}
