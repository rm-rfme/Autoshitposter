using System.Collections.Concurrent;

namespace Autoshitposter.Domain;

/// <summary>
/// Singleton. Holds runtime publishing state — global pause and per-channel pause.
/// All state resets to "running" on restart.
/// </summary>
public class PublisherState
{
    private readonly ConcurrentDictionary<int, bool> _pausedChannels = new();

    public bool IsGloballyPaused { get; private set; }

    public bool IsChannelPaused(int channelId) =>
        IsGloballyPaused || _pausedChannels.TryGetValue(channelId, out var p) && p;

    public void PauseGlobal()  => IsGloballyPaused = true;
    public void ResumeGlobal() => IsGloballyPaused = false;

    public void PauseChannel(int channelId)  => _pausedChannels[channelId] = true;
    public void ResumeChannel(int channelId) => _pausedChannels[channelId] = false;
}
