using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.DTOs;
using RubikTrainer.Api.Models;

namespace RubikTrainer.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/alg-practice")]
public class AlgPracticeController(AppDbContext db) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("state")]
    public async Task<ActionResult<AlgPracticeStateResponse>> GetState()
    {
        var userId = CurrentUserId;

        var learnedIds = await db.UserLearnedCases
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .Select(x => x.CaseId)
            .ToListAsync();

        var solves = await db.AlgPracticeSolves
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderByDescending(x => x.CreatedAt)
            .Take(2000)
            .Select(x => new AlgPracticeSolveDto(
                x.Id,
                x.CaseId,
                x.Category,
                x.RawMs,
                x.Penalty,
                x.EffectiveMs,
                x.CreatedAt))
            .ToListAsync();

        return Ok(new AlgPracticeStateResponse(learnedIds, solves));
    }

    [HttpPost("solves")]
    public async Task<ActionResult<AlgPracticeSolveDto>> CreateSolve(CreateAlgPracticeSolveRequest req)
    {
        var caseId = req.CaseId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(caseId) || caseId.Length > 64)
            return BadRequest(new { message = "CaseId không hợp lệ." });

        var category = NormalizeCategory(req.Category);
        var penalty = NormalizePenalty(req.Penalty);
        var rawMs = Math.Max(1, req.RawMs);

        var entity = new AlgPracticeSolve
        {
            UserId = CurrentUserId,
            CaseId = caseId,
            Category = category,
            RawMs = rawMs,
            Penalty = penalty,
            EffectiveMs = SolvePenalty.CalculateEffectiveMs(rawMs, penalty)
        };

        db.AlgPracticeSolves.Add(entity);
        await db.SaveChangesAsync();

        return Ok(MapDto(entity));
    }

    [HttpPut("solves/{id:guid}")]
    public async Task<ActionResult<AlgPracticeSolveDto>> UpdateSolve(Guid id, UpdateAlgPracticeSolveRequest req)
    {
        var userId = CurrentUserId;
        var entity = await db.AlgPracticeSolves.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId);
        if (entity is null) return NotFound();

        entity.Penalty = NormalizePenalty(req.Penalty);
        entity.EffectiveMs = SolvePenalty.CalculateEffectiveMs(entity.RawMs, entity.Penalty);
        await db.SaveChangesAsync();

        return Ok(MapDto(entity));
    }

    [HttpDelete("solves/{id:guid}")]
    public async Task<IActionResult> DeleteSolve(Guid id)
    {
        var userId = CurrentUserId;
        var entity = await db.AlgPracticeSolves.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId);
        if (entity is null) return NotFound();

        db.AlgPracticeSolves.Remove(entity);
        await db.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("cases/{caseId}/solves")]
    public async Task<IActionResult> ClearCaseSolves(string caseId)
    {
        var trimmed = caseId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed)) return BadRequest();

        var userId = CurrentUserId;
        var rows = await db.AlgPracticeSolves
            .Where(x => x.UserId == userId && x.CaseId == trimmed)
            .ToListAsync();

        if (rows.Count > 0)
        {
            db.AlgPracticeSolves.RemoveRange(rows);
            await db.SaveChangesAsync();
        }
        return NoContent();
    }

    [HttpPut("learned/{caseId}")]
    public async Task<IActionResult> SetLearned(string caseId, SetLearnedCaseRequest req)
    {
        var trimmed = caseId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 64)
            return BadRequest(new { message = "CaseId không hợp lệ." });

        var userId = CurrentUserId;
        var existing = await db.UserLearnedCases
            .FirstOrDefaultAsync(x => x.UserId == userId && x.CaseId == trimmed);

        if (req.Learned)
        {
            if (existing is null)
            {
                db.UserLearnedCases.Add(new UserLearnedCase
                {
                    UserId = userId,
                    CaseId = trimmed,
                    Category = NormalizeCategory(req.Category)
                });
                await db.SaveChangesAsync();
            }
        }
        else if (existing is not null)
        {
            db.UserLearnedCases.Remove(existing);
            await db.SaveChangesAsync();
        }

        return NoContent();
    }

    [HttpDelete("learned/category/{category}")]
    public async Task<IActionResult> ResetCategoryLearned(string category)
    {
        var norm = NormalizeCategory(category);
        var userId = CurrentUserId;
        var rows = await db.UserLearnedCases
            .Where(x => x.UserId == userId && x.Category == norm)
            .ToListAsync();

        if (rows.Count > 0)
        {
            db.UserLearnedCases.RemoveRange(rows);
            await db.SaveChangesAsync();
        }
        return NoContent();
    }

    private static string NormalizeCategory(string? cat) => cat?.Trim().ToLowerInvariant() switch
    {
        "f2l" => "f2l",
        "pll" => "pll",
        "zbll" => "zbll",
        _ => "oll"
    };

    private static string NormalizePenalty(string? penalty) => penalty?.Trim().ToUpperInvariant() switch
    {
        SolvePenalty.Plus2 => SolvePenalty.Plus2,
        SolvePenalty.Dnf => SolvePenalty.Dnf,
        _ => SolvePenalty.Ok
    };

    private static AlgPracticeSolveDto MapDto(AlgPracticeSolve x) =>
        new(x.Id, x.CaseId, x.Category, x.RawMs, x.Penalty, x.EffectiveMs, x.CreatedAt);
}
