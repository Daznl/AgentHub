using System.IO;
using AgentHub.Models;
using AgentHub.Services;

namespace AgentHub.Tests;

public sealed class QuickPhrasesTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Environment.GetEnvironmentVariable("AGENTHUB_TEST_ROOT") is { Length: > 0 } r ? r : @"C:\data\agenthub\test-runs",
        "quick phrases " + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public async Task OldSettingsWithoutPhrases_GetTheDefaults()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "settings.json"), "{\"Repositories\":[]}");

        var settings = await new SettingsService(_dir).LoadAsync();

        Assert.Contains("Can you commit, document everything you have done this session and then handoff", settings.QuickPhrases);
    }

    [Fact]
    public async Task OwnersPhrases_ReplaceTheDefaults_IncludingAnEmptyList()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "settings.json"), "{\"QuickPhrases\":[\"Ship it\"]}");
        Assert.Equal(["Ship it"], (await new SettingsService(_dir).LoadAsync()).QuickPhrases);

        await File.WriteAllTextAsync(Path.Combine(_dir, "settings.json"), "{\"QuickPhrases\":[]}");
        Assert.Empty((await new SettingsService(_dir).LoadAsync()).QuickPhrases);
    }
}
