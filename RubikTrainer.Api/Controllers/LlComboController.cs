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
[Route("api/ll-combos")]
public class LlComboController(AppDbContext db) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static string NormalizePenalty(string? raw) => raw?.ToUpperInvariant() switch
    {
        SolvePenalty.Plus2 => SolvePenalty.Plus2,
        SolvePenalty.Dnf => SolvePenalty.Dnf,
        _ => SolvePenalty.Ok
    };

    [HttpGet("state")]
    public async Task<ActionResult<LlComboStateResponse>> GetState()
    {
        var solves = await db.LlComboSolves
            .AsNoTracking()
            .Where(s => s.UserId == CurrentUserId)
            .OrderByDescending(s => s.CreatedAt)
            .Take(1000)
            .Select(s => new LlComboSolveDto(
                s.Id,
                s.OllCaseId,
                s.PllCaseId,
                s.SetupScramble,
                s.RawMs,
                s.InspectionMs,
                s.Penalty,
                s.EffectiveMs,
                s.CreatedAt))
            .ToListAsync();

        return Ok(new LlComboStateResponse(solves));
    }

    [HttpPost("solves")]
    public async Task<ActionResult<LlComboSolveDto>> CreateSolve([FromBody] CreateLlComboSolveRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.OllCaseId) || string.IsNullOrWhiteSpace(req.PllCaseId))
            return BadRequest(new { message = "Thiếu mã OLL hoặc PLL." });

        var penalty = NormalizePenalty(req.Penalty);
        var rawMs = Math.Max(10, req.RawMs);
        var eff = SolvePenalty.CalculateEffectiveMs(rawMs, penalty);
        var insp = req.InspectionMs.HasValue ? Math.Clamp(req.InspectionMs.Value, 0, 30000) : (int?)null;

        var entity = new LlComboSolve
        {
            UserId = CurrentUserId,
            OllCaseId = req.OllCaseId.Trim(),
            PllCaseId = req.PllCaseId.Trim(),
            SetupScramble = (req.SetupScramble ?? string.Empty).Trim(),
            RawMs = rawMs,
            InspectionMs = insp,
            Penalty = penalty,
            EffectiveMs = eff,
            CreatedAt = DateTime.UtcNow
        };

        db.LlComboSolves.Add(entity);
        await db.SaveChangesAsync();

        return Ok(new LlComboSolveDto(
            entity.Id,
            entity.OllCaseId,
            entity.PllCaseId,
            entity.SetupScramble,
            entity.RawMs,
            entity.InspectionMs,
            entity.Penalty,
            entity.EffectiveMs,
            entity.CreatedAt));
    }

    [HttpPut("solves/{id:guid}")]
    public async Task<ActionResult<LlComboSolveDto>> UpdateSolve(Guid id, [FromBody] UpdateLlComboSolveRequest req)
    {
        var entity = await db.LlComboSolves
            .FirstOrDefaultAsync(s => s.Id == id && s.UserId == CurrentUserId);
        if (entity is null)
            return NotFound(new { message = "Không tìm thấy lượt luyện combo." });

        entity.Penalty = NormalizePenalty(req.Penalty);
        entity.EffectiveMs = SolvePenalty.CalculateEffectiveMs(entity.RawMs, entity.Penalty);
        await db.SaveChangesAsync();

        return Ok(new LlComboSolveDto(
            entity.Id,
            entity.OllCaseId,
            entity.PllCaseId,
            entity.SetupScramble,
            entity.RawMs,
            entity.InspectionMs,
            entity.Penalty,
            entity.EffectiveMs,
            entity.CreatedAt));
    }

    [HttpDelete("solves/{id:guid}")]
    public async Task<IActionResult> DeleteSolve(Guid id)
    {
        var entity = await db.LlComboSolves
            .FirstOrDefaultAsync(s => s.Id == id && s.UserId == CurrentUserId);
        if (entity is null)
            return NotFound(new { message = "Không tìm thấy lượt luyện combo." });

        db.LlComboSolves.Remove(entity);
        await db.SaveChangesAsync();
        return NoContent();
    }
}
