using System.Text.Json;
using AgentHub.Services.Context;
using AgentHub.Services.History;

namespace AgentHub.Services.Story;

/// <summary>
/// The story keeper: runs beside every coding session on this computer (Cockpit panes, Windows Terminal, anywhere) and
/// turns each message the owner sends into one sentence in that repository's story (<see cref="StoryStore"/>). It reads
/// only what is new in each live transcript, from where it stopped, and only the owner's messages plus the end of the
/// agent reply before each; it remembers its place across restarts, so a new session or a new start of AgentHub carries
/// the story on. Sessions running side by side are tailed separately and each line names its session. Only one copy of
/// AgentHub writes at a time (a lock file); another copy waits and takes over when the first closes.
/// </summary>
public sealed class StoryService : IDisposable
{
    /// <summary>Writes the sentences for one batch of messages: the model call, replaceable in tests.</summary>
    public delegate Task<string?[]> SentenceWriter(StoryContext context, IReadOnlyList<StoryMessage> messages, CancellationToken cancellationToken);

    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(20);
    /// <summary>A transcript written to this recently is followed.</summary>
    public static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(30);
    /// <summary>After a failed model call (not signed in, usage limit, offline), wait this long before trying again.</summary>
    public TimeSpan Backoff { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>On the first start (no state saved), sessions begun before this are followed from their end. Now, unless a test says otherwise.</summary>
    public DateTimeOffset? FirstStartSince { get; init; }
    /// <summary>Folders whose sessions are never followed: AgentHub's own sessions and temporary folders.</summary>
    public Func<string, bool> SkipFolder { get; init; } = folder => SessionFolderDiscovery.IsAgentHubOwn(folder) || SessionFolderDiscovery.IsTemporary(folder);
    /// <summary>How much of the end of a transcript seen for the first time is read, to know the reply the next message answers.</summary>
    private const long TailProbeBytes = 256 * 1024;
    /// <summary>A message younger than this waits for the next pass.</summary>
    public TimeSpan SettleTime { get; init; } = TimeSpan.FromSeconds(5);

    private readonly SentenceWriter _writer;
    private readonly string _root;
    private readonly string _claudeProjectsDir;
    private readonly string _codexSessionsDir;
    private readonly Func<string, bool> _sentByAgentHub;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private FileStream? _lock;
    private StoryState? _state;
    private DateTimeOffset _retryAfter = DateTimeOffset.MinValue;
    private Task? _loop;

    /// <param name="sentByAgentHub">True for a message an orchestrator typed into a session: not the owner's, so not in the story.</param>
    public StoryService(SentenceWriter writer, string? root = null, Func<string, bool>? sentByAgentHub = null,
        string? claudeProjectsDir = null, string? codexSessionsDir = null)
    {
        _writer = writer;
        _root = root ?? StoryStore.Root;
        _sentByAgentHub = sentByAgentHub ?? (_ => false);
        _claudeProjectsDir = claudeProjectsDir ?? SessionContextReader.ClaudeProjectsDir;
        _codexSessionsDir = codexSessionsDir ?? SessionContextReader.CodexSessionsDir;
    }

    /// <summary>The story keeper on the owner's Claude Code login, with the given model (a cheap one: a sentence needs little).</summary>
    public static StoryService ForClaude(ProcessRunner runner, Func<string> claudeCommand, string? model, Func<string, bool>? sentByAgentHub = null) =>
        new((context, messages, token) => StoryWriter.WriteAsync(runner, claudeCommand(), model, context, messages, token), sentByAgentHub: sentByAgentHub);

    public string Root => _root;
    /// <summary>The last failure, for the status line; null while all is well.</summary>
    public string? Problem { get; private set; }
    /// <summary>Raised (on a background thread) after sentences were added to a story, with its path.</summary>
    public event Action<string>? StoryChanged;

    public void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(Tick);
        do
        {
            try { await RunOnceAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // A background loop must outlive any one bad file; the next tick tries again
                Problem = ex.Message;
                Log("problem: " + ex);
            }
        } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
    }

