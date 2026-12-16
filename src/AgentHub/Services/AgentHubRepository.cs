using System.Reflection;

namespace AgentHub.Services;

/// <summary>
/// The AgentHub clone this build came from, for what the app keeps in the repository (the owner's own workflows, the
/// <c>Learning/</c> record). The installed app runs from its own folder, outside any clone, so walking up from it finds
/// nothing; the build therefore stamps the clone's folder into the assembly (<c>SourceRepository</c>). 2026-12-16: the
/// owner's clone is on the OneDrive desktop as <c>AgentHub-main</c>, which the old Desktop\AgentHub guess never found.
/// </summary>
public static class AgentHubRepository
{
    /// <summary>Assembly metadata key holding the clone's folder at build time (set in AgentHub.csproj).</summary>
    public const string MetadataKey = "SourceRepository";

    /// <summary>
    /// The clone's root, or null: <c>AGENTHUB_REPO</c> when set; a folder above this build holding the solution (a build
    /// run from the clone); the stamped clone; Desktop\AgentHub. Only a folder with <c>AgentHub.sln</c> and <c>.git</c> counts.
    /// </summary>
    public static string? Find() => Find(
        Environment.GetEnvironmentVariable("AGENTHUB_REPO"),
        AppContext.BaseDirectory,
        Stamped(typeof(AgentHubRepository).Assembly),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop", "AgentHub"));

    /// <summary><see cref="Find()"/> with its inputs given, for tests.</summary>
    public static string? Find(string? overridden, string baseDirectory, string? stamped, string? desktop)
    {
        if (!string.IsNullOrWhiteSpace(overridden)) return IsClone(overridden) ? Path.GetFullPath(overridden) : null;
        for (var dir = new DirectoryInfo(baseDirectory); dir is not null; dir = dir.Parent)
            if (IsClone(dir.FullName)) return dir.FullName;
        foreach (var candidate in new[] { stamped, desktop })
            if (!string.IsNullOrWhiteSpace(candidate) && IsClone(candidate)) return Path.GetFullPath(candidate);
        return null;
    }

    /// <summary>The clone folder stamped into <paramref name="assembly"/> at build time; null when there is none.</summary>
    public static string? Stamped(Assembly assembly) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == MetadataKey)?.Value is { Length: > 0 } v ? v : null;

    // ".git" is a folder in a clone and a file in a git worktree
    private static bool IsClone(string folder) =>
        File.Exists(Path.Combine(folder, "AgentHub.sln")) && Path.Exists(Path.Combine(folder, ".git"));
}
