using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.DTOs;
using RubikTrainer.Api.Models;
using RubikTrainer.Api.Services;

namespace RubikTrainer.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class SolvesController(AppDbContext db, WcaStatsService statsService) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("session/{sessionId:guid}")]
    public async Task<ActionResult<SessionSolvesResponse>> GetBySession(Guid sessionId)
    {
        var userId = CurrentUserId;
        var session = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId);
        if (session is null) return NotFound();

        var solves = await db.Solves
            .AsNoTracking()
            .Where(s => s.SessionId == sessionId)
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync();

        var stats = BuildSessionStats(solves);
        var dtos = solves.Select(MapSolve).ToList();
        return Ok(new SessionSolvesResponse(stats, dtos));
    }

    [HttpGet("recent")]
    public async Task<ActionResult<List<SolveDto>>> GetRecentAllSessions([FromQuery] int take = 300)
    {
        var userId = CurrentUserId;
        var limit = Math.Clamp(take, 20, 500);
        var solves = await db.Solves
            .AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.CreatedAt)
            .Take(limit)
            .ToListAsync();

        return Ok(solves.Select(MapSolve).ToList());
    }

    [HttpPost]
    public async Task<ActionResult<SolveDto>> CreateSolve(CreateSolveRequest req)
    {
        var userId = CurrentUserId;
        var session = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == req.SessionId && s.UserId == userId);
        if (session is null) return NotFound(new { message = "Session không tồn tại." });

        var penalty = NormalizePenalty(req.Penalty);
        var solve = new Solve
        {
            SessionId = session.Id,
            UserId = userId,
            EventType = session.EventType,
            RawMs = Math.Max(1, req.RawMs),
            Penalty = penalty,
            EffectiveMs = SolvePenalty.CalculateEffectiveMs(Math.Max(1, req.RawMs), penalty),
            Scramble = req.Scramble.Trim(),
            Comment = req.Comment?.Trim(),
            InspectionMs = req.InspectionMs.HasValue ? Math.Clamp(req.InspectionMs.Value, 0, 30000) : null,
            OllCaseId = string.IsNullOrWhiteSpace(req.OllCaseId) ? null : req.OllCaseId.Trim(),
            PllCaseId = string.IsNullOrWhiteSpace(req.PllCaseId) ? null : req.PllCaseId.Trim()
        };

        db.Solves.Add(solve);
        await db.SaveChangesAsync();

        await statsService.RecalculateSessionAndUserRecordAsync(userId, session.Id, session.EventType);

        var updated = await db.Solves.AsNoTracking().FirstAsync(x => x.Id == solve.Id);
        return Ok(MapSolve(updated));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<SolveDto>> UpdateSolve(Guid id, UpdateSolveRequest req)
    {
        var userId = CurrentUserId;
        var solve = await db.Solves.FirstOrDefaultAsync(s => s.Id == id && s.UserId == userId);
        if (solve is null) return NotFound();

        solve.Penalty = NormalizePenalty(req.Penalty);
        solve.EffectiveMs = SolvePenalty.CalculateEffectiveMs(solve.RawMs, solve.Penalty);
        if (req.Comment is not null) solve.Comment = req.Comment.Trim();
        if (req.OllCaseId is not null)
            solve.OllCaseId = string.IsNullOrWhiteSpace(req.OllCaseId) ? null : req.OllCaseId.Trim();
        if (req.PllCaseId is not null)
            solve.PllCaseId = string.IsNullOrWhiteSpace(req.PllCaseId) ? null : req.PllCaseId.Trim();

        await db.SaveChangesAsync();
        await statsService.RecalculateSessionAndUserRecordAsync(userId, solve.SessionId, solve.EventType);

        var updated = await db.Solves.AsNoTracking().FirstAsync(x => x.Id == solve.Id);
        return Ok(MapSolve(updated));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteSolve(Guid id)
    {
        var userId = CurrentUserId;
        var solve = await db.Solves.FirstOrDefaultAsync(s => s.Id == id && s.UserId == userId);
        if (solve is null) return NotFound();

        var sessionId = solve.SessionId;
        var eventType = solve.EventType;
        db.Solves.Remove(solve);
        await db.SaveChangesAsync();

        await statsService.RecalculateSessionAndUserRecordAsync(userId, sessionId, eventType);
        return NoContent();
    }

    private static string NormalizePenalty(string? penalty) => penalty?.ToUpperInvariant() switch
    {
        SolvePenalty.Plus2 => SolvePenalty.Plus2,
        SolvePenalty.Dnf => SolvePenalty.Dnf,
        _ => SolvePenalty.Ok
    };

    private static SolveDto MapSolve(Solve s) => new(
        s.Id, s.SessionId, s.EventType, s.RawMs, s.Penalty, s.EffectiveMs,
        s.Scramble, s.Comment, s.Ao5Ms, s.Ao5Dnf, s.Ao12Ms, s.Ao12Dnf, s.CreatedAt,
        s.InspectionMs, s.OllCaseId, s.PllCaseId);

    private static SessionStatsDto BuildSessionStats(List<Solve> solvesDesc)
    {
        var validTimes = solvesDesc.Where(s => s.EffectiveMs.HasValue).Select(s => s.EffectiveMs!.Value).ToList();
        int? bestSingle = validTimes.Count > 0 ? validTimes.Min() : null;
        int? worstSingle = validTimes.Count > 0 ? validTimes.Max() : null;
        int? mean = validTimes.Count > 0 ? (int)Math.Round(validTimes.Average()) : null;

        var latest = solvesDesc.FirstOrDefault();
        int? bestAo5 = solvesDesc.Where(s => s.Ao5Ms.HasValue).Select(s => s.Ao5Ms).Min();
        int? bestAo12 = solvesDesc.Where(s => s.Ao12Ms.HasValue).Select(s => s.Ao12Ms).Min();

        AverageResult? currentAo50 = null;
        if (solvesDesc.Count >= 50)
        {
            var last50 = solvesDesc.Take(50).Select(s => s.EffectiveMs).ToList();
            currentAo50 = WcaStatsService.CalculateTrimmedAverage(last50);
        }

        return new SessionStatsDto(
            TotalSolves: solvesDesc.Count,
            ValidSolves: validTimes.Count,
            BestSingleMs: bestSingle,
            WorstSingleMs: worstSingle,
            MeanMs: mean,
            CurrentAo5Ms: latest?.Ao5Ms,
            CurrentAo5Dnf: latest?.Ao5Dnf ?? false,
            BestAo5Ms: bestAo5,
            CurrentAo12Ms: latest?.Ao12Ms,
            CurrentAo12Dnf: latest?.Ao12Dnf ?? false,
            BestAo12Ms: bestAo12,
            CurrentAo50Ms: currentAo50?.ValueMs,
            CurrentAo50Dnf: currentAo50?.IsDnf ?? false
        );
    }
}