    /// <summary>One pass: every live transcript's new messages become sentences. Returns how many sentences were written.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken)) return 0;
        try
        {
            if (!TakeLock()) return 0; // another AgentHub keeps the story
            if (DateTimeOffset.UtcNow < _retryAfter) return 0;
            var state = _state ??= StoryState.Load(StatePath, FirstStartSince);
            var written = 0;
            foreach (var (path, agent) in FindLive())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    written += await FollowAsync(state, path, agent, cancellationToken);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException
                                               || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    // The model could not be asked (signed out, usage limit, timeout): the place is kept, nothing is lost
                    Problem = ex.Message;
                    _retryAfter = DateTimeOffset.UtcNow + Backoff;
                    Log($"{Path.GetFileName(path)}: {ex.Message}");
                    break;
                }
            }
            state.Prune(DateTimeOffset.UtcNow);
            state.Save(StatePath);
            if (written > 0 && _retryAfter < DateTimeOffset.UtcNow) Problem = null;
            return written;
        }
        finally
        {
            _gate.Release();
        }
    }

    private string StatePath => Path.Combine(_root, "state.json");

    private bool TakeLock()
    {
        if (_lock is not null) return true;
        try
        {
            Directory.CreateDirectory(_root);
            _lock = new FileStream(Path.Combine(_root, "story.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Claude Code and Codex transcripts written within <see cref="LiveWindow"/>.</summary>
    private List<(string Path, ContextSource Agent)> FindLive()
    {
        var since = DateTime.UtcNow - LiveWindow;
        var found = new List<(string, ContextSource)>();
        try
        {
            if (Directory.Exists(_claudeProjectsDir))
                foreach (var dir in Directory.EnumerateDirectories(_claudeProjectsDir))
                    foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl", SearchOption.TopDirectoryOnly))
                        if (File.GetLastWriteTimeUtc(file) >= since) found.Add((file, ContextSource.ClaudeCode));
            foreach (var day in new[] { DateTime.Now, DateTime.Now.AddDays(-1) })
            {
                var dir = Path.Combine(_codexSessionsDir, day.ToString("yyyy"), day.ToString("MM"), day.ToString("dd"));
                if (Directory.Exists(dir))
                    foreach (var file in Directory.EnumerateFiles(dir, "rollout-*.jsonl"))
                        if (File.GetLastWriteTimeUtc(file) >= since) found.Add((file, ContextSource.Codex));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = ex.Message; }
        return found;
    }

    /// <summary>Reads what is new in one transcript and writes a sentence for each of the owner's messages in it.</summary>
    private async Task<int> FollowAsync(StoryState state, string path, ContextSource agent, CancellationToken token)
    {
        var length = new FileInfo(path).Length;
        if (!state.Transcripts.TryGetValue(path, out var t))
        {
            t = FirstSight(state, path, agent, length);
            state.Transcripts[path] = t;
        }
        t.Seen = DateTimeOffset.UtcNow;
        if (t.Pending)
        {
            if (SessionHistoryReader.Summarise(path, agent)?.Folder is not { } found) return 0;
            t.Pending = false;
            t.Folder = found;
            t.Ignored = SkipFolder(found);
        }
        if (t.Ignored || t.Folder is null || length == t.Offset) return 0;
        if (length < t.Offset) { t.Offset = 0; t.Done = 0; } // replaced

        var (entries, next) = SessionHistoryReader.ReadEntries(path, agent, t.Offset);
        var lastReply = t.LastReply;
        var messages = new List<StoryMessage>();
        foreach (var e in entries)
        {
            if (e.IsSubAgent) continue;
            if (e.Kind == HistoryKind.Reply) lastReply = e.Text;
            else if (e.Kind == HistoryKind.Prompt && StoryWriter.IsOwnerMessage(e.Text) && !_sentByAgentHub(e.Text))
                messages.Add(new StoryMessage(e.Timestamp ?? DateTimeOffset.UtcNow, e.Text, lastReply));
        }

        var written = 0;
        var pending = messages.Skip(t.Done).ToList();
        // A message only just sent may be one an orchestrator typed and has not been noted yet: wait for the next pass
        if (pending.Any(m => DateTimeOffset.UtcNow - m.Time < SettleTime)) return 0;
        if (pending.Count > 0)
        {
            var folder = t.Folder;
            var repo = StoryStore.RepoOf(folder);
            var storyPath = StoryStore.PathOf(repo, _root);
            var story = StoryStore.Read(storyPath);
            var session = Path.GetFileName(path);
            var sessionSoFar = story.Where(s => s.Session.Equals(session, StringComparison.OrdinalIgnoreCase)).Select(s => s.Sentence).ToList();
            var repoSoFar = story.Select(s => s.Sentence).TakeLast(StoryWriter.StorySoFar).ToList();
            var branch = GitFolder.Branch(folder);
            foreach (var batch in pending.Chunk(StoryWriter.MaxMessagesPerRequest))
            {
                var context = new StoryContext(repo.Name, folder, branch, sessionSoFar.TakeLast(StoryWriter.StorySoFar).ToList(), repoSoFar);
                var sentences = await _writer(context, batch, token);
                var lines = batch.Select((m, i) => (m, s: i < sentences.Length ? sentences[i] : null))
                    .Where(x => x.s is not null)
                    .Select(x => new StoryEntry(x.m.Time, session, agent == ContextSource.Codex ? "codex" : "claude", folder, branch, x.s!,
                        StoryWriter.OneLine(x.m.Text, 160)))
                    .ToList();
                await StoryStore.AppendAsync(storyPath, lines);
                sessionSoFar.AddRange(lines.Select(l => l.Sentence));
                t.Done += batch.Length;
                written += lines.Count;
                state.Save(StatePath); // a failure in the next batch must not write these again
                if (lines.Count > 0) StoryChanged?.Invoke(storyPath);
            }
        }
        t.Offset = next;
        t.Done = 0;
        t.LastReply = lastReply is null ? null : Tail(lastReply, StoryWriter.MaxReplyChars * 2);
        return written;
    }

    /// <summary>
    /// A transcript the story has not followed yet. One that began before the story keeper's first start is followed from
    /// its end (its past is not written up); one that began since, from its start. Sessions in AgentHub's own scratch
    /// folders and temporary folders are never followed.
    /// </summary>
    private TranscriptState FirstSight(StoryState state, string path, ContextSource agent, long length)
    {
        var summary = SessionHistoryReader.Summarise(path, agent);
        var folder = summary?.Folder;
        var t = new TranscriptState { Folder = folder, Seen = DateTimeOffset.UtcNow };
        if (summary is null)
        {
            // Nothing said in it yet (a session just opened): follow it from the start, the folder comes with its first prompt
            t.Offset = 0;
            t.Folder = null;
            t.Pending = true;
            return t;
        }
        if (string.IsNullOrWhiteSpace(folder) || SkipFolder(folder))
        {
            t.Ignored = true;
            return t;
        }
        if (summary.StartedAt >= state.Since) return t;
        // Begun before: from the end, knowing the last reply in case the next message is a bare "yes"
        var (tail, _) = SessionHistoryReader.ReadEntries(path, agent, Math.Max(0, length - TailProbeBytes));
        t.LastReply = tail.LastOrDefault(e => e.Kind == HistoryKind.Reply && !e.IsSubAgent)?.Text is { } reply ? Tail(reply, StoryWriter.MaxReplyChars * 2) : null;
        t.Offset = length;
        return t;
    }

    private static string Tail(string text, int max) => text.Length <= max ? text : text[^max..];

    private void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(_root);
            File.AppendAllText(Path.Combine(_root, "story-service.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _lock?.Dispose();
        _lock = null;
    }

    // ---------------------------------------------------------------- state

    /// <summary>Where the story keeper stands in each transcript, kept in <c>state.json</c> so a restart carries on.</summary>
    internal sealed class StoryState
    {
        /// <summary>When the story keeper first ran on this computer: sessions begun before are followed from their end.</summary>
        public DateTimeOffset Since { get; set; } = DateTimeOffset.UtcNow;
        public Dictionary<string, TranscriptState> Transcripts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public static StoryState Load(string path, DateTimeOffset? since = null)
        {
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize<StoryState>(File.ReadAllText(path)) is { } state)
                {
                    state.Transcripts = new Dictionary<string, TranscriptState>(state.Transcripts ?? [], StringComparer.OrdinalIgnoreCase);
                    return state;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            return new StoryState { Since = since ?? DateTimeOffset.UtcNow };
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            Hosting.SharedFile.Replace(temp, path); // antivirus and the indexer hold a fresh file for a moment
        }

        /// <summary>Transcripts gone, or quiet for a fortnight, are forgotten.</summary>
        public void Prune(DateTimeOffset now)
        {
            foreach (var (path, t) in Transcripts.ToList())
                if (now - t.Seen > TimeSpan.FromDays(14) || !File.Exists(path)) Transcripts.Remove(path);
        }
    }

    internal sealed class TranscriptState
    {
        /// <summary>Bytes of the transcript already read.</summary>
        public long Offset { get; set; }
        /// <summary>Owner's messages after <see cref="Offset"/> already written up (a batch failed part-way through).</summary>
        public int Done { get; set; }
        /// <summary>The end of the agent's latest reply, for a short message that follows it.</summary>
        public string? LastReply { get; set; }
        public string? Folder { get; set; }
        /// <summary>Not followed: AgentHub's own or a temporary folder.</summary>
        public bool Ignored { get; set; }
        /// <summary>Seen before its first prompt; its folder is not known yet.</summary>
        public bool Pending { get; set; }
        public DateTimeOffset Seen { get; set; }
    }
}
