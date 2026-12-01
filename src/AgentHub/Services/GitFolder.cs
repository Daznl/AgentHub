namespace AgentHub.Services;

/// <summary>
/// Facts about a folder's Git repository read straight from the <c>.git</c> files, with no git process: cheap enough to
/// ask every few seconds for every live session. A worktree's <c>.git</c> file points at its own git directory, whose
/// <c>commondir</c> leads to the main repository's.
/// </summary>
public static class GitFolder
{
    /// <summary>The git directory for a folder inside a working tree: <c>.git</c> itself, or where a worktree's <c>.git</c> file points. Null outside Git.</summary>
    public static string? GitDir(string folder)
    {
        try
        {
            for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
            {
                var git = Path.Combine(dir.FullName, ".git");
                if (Directory.Exists(git)) return git;
                if (File.Exists(git))
                {
                    var line = File.ReadAllText(git).Trim();
                    if (!line.StartsWith("gitdir:", StringComparison.Ordinal)) return null;
                    var target = line["gitdir:".Length..].Trim();
                    return Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Combine(dir.FullName, target));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    /// <summary>The main repository's git directory, shared by all its worktrees. Null outside Git.</summary>
    public static string? CommonDir(string folder)
    {
        if (GitDir(folder) is not { } gitDir) return null;
        try
        {
            var common = Path.Combine(gitDir, "commondir");
            if (!File.Exists(common)) return gitDir;
            var target = File.ReadAllText(common).Trim();
            return Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Combine(gitDir, target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return gitDir;
        }
    }

    /// <summary>The main working tree's folder (the one holding the common <c>.git</c>); the folder itself outside Git.</summary>
    public static string MainRoot(string folder)
    {
        var common = CommonDir(folder);
        if (common is not null && Path.GetFileName(common.TrimEnd('\\', '/')).Equals(".git", StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(common.TrimEnd('\\', '/'))!;
        return Path.GetFullPath(folder).TrimEnd('\\', '/');
    }

    /// <summary>The checked-out branch; null when detached or outside Git.</summary>
    public static string? Branch(string folder)
    {
        try
        {
            if (GitDir(folder) is not { } gitDir) return null;
            var head = Path.Combine(gitDir, "HEAD");
            if (!File.Exists(head)) return null;
            var text = File.ReadAllText(head).Trim();
            return text.StartsWith("ref: refs/heads/", StringComparison.Ordinal) ? text["ref: refs/heads/".Length..] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The <c>origin</c> remote's URL from the repository's config; null when there is none.</summary>
    public static string? OriginUrl(string folder)
    {
        if (CommonDir(folder) is not { } common) return null;
        try
        {
            var config = Path.Combine(common, "config");
            if (!File.Exists(config)) return null;
            var inOrigin = false;
            foreach (var raw in File.ReadLines(config))
            {
                var line = raw.Trim();
                if (line.StartsWith('[')) { inOrigin = line.Replace(" ", "").Equals("[remote\"origin\"]", StringComparison.Ordinal); continue; }
                if (!inOrigin) continue;
                var eq = line.IndexOf('=');
                if (eq > 0 && line[..eq].Trim().Equals("url", StringComparison.OrdinalIgnoreCase)) return line[(eq + 1)..].Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }
}
