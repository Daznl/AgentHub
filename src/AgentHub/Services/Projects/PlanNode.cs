using System.Text.Json.Serialization;

namespace AgentHub.Services.Projects;

/// <summary>
/// One root of the project tree: a project (the top of its own file), a task or a sub-task, nested without limit.
/// <see cref="Created"/> is where it branches off its parent on the time line; <see cref="Done"/>, when set, is where its
/// root ends. Both can be changed by hand, so old work can be entered with its real dates.
/// </summary>
public sealed class PlanNode
{
    [JsonPropertyName("id")] public string Id { get; set; } = NewId();
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("notes")] public string? Notes { get; set; }
    [JsonPropertyName("created")] public DateTimeOffset Created { get; set; } = Now();
    [JsonPropertyName("done")] public DateTimeOffset? Done { get; set; }

    /// <summary>Projects only: the folder (a repository, usually) the project's work happens in.</summary>
    [JsonPropertyName("folder"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Folder { get; set; }

    /// <summary>Projects only: no longer active. Kept, shown under All, left out of Active.</summary>
    [JsonPropertyName("archived"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Archived { get; set; }

    /// <summary>Tasks made from a coding session: the transcript's file name, so importing again finds it.</summary>
    [JsonPropertyName("session"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Session { get; set; }

    /// <summary>The transcript's size when it was summarised; a session that grew since is summarised again.</summary>
    [JsonPropertyName("sessionSize"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SessionSize { get; set; }

    /// <summary>Projects only: sessions that held nothing worth a task, with their size, so they are not asked about again until they grow.</summary>
    [JsonPropertyName("skippedSessions"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, long>? SkippedSessions { get; set; }

    /// <summary>Waiting on something the tree does not name (a person, a supplier): dependent until cleared by hand.</summary>
    [JsonPropertyName("waiting"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Waiting { get; set; }

    /// <summary>Postponed by hand: on hold, with everything open under it, until taken off hold.</summary>
    [JsonPropertyName("onHold"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OnHold { get; set; }

    /// <summary>The ids of the nodes, in any project, this one waits on: dependent while any of them is unfinished.</summary>
    [JsonPropertyName("waitsOn"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? WaitsOn { get; set; }

    [JsonPropertyName("children")] public List<PlanNode> Children { get; set; } = [];

    [JsonIgnore] public bool IsDone => Done is not null;

    /// <summary>This node and every node under it, parents before their children.</summary>
    public IEnumerable<PlanNode> SelfAndDescendants()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var n in child.SelfAndDescendants())
                yield return n;
    }

    /// <summary>The node with <paramref name="id"/> in this tree and its parent (null for this node itself).</summary>
    public (PlanNode Node, PlanNode? Parent)? Find(string id)
    {
        if (Id == id) return (this, null);
        foreach (var child in Children)
        {
            if (child.Id == id) return (child, this);
            if (child.Find(id) is { } found) return found;
        }
        return null;
    }

    public PlanNode AddChild(string title, DateTimeOffset? created = null)
    {
        var child = new PlanNode { Title = title.Trim(), Created = created ?? Now() };
        Children.Add(child);
        return child;
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>Now, to the second: the file stays readable and two clicks in one second still order by the list.</summary>
    public static DateTimeOffset Now()
    {
        var now = DateTimeOffset.Now;
        return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, now.Offset);
    }
}
