using System.Windows;
using System.Windows.Media;
using AgentHub.Services.Projects;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace AgentHub.Controls;

/// <summary>
/// The fill of a box by its <see cref="TaskState"/>: red when it waits, orange when active, gold when complete, each a
/// little metallic (a light band at the top, a darker one through the middle). Gold is the brightest and shiniest, so a
/// year of finished work reads as a sea of gold; red is the dullest.
/// </summary>
public static class TaskPaint
{
    private static readonly Brush GoldFill = Metal("#FFF1B8", "#E9C054", "#C3911F", "#E2B443");
    private static readonly Brush ActiveFill = Metal("#EFA463", "#D47A33", "#B45E1E", "#C8702C");
    private static readonly Brush WaitingFill = Metal("#B5504B", "#9A302C", "#7F2220", "#8E2A26");

    private static readonly Brush DarkText = Solid("#2A1A04"), CopperText = Solid("#241104"), LightText = Solid("#FFF1EE");

    /// <summary>The colour of a link that still holds a task up, and of one whose task is now free.</summary>
    public static readonly Brush ArrowOpen = Solid("#FF6B5E"), ArrowDone = Solid("#E9C054");

    public static Brush Fill(TaskState state) => state switch
    {
        TaskState.Complete => GoldFill,
        TaskState.Waiting => WaitingFill,
        _ => ActiveFill,
    };

    /// <summary>Text on the fill: dark on gold and orange, light on red.</summary>
    public static Brush Ink(TaskState state) => state switch
    {
        TaskState.Complete => DarkText,
        TaskState.Waiting => LightText,
        _ => CopperText,
    };

    public static string Name(TaskState state) => state switch
    {
        TaskState.Complete => "complete",
        TaskState.Waiting => "dependent",
        _ => "active",
    };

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
