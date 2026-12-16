using System.IO;
using AgentHub.Services;
using Xunit;

namespace AgentHub.Tests;

/// <summary>The installed app (outside any clone) finds the clone it was built from.</summary>
public class AgentHubRepositoryTests : IDisposable
{
    // Folders with spaces, as the owner's are.
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AgentHub Repo " + Guid.NewGuid().ToString("n")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch { }
    }

    private string Clone(string name, bool worktree = false)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "AgentHub.sln"), "");
        if (worktree) File.WriteAllText(Path.Combine(dir, ".git"), "gitdir: elsewhere");
        else Directory.CreateDirectory(Path.Combine(dir, ".git"));
        return dir;
    }

    private string Install()
    {
        var dir = Path.Combine(_root, "Apps", "AgentHub");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void An_installed_build_finds_the_stamped_clone()
    {
        var clone = Clone("OneDrive Desktop AgentHub-main");
        Assert.Equal(clone, AgentHubRepository.Find(null, Install(), clone, Path.Combine(_root, "no desktop")));
    }

    [Fact]
    public void A_build_inside_a_clone_finds_that_clone_first()
    {
        var clone = Clone("Work tree", worktree: true);
        var bin = Path.Combine(clone, "src", "AgentHub", "bin");
        Directory.CreateDirectory(bin);
        Assert.Equal(clone, AgentHubRepository.Find(null, bin, Clone("Other"), null));
    }

    [Fact]
    public void A_stamp_that_is_no_clone_any_more_falls_back_to_the_desktop_guess()
    {
        var desktop = Clone("Desktop AgentHub");
        Assert.Equal(desktop, AgentHubRepository.Find(null, Install(), Path.Combine(_root, "moved away"), desktop));
        Assert.Null(AgentHubRepository.Find(null, Install(), Path.Combine(_root, "moved away"), null));
    }

    [Fact]
    public void The_override_wins_and_must_be_a_clone()
    {
        var clone = Clone("Override");
        Assert.Equal(clone, AgentHubRepository.Find(clone, Install(), Clone("Stamped"), null));
        Assert.Null(AgentHubRepository.Find(Path.Combine(_root, "not a clone"), Install(), Clone("Stamped 2"), null));
    }

    [Fact]
    public void The_build_stamps_its_clone()
    {
        var stamped = AgentHubRepository.Stamped(typeof(AgentHubRepository).Assembly);
        Assert.NotNull(stamped);
        Assert.True(File.Exists(Path.Combine(stamped!, "AgentHub.sln")), stamped);
    }
}
