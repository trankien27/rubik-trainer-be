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
public class SessionsController(AppDbContext db, WcaStatsService statsService) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<ActionResult<List<SessionDto>>> GetSessions()
    {
        var userId = CurrentUserId;
        var sessions = await db.Sessions
            .AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.IsDefault)
            .ThenBy(s => s.CreatedAt)
            .Select(s => new SessionDto(s.Id, s.Name, s.EventType, s.IsDefault, s.Solves.Count, s.CreatedAt))
            .ToListAsync();

        if (sessions.Count == 0)
        {
            var created = new Session
            {
                UserId = userId,
                Name = "3x3x3 Main",
                EventType = "333",
                IsDefault = true
            };
            db.Sessions.Add(created);
            await db.SaveChangesAsync();
            sessions.Add(new SessionDto(created.Id, created.Name, created.EventType, created.IsDefault, 0, created.CreatedAt));
        }

        return Ok(sessions);
    }

    [HttpPost]
    public async Task<ActionResult<SessionDto>> CreateSession(CreateSessionRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { message = "Tên session không được để trống." });

        var session = new Session
        {
            UserId = CurrentUserId,
            Name = req.Name.Trim(),
            EventType = string.IsNullOrWhiteSpace(req.EventType) ? "333" : req.EventType.Trim(),
            IsDefault = false
        };

        db.Sessions.Add(session);
        await db.SaveChangesAsync();

        return Ok(new SessionDto(session.Id, session.Name, session.EventType, session.IsDefault, 0, session.CreatedAt));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<SessionDto>> RenameSession(Guid id, UpdateSessionRequest req)
    {
        var session = await db.Sessions.FirstOrDefaultAsync(s => s.Id == id && s.UserId == CurrentUserId);
        if (session is null) return NotFound();

        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { message = "Tên session không được để trống." });

        session.Name = req.Name.Trim();
        await db.SaveChangesAsync();

        var count = await db.Solves.CountAsync(x => x.SessionId == id);
        return Ok(new SessionDto(session.Id, session.Name, session.EventType, session.IsDefault, count, session.CreatedAt));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteSession(Guid id)
    {
        var userId = CurrentUserId;
        var session = await db.Sessions.FirstOrDefaultAsync(s => s.Id == id && s.UserId == userId);
        if (session is null) return NotFound();
        if (session.IsDefault) return BadRequest(new { message = "Không thể xóa session mặc định." });

        var eventType = session.EventType;
        db.Sessions.Remove(session);
        await db.SaveChangesAsync();

        // Recalculate user record in case deleted session held PBs
        var fallbackSession = await db.Sessions.FirstOrDefaultAsync(s => s.UserId == userId && s.EventType == eventType);
        if (fallbackSession is not null)
        {
            await statsService.RecalculateSessionAndUserRecordAsync(userId, fallbackSession.Id, eventType);
        }

        return NoContent();
    }
}
