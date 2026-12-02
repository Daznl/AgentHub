using System.Windows;
using System.Windows.Media;
using AgentHub.Services.Projects;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace AgentHub.Controls;

/// <summary>
/// The fill of a box by its <see cref="TaskState"/>: red when it waits, purple on hold, gold when complete, and when active
/// green for a task, blue for a parent, orange for the project; each a
/// little metallic (a light band at the top, a darker one through the middle). Gold is the brightest and shiniest, so a
/// year of finished work reads as a sea of gold; red is the dullest.
/// </summary>
public static class TaskPaint
{
    private static readonly Brush GoldFill = Metal("#FFF1B8", "#E9C054", "#C3911F", "#E2B443");
    private static readonly Brush ActiveFill = Metal("#A8E6BD", "#4FB37E", "#2F8A5A", "#3F9D6A");
    private static readonly Brush WaitingFill = Metal("#B5504B", "#9A302C", "#7F2220", "#8E2A26");
    private static readonly Brush HoldFill = Metal("#DCC6FB", "#9C6BE2", "#7441BA", "#8653CB");
    private static readonly string[] ParentStops = ["#A9CDF7", "#4C8EDB", "#2B67B3", "#3A7AC6"];

    /// <summary>How much each level below the project's own tasks blends the blue toward white, and the most levels it does.</summary>
    public const double ParentLighten = 0.08;
    public const int ParentLightenLevels = 3;

    /// <summary>Blue at depth 1 (a task of the project), then a little lighter each level down, so the hierarchy reads at a glance.</summary>
    private static readonly Brush[] ParentFills = Enumerable.Range(0, ParentLightenLevels + 1)
        .Select(level => Metal(ParentStops.Select(hex => Lighter(hex, level * ParentLighten)).ToArray())).ToArray();
    private static readonly Brush ProjectFill = Metal("#FFD2A3", "#F2994A", "#D06F1C", "#E4822E");

    private static readonly Brush DarkText = Solid("#2A1A04"), GreenText = Solid("#05200F"), LightText = Solid("#FFF1EE");

    /// <summary>The colour of a link that still holds a task up, and of one whose task is now free.</summary>
    public static readonly Brush ArrowOpen = Solid("#FF6B5E"), ArrowDone = Solid("#E9C054");

    /// <summary>
    /// The fill for a state. Active splits by place in the tree: green for a task with nothing under it (the work itself),
    /// blue for a task whose sub-tasks are active (a little lighter each level down), orange for the project at the top.
    /// </summary>
    public static Brush Fill(TaskState state, bool isProject = false, bool hasChildren = false, int depth = 1) => state switch
    {
        TaskState.Complete => GoldFill,
        TaskState.Waiting => WaitingFill,
        TaskState.OnHold => HoldFill,
        _ when isProject => ProjectFill,
        _ when hasChildren => ParentFills[Math.Clamp(depth - 1, 0, ParentLightenLevels)],
        _ => ActiveFill,
    };

    /// <summary>Text on the fill: dark on gold, green and orange, light on red, purple and blue.</summary>
    public static Brush Ink(TaskState state, bool isProject = false, bool hasChildren = false) => state switch
    {
        TaskState.Complete => DarkText,
        TaskState.Waiting or TaskState.OnHold => LightText,
        _ when isProject => DarkText,
        _ when hasChildren => LightText,
        _ => GreenText,
    };

    public static string Name(TaskState state) => state switch
    {
        TaskState.Complete => "complete",
        TaskState.Waiting => "dependent",
        TaskState.OnHold => "on hold",
        _ => "active",
    };

    private static Brush Metal(string[] stops) => Metal(stops[0], stops[1], stops[2], stops[3]);

    /// <summary><paramref name="hex"/> blended <paramref name="by"/> (0 to 1) toward white.</summary>
    private static string Lighter(string hex, double by)
    {
        var c = Parse(hex);
        byte Mix(byte v) => (byte)Math.Round(v + (255 - v) * by);
        return $"#{Mix(c.R):X2}{Mix(c.G):X2}{Mix(c.B):X2}";
    }

    private static Brush Metal(string top, string upper, string middle, string bottom)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        b.GradientStops.Add(new GradientStop(Parse(top), 0));
        b.GradientStops.Add(new GradientStop(Parse(upper), 0.42));
        b.GradientStops.Add(new GradientStop(Parse(middle), 0.55));
        b.GradientStops.Add(new GradientStop(Parse(bottom), 1));
        b.Freeze();
        return b;
    }

    private static SolidColorBrush Solid(string hex)
    {
        var b = new SolidColorBrush(Parse(hex));
        b.Freeze();
        return b;
    }

    private static Color Parse(string hex) => (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
}
