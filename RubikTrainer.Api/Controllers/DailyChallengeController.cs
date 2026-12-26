using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.DTOs;
using RubikTrainer.Api.Models;
using RubikTrainer.Api.Services;

namespace RubikTrainer.Api.Controllers;

[ApiController]
[Route("api/daily")]
public class DailyChallengeController(AppDbContext db, AppCacheService appCache, WcaStatsService statsService) : ControllerBase
{
    private static readonly string[] Faces = ["R", "L", "U", "D", "F", "B"];
    private static readonly int[] Axis = [0, 0, 1, 1, 2, 2];
    private static readonly string[] Mods = ["", "'", "2"];

    private static string GetTodayKey()
    {
        // UTC+7 (Vietnam daily reset at 00:00 ICT)
        var vnNow = DateTime.UtcNow.AddHours(7);
        return vnNow.ToString("yyyy-MM-dd");
    }

    private static List<string> GenerateDailyScrambles(string dateKey)
    {
        var seed = 17;
        foreach (var ch in dateKey)
        {
            seed = unchecked(seed * 31 + ch);
        }
        var rng = new Random(seed ^ 0x5A3C9E17);
        var list = new List<string>(5);

        for (var s = 0; s < 5; s++)
        {
            var moves = new List<string>(20);
            var lastFace = -1;
            var secondLastFace = -1;
            while (moves.Count < 20)
            {
                var f = rng.Next(6);
                if (f == lastFace) continue;
                if (secondLastFace != -1 && Axis[f] == Axis[lastFace] && f == secondLastFace) continue;
                moves.Add(Faces[f] + Mods[rng.Next(3)]);
                secondLastFace = lastFace;
                lastFace = f;
            }
            list.Add(string.Join(' ', moves));
        }

        return list;
    }

    private static (int? Ao5Ms, bool Ao5Dnf, int? BestSingleMs) ComputeAo5(List<DailySolveItemDto> solves)
    {
        var effs = solves
            .Select(s => SolvePenalty.CalculateEffectiveMs(s.RawMs, s.Penalty))
            .ToList();

        var valid = effs.Where(x => x.HasValue).Select(x => x!.Value).ToList();
        int? bestSingle = valid.Count > 0 ? valid.Min() : null;

        var dnfCount = effs.Count(x => !x.HasValue);
        if (dnfCount >= 2)
            return (null, true, bestSingle);

        var sorted = effs.Select(x => x ?? int.MaxValue).OrderBy(x => x).ToList();
        var sum = sorted[1] + sorted[2] + sorted[3];
        return ((int)Math.Round(sum / 3.0), false, bestSingle);
    }

    private Guid? TryGetCurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    [AllowAnonymous]
    [HttpGet]
    public async Task<ActionResult<DailyChallengeStateDto>> GetToday()
    {
        var dateKey = GetTodayKey();
        var scrambles = GenerateDailyScrambles(dateKey);
        var currentUserId = TryGetCurrentUserId();

        var leaderboard = await appCache.GetOrCreateAsync(
            appCache.DailyLeaderboardKey(dateKey),
            TimeSpan.FromSeconds(45),
            async () =>
            {
                var rows = await db.DailyChallengeEntries
                    .AsNoTracking()
                    .Include(e => e.User)
                    .Where(e => e.DateKey == dateKey)
                    .OrderBy(e => e.Ao5Dnf)
                    .ThenBy(e => e.Ao5Ms ?? int.MaxValue)
                    .ThenBy(e => e.BestSingleMs ?? int.MaxValue)
                    .ThenBy(e => e.SubmittedAt)
                    .Take(50)
                    .ToListAsync();

                return rows.Select((r, idx) => new DailyLeaderboardEntryDto(
                    idx + 1,
                    r.UserId,
                    r.User.Username,
                    r.User.DisplayName,
                    r.Ao5Ms,
                    r.Ao5Dnf,
                    r.BestSingleMs,
                    r.SubmittedAt)).ToList();
            });

        DailyLeaderboardEntryDto? myEntry = null;
        List<DailySolveItemDto>? mySolves = null;

        if (currentUserId.HasValue)
        {
            myEntry = leaderboard.FirstOrDefault(x => x.UserId == currentUserId.Value);
            var myRow = await db.DailyChallengeEntries
                .AsNoTracking()
                .Include(e => e.User)
                .FirstOrDefaultAsync(e => e.DateKey == dateKey && e.UserId == currentUserId.Value);

            if (myRow is not null)
            {
                myEntry ??= new DailyLeaderboardEntryDto(
                    0,
                    myRow.UserId,
                    myRow.User.Username,
                    myRow.User.DisplayName,
                    myRow.Ao5Ms,
                    myRow.Ao5Dnf,
                    myRow.BestSingleMs,
                    myRow.SubmittedAt);
                try
                {
                    mySolves = JsonSerializer.Deserialize<List<DailySolveItemDto>>(myRow.SolvesJson);
                }
                catch
                {
                    mySolves = null;
                }
            }
        }

        return Ok(new DailyChallengeStateDto(dateKey, scrambles, myEntry, mySolves, leaderboard));
    }

    [Authorize]
    [HttpPost("submit")]
    public async Task<ActionResult<DailyChallengeStateDto>> SubmitToday([FromBody] SubmitDailyChallengeRequest req)
    {
        if (req.Solves is null || req.Solves.Count != 5)
            return BadRequest(new { message = "Daily Ao5 yêu cầu đúng 5 lượt giải." });

        var currentUserId = TryGetCurrentUserId();
        if (!currentUserId.HasValue)
            return Unauthorized();

        var normalized = req.Solves.Select(s =>
        {
            var pen = s.Penalty?.ToUpperInvariant() switch
            {
                SolvePenalty.Plus2 => SolvePenalty.Plus2,
                SolvePenalty.Dnf => SolvePenalty.Dnf,
                _ => SolvePenalty.Ok
            };
            var raw = Math.Max(10, s.RawMs);
            var eff = SolvePenalty.CalculateEffectiveMs(raw, pen);
            return new DailySolveItemDto(raw, pen, eff);
        }).ToList();

        var (ao5Ms, ao5Dnf, bestSingleMs) = ComputeAo5(normalized);
        var dateKey = GetTodayKey();
        var json = JsonSerializer.Serialize(normalized);

        var existing = await db.DailyChallengeEntries
            .FirstOrDefaultAsync(e => e.DateKey == dateKey && e.UserId == currentUserId.Value);

        if (existing is null)
        {
            db.DailyChallengeEntries.Add(new DailyChallengeEntry
            {
                DateKey = dateKey,
                UserId = currentUserId.Value,
                SolvesJson = json,
                Ao5Ms = ao5Ms,
                Ao5Dnf = ao5Dnf,
                BestSingleMs = bestSingleMs,
                SubmittedAt = DateTime.UtcNow
            });
        }
        else
        {
            existing.SolvesJson = json;
            existing.Ao5Ms = ao5Ms;
            existing.Ao5Dnf = ao5Dnf;
            existing.BestSingleMs = bestSingleMs;
            existing.SubmittedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
        await statsService.RecalculateUserRecordAsync(currentUserId.Value, "333");
        appCache.InvalidateDailyLeaderboard(dateKey);
        return await GetToday();
    }
}
