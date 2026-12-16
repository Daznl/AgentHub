using System.Globalization;
using AgentHub.Services.Orchestrator;

namespace AgentHub.Services.Learning;

/// <summary>A lesson in <c>Learning/lessons/</c>.</summary>
/// <param name="Applies">Where it is used: any of <c>planning</c>, <c>before-go</c>, <c>running</c>.</param>
public sealed record Lesson(string Id, string Title, string Status, IReadOnlyList<string> Applies, string Body)
{
    public bool IsOpen => !Status.Equals("fixed", StringComparison.OrdinalIgnoreCase);
    public bool AppliesTo(string use) => Applies.Contains(use, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The <c>Learning/</c> record (format: <c>Learning/README.md</c>): one file per stop, run or lesson, so clones on other
/// computers never write the same file. In the AgentHub clone this build came from, as untracked files until
/// <c>scripts\Share-Learning.cmd</c> takes them to <c>main</c>; without a clone, <c>C:\data\agenthub\learning</c>.
/// <c>AGENTHUB_LEARNING_DIR</c> replaces the folder (tests).
/// </summary>
public sealed class LearningStore
{
    public const string FallbackRoot = @"C:\data\agenthub\learning";
    private const string StopsFolder = "stops", RunsFolder = "runs", LessonsFolder = "lessons";

    public string Root { get; }

    public LearningStore(string? root = null) =>
        Root = !string.IsNullOrWhiteSpace(root) ? root
            : Environment.GetEnvironmentVariable("AGENTHUB_LEARNING_DIR") is { Length: > 0 } custom ? custom
            : AgentHubRepository.Find() is { } repo ? Path.Combine(repo, "Learning")
            : FallbackRoot;

    // To the second: the minutes waited are worked out from these, and a minute-only stamp was a minute out (test, 2026-12-16).
    private static string Time(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>The project as a folder name only (a full path holds the user's name).</summary>
    public static string ProjectName(string? project) =>
        LearningText.Value(Path.GetFileName((project ?? "").TrimEnd('\\', '/')).ToLowerInvariant());

    private string RunStops(string runId) => Path.Combine(Root, StopsFolder, runId);

    /// <summary>Writes a stop for <paramref name="record"/>, paused now; returns its file.</summary>
    public string OpenStop(RunRecord record, DateTimeOffset at)
    {
        var folder = RunStops(record.Id);
        Directory.CreateDirectory(folder);
        var step = record.CurrentStepId ?? "";
        var path = Path.Combine(folder, $"{at:yyyyMMdd-HHmmss}-{LearningText.Slug(step)}.md");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{at:yyyyMMdd-HHmmss}-{LearningText.Slug(step)}-{n}.md");
        var header = new List<KeyValuePair<string, string?>>
        {
            new("run", record.Id),
            new("project", ProjectName(record.Project)),
            new("step", LearningText.Value(step)),
            new("cause", CauseName(record.Cause)),
            new("stopped", Time(at)),
            new("resumed", ""),
            new("waited-minutes", ""),
            new("lessons", ""),
        };
        File.WriteAllText(path, LearningText.Format(header, LearningText.Redact(record.Reason)));
        return path;
    }

    /// <summary>The run's stop still waiting for a resume time, the latest first; null when none is open.</summary>
    public string? OpenStopOf(string runId)
    {
        var folder = RunStops(runId);
        if (!Directory.Exists(folder)) return null;
        return Directory.EnumerateFiles(folder, "*.md").OrderByDescending(p => p, StringComparer.Ordinal)
            .FirstOrDefault(p => Read(p).Header.GetValueOrDefault("resumed") is not { Length: > 0 });
    }

    /// <summary>Adds the resume time and the minutes waited to the stop at <paramref name="path"/>.</summary>
    public void CloseStop(string path, DateTimeOffset at)
    {
        var (header, body) = Read(path);
        header["resumed"] = Time(at);
        if (DateTimeOffset.TryParse(header.GetValueOrDefault("stopped"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var stopped))
            header["waited-minutes"] = Math.Max(0, (int)Math.Round((at - stopped).TotalMinutes)).ToString(CultureInfo.InvariantCulture);
        File.WriteAllText(path, LearningText.Format(header.Select(kv => new KeyValuePair<string, string?>(kv.Key, kv.Value)), body));
    }

    /// <summary>Writes (or rewrites) the run's summary from its record and its stops.</summary>
    public string WriteRun(RunRecord record, DateTimeOffset now)
    {
        var stops = Directory.Exists(RunStops(record.Id)) ? Directory.EnumerateFiles(RunStops(record.Id), "*.md").Select(Read).ToList() : [];
        var waited = stops.Sum(s => int.TryParse(s.Header.GetValueOrDefault("waited-minutes"), out var m) ? m : 0);
        var header = new List<KeyValuePair<string, string?>>
        {
            new("run", record.Id),
            new("project", ProjectName(record.Project)),
            new("template", LearningText.Value(record.TemplateName)),
            new("started", Time(record.StartedAt)),
            new("ended", Time(now)),
            new("state", record.State.ToString().ToLowerInvariant()),
            new("steps", record.StepCount.ToString(CultureInfo.InvariantCulture)),
            new("done", record.DoneCount.ToString(CultureInfo.InvariantCulture)),
            new("stops", stops.Count.ToString(CultureInfo.InvariantCulture)),
            new("waited-minutes", waited.ToString(CultureInfo.InvariantCulture)),
        };
        var body = LearningText.Redact(record.Progress);
        if (record.State == RunState.Paused && record.Reason is { Length: > 0 } reason) body += "\n\nLast stop: " + LearningText.Redact(reason);
        var path = Path.Combine(Root, RunsFolder, record.Id + ".md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, LearningText.Format(header, body));
        return path;
    }

    /// <summary>Every lesson, by id; a file that is not a lesson is left out.</summary>
    public IReadOnlyList<Lesson> Lessons()
    {
        var folder = Path.Combine(Root, LessonsFolder);
        if (!Directory.Exists(folder)) return [];
        var list = new List<Lesson>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.md"))
        {
            (Dictionary<string, string> Header, string Body) file;
            try { file = Read(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (file.Header.GetValueOrDefault("id") is not { Length: > 0 } id) continue;
            var applies = (file.Header.GetValueOrDefault("applies") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            list.Add(new Lesson(id, file.Header.GetValueOrDefault("title") ?? "", file.Header.GetValueOrDefault("status") ?? "open", applies, file.Body));
        }
        return list.OrderBy(l => l.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static (Dictionary<string, string> Header, string Body) Read(string path) => LearningText.Parse(File.ReadAllText(path));

    private static string CauseName(PauseCause? cause) => cause switch
    {
        PauseCause.Escalation => "escalation",
        PauseCause.Question => "question",
        PauseCause.Problem => "problem",
        PauseCause.Owner => "owner",
        _ => "",
    };
}
