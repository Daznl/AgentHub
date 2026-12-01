using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentHub.Services.Story;

/// <summary>
/// One line of a repository's story: one sentence on what the owner did with one message, in the session (transcript
/// file name) it was sent in. Sessions running side by side in the same repository write to the same story; each line
/// says which session and which folder (worktree, clone) it came from.
/// </summary>
public sealed record StoryEntry(
    [property: JsonPropertyName("time")] DateTimeOffset Time,
    [property: JsonPropertyName("session")] string Session,
    [property: JsonPropertyName("agent")] string Agent,
    [property: JsonPropertyName("folder")] string Folder,
    [property: JsonPropertyName("branch")] string? Branch,
    [property: JsonPropertyName("sentence")] string Sentence,
    [property: JsonPropertyName("prompt")] string Prompt);

/// <summary>Which story a folder belongs to: the repository it is in, named for people and keyed so every clone and worktree of it agrees.</summary>
public sealed record StoryRepo(string Key, string Name, string FileName);

/// <summary>
/// The stories on disk: one JSON-lines file per repository under <see cref="Root"/>, appended to and never rewritten.
/// A repository is keyed by its <c>origin</c> URL, so its worktrees, a second clone and a copy on another computer all
/// continue the same story; a repository without a remote (or a folder outside Git) by its main folder's path.
/// </summary>
public static class StoryStore
{
    public const string DefaultRoot = @"C:\data\agenthub\story";

    /// <summary>The stories' folder; <c>AGENTHUB_STORY_DIR</c> moves it (tests, a second copy of AgentHub).</summary>
    public static string Root => Environment.GetEnvironmentVariable("AGENTHUB_STORY_DIR") is { Length: > 0 } custom ? custom : DefaultRoot;

    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The story a folder's work goes into.</summary>
    public static StoryRepo RepoOf(string folder)
    {
        var root = GitFolder.MainRoot(folder);
        var origin = GitFolder.OriginUrl(folder);
        var key = origin is not null ? NormaliseRemote(origin) : root.ToLowerInvariant();
        var name = origin is not null ? NameOfRemote(key) : Path.GetFileName(root);
        if (string.IsNullOrWhiteSpace(name)) name = "folder";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..8].ToLowerInvariant();
        return new StoryRepo(key, name, $"{Slug(name)}-{hash}.ndjson");
    }

    public static string PathOf(StoryRepo repo, string? root = null) => Path.Combine(root ?? Root, repo.FileName);

    /// <summary>
    /// <c>https://github.com/Owner/Repo.git</c>, <c>git@github.com:Owner/Repo</c> and <c>ssh://git@github.com/Owner/Repo</c>
    /// are one repository: host and path, lower case, without the scheme, user, <c>.git</c> or trailing slash.
    /// </summary>
    public static string NormaliseRemote(string url)
    {
        var u = url.Trim();
        var scheme = u.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) u = u[(scheme + 3)..];
        else if (u.IndexOf(':') is var colon and > 1 && !u.Contains('\\')) u = u[..colon] + "/" + u[(colon + 1)..]; // scp-like git@host:path
        var at = u.IndexOf('@');
        if (at >= 0 && at < (u.IndexOf('/') is var slash and >= 0 ? slash : u.Length)) u = u[(at + 1)..];
        u = u.Replace('\\', '/').TrimEnd('/');
        if (u.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) u = u[..^4];
        return u.ToLowerInvariant();
    }

    private static string NameOfRemote(string normalised) => normalised[(normalised.LastIndexOf('/') + 1)..];

    private static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        var slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? "repo" : slug.Length > 40 ? slug[..40] : slug;
    }

    /// <summary>Adds lines to a story. Only opening the file is retried (another process may hold it a moment), so no line is written twice.</summary>
    public static async Task AppendAsync(string path, IEnumerable<StoryEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var text = new StringBuilder();
        foreach (var e in entries) text.Append(JsonSerializer.Serialize(e, Json)).Append('\n');
        if (text.Length == 0) return;
        await Hosting.SharedFile.AppendAsync(path, text.ToString());
    }

    /// <summary>Every entry in a story, in file order; lines that do not parse are skipped. Empty when there is no story yet.</summary>
    public static List<StoryEntry> Read(string path)
    {
        var entries = new List<StoryEntry>();
        try
        {
            if (!File.Exists(path)) return entries;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                try
                {
                    if (JsonSerializer.Deserialize<StoryEntry>(line, Json) is { Sentence.Length: > 0 } e) entries.Add(e);
                }
                catch (JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return entries;
    }

    /// <summary>The story of the repository <paramref name="folder"/> is in, grouped by session (transcript file name), each in time order.</summary>
    public static Dictionary<string, List<StoryEntry>> BySession(string folder, string? root = null) =>
        Read(PathOf(RepoOf(folder), root))
            .GroupBy(e => e.Session, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.Time).ToList(), StringComparer.OrdinalIgnoreCase);
}
