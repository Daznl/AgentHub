using AgentHub.Services.Todo;

namespace AgentHub.Services.Projects;

/// <summary>
/// Brings the tasks of a folder's to-do file (TODO.md) into a project: indented tasks become sub-tasks of the task above.
/// A task already in the project at the same place (same title under the same parent) is left alone, so importing again
/// adds only what is new. The file has no dates, so every imported task starts, and done ones end, at <c>at</c>.
/// </summary>
public static class TodoImport
{
    public static int Into(PlanNode project, TodoDocument todo, DateTimeOffset at)
    {
        var added = 0;
        // Open parents by indent width: a task hangs under the nearest one less indented than itself.
        var stack = new List<(int Indent, PlanNode Node)> { (-1, project) };
        foreach (var task in todo.Tasks)
        {
            var title = task.Text.Trim();
            if (title.Length == 0) continue;
            var indent = task.Indent.Replace("\t", "    ").Length;
            while (stack.Count > 1 && stack[^1].Indent >= indent) stack.RemoveAt(stack.Count - 1);
            var parent = stack[^1].Node;
            var node = parent.Children.FirstOrDefault(c => string.Equals(c.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));
            if (node is null)
            {
                node = parent.AddChild(title, at);
                if (task.Done) node.Done = at;
                added++;
            }
            stack.Add((indent, node));
        }
        return added;
    }
}
