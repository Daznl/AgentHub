using System.Collections.Concurrent;
using AgentHub.Services.Orchestrator;
using AgentHub.Services.Story;

namespace AgentHub;

/// <summary>
/// The story keeper: from start to close, every message the owner sends in any coding session becomes one sentence in
/// that repository's story (<see cref="StoryService"/>), which the Timeline shows on each session's card.
/// </summary>
public partial class MainWindow
{
    private StoryService? _story;

    /// <summary>What orchestrators typed into sessions (normalised), so the story leaves them out: they are not the owner's words.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sentByOrchestrators = new(StringComparer.Ordinal);

    private void StartStory()
    {
        if (!_settings.StoryEnabled) return;
        _story = StoryService.ForClaude(_runner, () => ClaudeCommand, _settings.StoryModel, text => _sentByOrchestrators.ContainsKey(SentKey(text)));
        _story.Start();
    }

    private void StopStory()
    {
        _story?.Dispose();
        _story = null;
    }

    /// <summary>Called whenever an orchestrator changes: remembers what it sent the worker.</summary>
    private void NoteOrchestratorsForStory()
    {
        foreach (var orchestrator in _paneOrchestrators.Values)
            foreach (var exchange in orchestrator.Conversation)
                if (exchange.Kind == ExchangeKind.Sent) _sentByOrchestrators.TryAdd(SentKey(exchange.Text), exchange.At);
        // Kept for a day: long enough for the story keeper to pass over them
        foreach (var (key, at) in _sentByOrchestrators)
            if (DateTimeOffset.Now - at > TimeSpan.FromDays(1)) _sentByOrchestrators.TryRemove(key, out _);
    }

    // The terminal may change line endings and spacing; the first words decide
    private static string SentKey(string text) => StoryWriter.OneLine(text, 200);
}
