using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.Models;

namespace RubikTrainer.Api.Services;

public static class ScrambleGenerator
{
    private static readonly string[] Faces = ["U", "D", "L", "R", "F", "B"];
    private static readonly int[] Axis = [0, 0, 1, 1, 2, 2]; // U/D=0, L/R=1, F/B=2
    private static readonly string[] Modifiers = ["", "'", "2"];

    public static string Generate3x3(int length = 20)
    {
        var moves = new List<string>(length);
        int lastFace = -1;
        int secondLastFace = -1;

        while (moves.Count < length)
        {
            int face = Random.Shared.Next(Faces.Length);
            if (face == lastFace) continue;
            if (secondLastFace != -1 && Axis[face] == Axis[lastFace] && face == secondLastFace) continue;

            string mod = Modifiers[Random.Shared.Next(Modifiers.Length)];
            moves.Add(Faces[face] + mod);
            secondLastFace = lastFace;
            lastFace = face;
        }

        return string.Join(' ', moves);
    }
}

public record AverageResult(int? ValueMs, bool IsDnf);

public class WcaStatsService(AppDbContext db, AppCacheService appCache)
{
    private const int MinValidLeaderboardMs = 1500; // Basic anti-cheat floor for 3x3

    /// <summary>
    /// WCA trimmed mean for a window of N solves (N = 5, 12, 50, 100).
    /// Drops 1 best and 1 worst (for N <= 12) or 5% ceil from each end.
    /// If DNF count exceeds trim count, result is DNF.
    /// </summary>
    public static AverageResult? CalculateTrimmedAverage(IReadOnlyList<int?> effectiveTimes)
    {
        int n = effectiveTimes.Count;
        if (n < 3) return null;

        int trim = n <= 12 ? 1 : (int)Math.Ceiling(n * 0.05);
        int dnfCount = effectiveTimes.Count(t => t is null);

        if (dnfCount > trim)
        {
            return new AverageResult(null, true);
        }

        var sorted = effectiveTimes
            .Select(t => t ?? int.MaxValue)
            .OrderBy(t => t)
            .ToArray();

        long sum = 0;
        int count = n - 2 * trim;
        for (int i = trim; i < n - trim; i++)
        {
            sum += sorted[i];
        }

        int avgMs = (int)Math.Round((double)sum / count);
        return new AverageResult(avgMs, false);
    }

    /// <summary>
    /// Recomputes rolling Ao5 and Ao12 for all solves in a session and updates the user's UserRecord.
    /// </summary>
    public async Task RecalculateSessionAndUserRecordAsync(Guid userId, Guid sessionId, string eventType)
    {
        var sessionSolves = await db.Solves
            .Where(s => s.SessionId == sessionId)
            .OrderBy(s => s.CreatedAt)
            .ToListAsync();

        var rollingWindow = new List<int?>(sessionSolves.Count);

        for (int i = 0; i < sessionSolves.Count; i++)
        {
            var s = sessionSolves[i];
            rollingWindow.Add(s.EffectiveMs);

            if (i >= 4)
            {
                var ao5 = CalculateTrimmedAverage(rollingWindow.GetRange(i - 4, 5));
                s.Ao5Ms = ao5?.ValueMs;
                s.Ao5Dnf = ao5?.IsDnf ?? false;
            }
            else
            {
                s.Ao5Ms = null;
                s.Ao5Dnf = false;
            }

            if (i >= 11)
            {
                var ao12 = CalculateTrimmedAverage(rollingWindow.GetRange(i - 11, 12));
                s.Ao12Ms = ao12?.ValueMs;
                s.Ao12Dnf = ao12?.IsDnf ?? false;
            }
            else
            {
                s.Ao12Ms = null;
                s.Ao12Dnf = false;
            }
        }

        await db.SaveChangesAsync();

        await RecalculateUserRecordAsync(userId, eventType);
    }

    /// <summary>
    /// Recomputes UserRecord across all sessions + Daily Challenge solves (5 per daily entry for 3x3x3).
    /// </summary>
    public async Task RecalculateUserRecordAsync(Guid userId, string eventType = "333")
    {
        var allUserSolves = await db.Solves
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.EventType == eventType)
            .Select(s => new { s.Id, s.EffectiveMs, s.Ao5Ms, s.Ao12Ms })
            .ToListAsync();

        var dailySolveCount = string.Equals(eventType, "333", StringComparison.OrdinalIgnoreCase)
            ? await db.DailyChallengeEntries.CountAsync(e => e.UserId == userId) * 5
            : 0;

        var bestSingle = allUserSolves
            .Where(s => s.EffectiveMs.HasValue && s.EffectiveMs.Value >= MinValidLeaderboardMs)
            .OrderBy(s => s.EffectiveMs!.Value)
            .FirstOrDefault();

        int? bestAo5 = allUserSolves
            .Where(s => s.Ao5Ms.HasValue && s.Ao5Ms.Value >= MinValidLeaderboardMs)
            .Select(s => s.Ao5Ms)
            .Min();

        int? bestAo12 = allUserSolves
            .Where(s => s.Ao12Ms.HasValue && s.Ao12Ms.Value >= MinValidLeaderboardMs)
            .Select(s => s.Ao12Ms)
            .Min();

        var record = await db.UserRecords.FindAsync(userId, eventType);
        if (record is null)
        {
            record = new UserRecord
            {
                UserId = userId,
                EventType = eventType
            };
            db.UserRecords.Add(record);
        }

        record.BestSingleMs = bestSingle?.EffectiveMs;
        record.BestSingleSolveId = bestSingle?.Id;
        record.BestAo5Ms = bestAo5;
        record.BestAo12Ms = bestAo12;
        record.TotalSolves = allUserSolves.Count + dailySolveCount;
        record.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync();
        appCache.InvalidatePersonalLeaderboard(userId, eventType);
        appCache.InvalidateGlobalLeaderboards();
    }
}
