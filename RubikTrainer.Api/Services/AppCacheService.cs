using Microsoft.Extensions.Caching.Memory;

namespace RubikTrainer.Api.Services;

/// <summary>
/// Centralized in-memory cache with versioned namespace invalidation for leaderboards,
/// daily challenge rankings, and global app settings.
/// </summary>
public class AppCacheService(IMemoryCache cache)
{
    private long _globalLeaderboardVersion = 1;

    public string GlobalLeaderboardKey(string eventType, string metric, int limit) =>
        $"lb:global:v{Interlocked.Read(ref _globalLeaderboardVersion)}:{eventType.ToLowerInvariant()}:{metric.ToLowerInvariant()}:{limit}";

    public string PersonalLeaderboardKey(Guid userId, string eventType) =>
        $"lb:personal:{userId}:{eventType.ToLowerInvariant()}";

    public string DailyLeaderboardKey(string dateKey) =>
        $"daily:lb:{dateKey}";

    public string ActiveThemeKey => "settings:ui_theme";

    public async Task<T> GetOrCreateAsync<T>(string key, TimeSpan ttl, Func<Task<T>> factory)
    {
        if (cache.TryGetValue(key, out T? hit) && hit is not null)
        {
            return hit;
        }

        var value = await factory();
        cache.Set(key, value, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ttl
        });
        return value;
    }

    public void InvalidateGlobalLeaderboards()
    {
        Interlocked.Increment(ref _globalLeaderboardVersion);
    }

    public void InvalidatePersonalLeaderboard(Guid userId, string eventType = "333")
    {
        cache.Remove(PersonalLeaderboardKey(userId, eventType));
    }

    public void InvalidateDailyLeaderboard(string dateKey)
    {
        cache.Remove(DailyLeaderboardKey(dateKey));
    }

    public void InvalidateTheme()
    {
        cache.Remove(ActiveThemeKey);
    }
}
