using System.Collections.Concurrent;

namespace RubikTrainer.Api.Services;

public class OnlinePresenceService
{
    private readonly ConcurrentDictionary<Guid, HashSet<string>> _userConnections = new();
    private readonly ConcurrentDictionary<string, Guid> _connectionToUser = new();
    private readonly object _lock = new();

    /// <summary>
    /// Registers a SignalR connection for a user. Returns true if the user transitioned from offline -> online.
    /// </summary>
    public bool AddConnection(Guid userId, string connectionId)
    {
        lock (_lock)
        {
            _connectionToUser[connectionId] = userId;
            if (!_userConnections.TryGetValue(userId, out var set))
            {
                set = new HashSet<string>();
                _userConnections[userId] = set;
            }
            var wasOffline = set.Count == 0;
            set.Add(connectionId);
            return wasOffline;
        }
    }

    /// <summary>
    /// Removes a SignalR connection. Returns (userId, wentOffline).
    /// </summary>
    public (Guid? UserId, bool WentOffline) RemoveConnection(string connectionId)
    {
        lock (_lock)
        {
            if (!_connectionToUser.TryRemove(connectionId, out var userId))
                return (null, false);

            if (_userConnections.TryGetValue(userId, out var set))
            {
                set.Remove(connectionId);
                if (set.Count == 0)
                {
                    _userConnections.TryRemove(userId, out _);
                    return (userId, true);
                }
            }
            return (userId, false);
        }
    }

    public bool IsOnline(Guid userId)
    {
        lock (_lock)
        {
            return _userConnections.TryGetValue(userId, out var set) && set.Count > 0;
        }
    }

    public HashSet<Guid> GetOnlineUserIds()
    {
        lock (_lock)
        {
            return _userConnections
                .Where(kv => kv.Value.Count > 0)
                .Select(kv => kv.Key)
                .ToHashSet();
        }
    }
}
