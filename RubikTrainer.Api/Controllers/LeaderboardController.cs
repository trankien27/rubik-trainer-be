using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.DTOs;

namespace RubikTrainer.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class LeaderboardController(AppDbContext db) : ControllerBase
{
    [Authorize]
    [HttpGet("personal")]
    public async Task<ActionResult<PersonalLeaderboardDto>> GetPersonal([FromQuery] string eventType = "333")
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var record = await db.UserRecords.AsNoTracking().FirstOrDefaultAsync(r => r.UserId == userId && r.EventType == eventType);

        var topSingles = await db.Solves
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.EventType == eventType && s.EffectiveMs != null)
            .OrderBy(s => s.EffectiveMs)
            .Take(10)
            .Select(s => new PersonalRecordEntryDto(s.Id, s.EffectiveMs!.Value, s.Scramble, s.Session.Name, s.CreatedAt))
            .ToListAsync();

        var topAo5 = await db.Solves
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.EventType == eventType && s.Ao5Ms != null)
            .OrderBy(s => s.Ao5Ms)
            .Take(10)
            .Select(s => new PersonalRecordEntryDto(s.Id, s.Ao5Ms!.Value, s.Scramble, s.Session.Name, s.CreatedAt))
            .ToListAsync();

        var topAo12 = await db.Solves
            .AsNoTracking()
            .Where(s => s.UserId == userId && s.EventType == eventType && s.Ao12Ms != null)
            .OrderBy(s => s.Ao12Ms)
            .Take(10)
            .Select(s => new PersonalRecordEntryDto(s.Id, s.Ao12Ms!.Value, s.Scramble, s.Session.Name, s.CreatedAt))
            .ToListAsync();

        return Ok(new PersonalLeaderboardDto(
            EventType: eventType,
            TotalSolves: record?.TotalSolves ?? 0,
            SoloWins: record?.SoloWins ?? 0,
            SoloLosses: record?.SoloLosses ?? 0,
            BestSingleMs: record?.BestSingleMs,
            BestAo5Ms: record?.BestAo5Ms,
            BestAo12Ms: record?.BestAo12Ms,
            TopSingles: topSingles,
            TopAo5: topAo5,
            TopAo12: topAo12
        ));
    }

    [HttpGet("global")]
    public async Task<ActionResult<List<GlobalLeaderboardEntryDto>>> GetGlobal(
        [FromQuery] string metric = "ao5",
        [FromQuery] string eventType = "333",
        [FromQuery] int limit = 50)
    {
        limit = Math.Clamp(limit, 1, 100);
        var query = db.UserRecords.AsNoTracking().Include(r => r.User).Where(r => r.EventType == eventType);

        List<GlobalLeaderboardEntryDto> results = metric.ToLowerInvariant() switch
        {
            "single" => (await query
                .Where(r => r.BestSingleMs != null)
                .OrderBy(r => r.BestSingleMs)
                .Take(limit)
                .ToListAsync())
                .Select((r, idx) => new GlobalLeaderboardEntryDto(
                    idx + 1, r.UserId, r.User.Username, r.User.DisplayName,
                    r.BestSingleMs!.Value, r.TotalSolves, r.SoloWins, r.UpdatedAt))
                .ToList(),

            "ao12" => (await query
                .Where(r => r.BestAo12Ms != null)
                .OrderBy(r => r.BestAo12Ms)
                .Take(limit)
                .ToListAsync())
                .Select((r, idx) => new GlobalLeaderboardEntryDto(
                    idx + 1, r.UserId, r.User.Username, r.User.DisplayName,
                    r.BestAo12Ms!.Value, r.TotalSolves, r.SoloWins, r.UpdatedAt))
                .ToList(),

            _ => (await query
                .Where(r => r.BestAo5Ms != null)
                .OrderBy(r => r.BestAo5Ms)
                .Take(limit)
                .ToListAsync())
                .Select((r, idx) => new GlobalLeaderboardEntryDto(
                    idx + 1, r.UserId, r.User.Username, r.User.DisplayName,
                    r.BestAo5Ms!.Value, r.TotalSolves, r.SoloWins, r.UpdatedAt))
                .ToList()
        };

        return Ok(results);
    }
}
