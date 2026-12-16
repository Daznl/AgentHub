using System.Text;

namespace AgentHub.Services.Learning;

/// <summary>
/// Foresight from <c>Learning/lessons/</c>: open lessons marked <c>running</c> go into the orchestrator's prompt; those
/// marked <c>planning</c> or <c>before-go</c> into the Template helper's, which then starts each new template with a
/// check stage. Fixed lessons are built into AgentHub already and go to neither.
/// </summary>
public static class LearningGuide
{
    /// <summary>The lessons, or none when the record cannot be read (a run never fails for want of them).</summary>
    public static IReadOnlyList<Lesson> Load(LearningStore? store = null)
    {
        try { return (store ?? new LearningStore()).Lessons(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The orchestrator's section; empty when no open lesson is about running.</summary>
    public static string RunningSection(IEnumerable<Lesson> lessons)
    {
        var running = lessons.Where(l => l.IsOpen && l.AppliesTo("running")).ToList();
        if (running.Count == 0) return "";
        var sb = new StringBuilder("===== LESSONS FROM PAST RUNS =====\n")
            .Append("What stopped or spoiled earlier runs (Learning/ in the AgentHub repository). Keep to each one's prevention while you run this one.\n");
        foreach (var l in running) sb.Append("\n----- ").Append(l.Id).Append(": ").Append(l.Title).Append(" -----\n").Append(l.Body.Trim()).Append('\n');
        return sb.ToString();
    }

    /// <summary>The Template helper's section; empty when no open lesson is about planning or the checks before Go.</summary>
    public static string PlanningSection(IEnumerable<Lesson> lessons)
    {
        var planning = lessons.Where(l => l.IsOpen && (l.AppliesTo("planning") || l.AppliesTo("before-go"))).ToList();
        if (planning.Count == 0) return "";
        var sb = new StringBuilder("# Lessons from past runs (Learning/ in the AgentHub repository)\n\n")
            .Append("Earlier runs stopped or slowed for these reasons. When you build a new template from a plan:\n")
            .Append("- Start it with a stage \"Check before Go\": for each lesson marked before-go that this plan could meet, an instruct step that ")
            .Append("runs its check against this project and reports what fails; then an instruct step for a decision sweep (read every stage ")
            .Append("against the code and the demo, list each open decision with a recommendation, change nothing); then an ask-owner step ")
            .Append("that puts that list to the owner to answer in one sitting. The build stages follow.\n")
            .Append("- Shape the build stages by each planning lesson's prevention.\n")
            .Append("- In your reply, name the lessons the plan still risks and why, in a line each.\n")
            .Append("When you change a template on request, keep to these only where the request leaves room.\n");
        foreach (var l in planning)
            sb.Append("\n## ").Append(l.Id).Append(": ").Append(l.Title).Append(" (").Append(string.Join(", ", l.Applies)).Append(")\n\n").Append(l.Body.Trim()).Append('\n');
        return sb.ToString();
    }
}
