using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.DTOs;

namespace RubikTrainer.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class MatchesController(AppDbContext db) : ControllerBase
{
    [HttpGet("history")]
    public async Task<ActionResult<List<MatchHistoryDto>>> GetHistory()
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var matches = await db.Matches
            .AsNoTracking()
            .Include(m => m.Player1)
            .Include(m => m.Player2)
            .Include(m => m.Rounds.OrderBy(r => r.RoundNumber))
            .Where(m => m.Player1Id == userId || m.Player2Id == userId)
            .OrderByDescending(m => m.CreatedAt)
            .Take(20)
            .ToListAsync();

        var result = matches.Select(m => new MatchHistoryDto(
            m.Id,
            m.RoomCode,
            m.Format,
            m.Status,
            m.Player1.DisplayName,
            m.Player2.DisplayName,
            m.Player1Score,
            m.Player2Score,
            m.WinnerId,
            m.CreatedAt,
            m.FinishedAt,
            m.Rounds.Select(r => new MatchHistoryRoundDto(
                r.RoundNumber, r.Scramble, r.P1EffectiveMs, r.P1Penalty, r.P2EffectiveMs, r.P2Penalty, r.WinnerId
            )).ToList()
        )).ToList();

        return Ok(result);
    }
}
