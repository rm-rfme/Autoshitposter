using System.Collections.Concurrent;

namespace Autoshitposter.Services;

/// <summary>
/// Singleton. Tracks per-user in-memory session state:
/// which channel they're currently managing and any pending multi-step action.
/// Resets on restart — fine because sessions are short-lived interactive state.
/// </summary>
public class UserSessionService
{
    private readonly ConcurrentDictionary<long, UserSession> _sessions = new();

    public UserSession GetOrCreate(long userId) =>
        _sessions.GetOrAdd(userId, _ => new UserSession());

    public void Clear(long userId) => _sessions.TryRemove(userId, out _);
}

public class UserSession
{
    /// <summary>The managed channel currently selected for management.</summary>
    public int? SelectedChannelId { get; set; }

    /// <summary>Pending multi-step action (e.g., waiting for new footer text).</summary>
    public PendingAction? Pending { get; set; }
}

public class PendingAction
{
    public PendingActionType Type { get; set; }
    public Guid? PostId { get; set; }
}

public enum PendingActionType
{
    EditFooter,
    EditCaption,
    ConnectChannel,
}
