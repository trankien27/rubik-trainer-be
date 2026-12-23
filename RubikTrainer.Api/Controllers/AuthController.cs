using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.DTOs;
using RubikTrainer.Api.Models;
using RubikTrainer.Api.Services;

namespace RubikTrainer.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController(AppDbContext db, JwtService jwtService) : ControllerBase
{
    private async Task<string> IssueRefreshTokenAsync(Guid userId)
    {
        var raw = jwtService.GenerateRefreshToken();
        var hash = jwtService.HashRefreshToken(raw);
        var now = DateTime.UtcNow;

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = userId,
            TokenHash = hash,
            CreatedAt = now,
            ExpiresAt = now.AddDays(JwtService.RefreshTokenLifetimeDays)
        });

        // Opportunistic cleanup of expired/revoked tokens for this user
        var stale = await db.RefreshTokens
            .Where(t => t.UserId == userId && (t.ExpiresAt < now || (t.RevokedAt != null && t.RevokedAt < now.AddDays(-7))))
            .ToListAsync();
        if (stale.Count > 0)
        {
            db.RefreshTokens.RemoveRange(stale);
        }

        await db.SaveChangesAsync();
        return raw;
    }

    [HttpPost("register")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var username = req.Username.Trim().ToLowerInvariant();
        var displayName = string.IsNullOrWhiteSpace(req.DisplayName) ? req.Username.Trim() : req.DisplayName.Trim();

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(username) || req.Password.Length < 6)
            return BadRequest(new { message = "Email, username và mật khẩu (>= 6 ký tự) là bắt buộc." });

        if (await db.Users.AnyAsync(u => u.Email == email || u.Username == username))
            return Conflict(new { message = "Email hoặc username đã tồn tại." });

        var user = new User
        {
            Email = email,
            Username = username,
            DisplayName = displayName,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            Role = UserRole.User
        };

        var defaultSession = new Session
        {
            UserId = user.Id,
            Name = "3x3x3 Main",
            EventType = "333",
            IsDefault = true
        };

        var defaultRecord = new UserRecord
        {
            UserId = user.Id,
            EventType = "333"
        };

        db.Users.Add(user);
        db.Sessions.Add(defaultSession);
        db.UserRecords.Add(defaultRecord);
        await db.SaveChangesAsync();

        var token = jwtService.GenerateToken(user);
        var refreshToken = await IssueRefreshTokenAsync(user.Id);
        return Ok(new AuthResponse(
            token,
            new UserDto(user.Id, user.Email, user.Username, user.DisplayName, user.Role, user.CreatedAt),
            refreshToken));
    }

    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req)
    {
        var key = req.EmailOrUsername.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == key || u.Username == key);
        if (user is null || !BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
            return Unauthorized(new { message = "Tài khoản hoặc mật khẩu không đúng." });

        var token = jwtService.GenerateToken(user);
        var refreshToken = await IssueRefreshTokenAsync(user.Id);
        return Ok(new AuthResponse(
            token,
            new UserDto(user.Id, user.Email, user.Username, user.DisplayName, user.Role, user.CreatedAt),
            refreshToken));
    }

    [HttpPost("refresh")]
    public async Task<ActionResult<AuthResponse>> Refresh([FromBody] RefreshTokenRequest req)
    {
        var raw = req.RefreshToken?.Trim();
        if (string.IsNullOrEmpty(raw))
            return Unauthorized(new { message = "Thiếu refresh token." });

        var hash = jwtService.HashRefreshToken(raw);
        var existing = await db.RefreshTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == hash);

        var now = DateTime.UtcNow;
        if (existing is null || existing.RevokedAt is not null || existing.ExpiresAt <= now)
            return Unauthorized(new { message = "Phiên đăng nhập đã hết hạn, vui lòng đăng nhập lại." });

        // Rotate refresh token (rolling 60-day session)
        var newRaw = jwtService.GenerateRefreshToken();
        var newHash = jwtService.HashRefreshToken(newRaw);

        existing.RevokedAt = now;
        existing.ReplacedByTokenHash = newHash;

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = existing.UserId,
            TokenHash = newHash,
            CreatedAt = now,
            ExpiresAt = now.AddDays(JwtService.RefreshTokenLifetimeDays)
        });
        await db.SaveChangesAsync();

        var user = existing.User;
        var newAccessToken = jwtService.GenerateToken(user);
        return Ok(new AuthResponse(
            newAccessToken,
            new UserDto(user.Id, user.Email, user.Username, user.DisplayName, user.Role, user.CreatedAt),
            newRaw));
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest? req)
    {
        var raw = req?.RefreshToken?.Trim();
        if (!string.IsNullOrEmpty(raw))
        {
            var hash = jwtService.HashRefreshToken(raw);
            var existing = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash);
            if (existing is not null && existing.RevokedAt is null)
            {
                existing.RevokedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }
        }
        return NoContent();
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<UserDto>> Me()
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return NotFound();

        return Ok(new UserDto(user.Id, user.Email, user.Username, user.DisplayName, user.Role, user.CreatedAt));
    }
}
