using System.Security.Cryptography;
using System.Text.Json;
using AgentHub.Hosting;

namespace AgentHub.Services.Projects;

/// <summary>
/// The projects on this computer: one JSON file per project, <c>&lt;id&gt;.json</c> under <see cref="Root"/>, holding the
/// project and its whole tree of tasks. Every change goes through <see cref="Change"/>, which reads the file again first
/// when someone else (another AgentHub copy, a hand edit) changed it, so a change never writes over theirs. Writes go to a
/// temporary file and replace the old one, so a failure never leaves half a file. Deleting moves the file to
/// <c>deleted\</c>, never erases it.
/// </summary>
public sealed class ProjectStore
{
    public const string DefaultRoot = @"C:\data\agenthub\projects";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Dictionary<string, (PlanNode Project, string Hash)> _projects = new(StringComparer.OrdinalIgnoreCase);

    public ProjectStore(string? root = null)
    {
        Root = root ?? DefaultFolder;
    }

    /// <summary>The default folder; <c>AGENTHUB_PROJECTS_DIR</c> moves it (tests, a second copy of AgentHub).</summary>
    public static string DefaultFolder => Environment.GetEnvironmentVariable("AGENTHUB_PROJECTS_DIR") is { Length: > 0 } custom ? custom : DefaultRoot;

    public string Root { get; }

    /// <summary>Every project read, oldest first.</summary>
    public IReadOnlyList<PlanNode> Projects => [.. _projects.Values.Select(p => p.Project).OrderBy(p => p.Created).ThenBy(p => p.Id, StringComparer.Ordinal)];

    public string PathOf(string id) => Path.Combine(Root, id + ".json");

    /// <summary>Reads every project file again. Files that do not parse are skipped and named in the result.</summary>
    public IReadOnlyList<string> Load()
    {
        _projects.Clear();
        var unreadable = new List<string>();
        if (!Directory.Exists(Root)) return unreadable;
        foreach (var path in Directory.EnumerateFiles(Root, "*.json"))
        {
            if (Read(path) is { } read) _projects[read.Project.Id] = read;
            else unreadable.Add(path);
        }
        return unreadable;
    }

    /// <summary>Reads again only the files changed on disk since they were read. True when anything changed.</summary>
    public bool Refresh()
    {
        if (!Directory.Exists(Root)) return false;
        var changed = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(Root, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            seen.Add(id);
            if (_projects.TryGetValue(id, out var known) && known.Hash == HashOf(path)) continue;
            if (Read(path) is { } read)
            {
                _projects[read.Project.Id] = read;
                changed = true;
            }
        }
        foreach (var gone in _projects.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _projects.Remove(gone);
            changed = true;
        }
        return changed;
    }

    public PlanNode? Get(string id) => _projects.TryGetValue(id, out var p) ? p.Project : null;

    /// <summary>A new project, written at once.</summary>
    public PlanNode Create(string title, DateTimeOffset? created = null, string? folder = null)
    {
        var project = new PlanNode { Title = title.Trim(), Created = created ?? PlanNode.Now(), Folder = folder };
        Write(project);
        return project;
    }

    /// <summary>
    /// Applies <paramref name="change"/> to the project and writes it. The project is read again first when its file changed
    /// on disk, so the change lands on the newest version. Returns the project as written, or null when it no longer exists.
    /// </summary>
    public PlanNode? Change(string projectId, Action<PlanNode> change)
    {
        var path = PathOf(projectId);
        if (!_projects.TryGetValue(projectId, out var known) || known.Hash != HashOf(path))
        {
            if (!File.Exists(path) || Read(path) is not { } fresh)
            {
                _projects.Remove(projectId);
                return null;
            }
            _projects[projectId] = known = fresh;
        }
        change(known.Project);
        // A tick, a new sub-task or a deletion carries up the tree: parents take their state from their children.
        PlanStates.Derive(known.Project);
        Write(known.Project);
        return known.Project;
    }

    /// <summary>Moves the project's file to <c>deleted\</c> beside the others; nothing is erased.</summary>
    public void Delete(string projectId)
    {
        var path = PathOf(projectId);
        _projects.Remove(projectId);
        if (!File.Exists(path)) return;
        var bin = Path.Combine(Root, "deleted");
        Directory.CreateDirectory(bin);
        File.Move(path, Path.Combine(bin, $"{projectId}-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
    }

    private void Write(PlanNode project)
    {
        Directory.CreateDirectory(Root);
        var path = PathOf(project.Id);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(project, Json);
        var temp = Path.Combine(Root, $".{project.Id}.{Guid.NewGuid():N}.agenthub-tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            SharedFile.Replace(temp, path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        _projects[project.Id] = (project, Hash(bytes));
    }

    private static (PlanNode Project, string Hash)? Read(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (JsonSerializer.Deserialize<PlanNode>(bytes, Json) is not { } project) return null;
            // The file name is the id: a copied file whose id was not changed must not shadow the original.
            project.Id = Path.GetFileNameWithoutExtension(path);
            Normalise(project);
            PlanStates.Upgrade(project);
            PlanStates.Derive(project);
            return (project, Hash(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>A hand-edited file may lack ids or lists; every node gets them.</summary>
    private static void Normalise(PlanNode node)
    {
        node.Children ??= [];
        node.Title ??= "";
        foreach (var child in node.Children)
        {
            if (string.IsNullOrWhiteSpace(child.Id)) child.Id = PlanNode.NewId();
            Normalise(child);
        }
    }

    private static string HashOf(string path)
    {
        try
        {
            return File.Exists(path) ? Hash(File.ReadAllBytes(path)) : "missing";
        }
        catch (IOException)
        {
            return "unreadable";
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
