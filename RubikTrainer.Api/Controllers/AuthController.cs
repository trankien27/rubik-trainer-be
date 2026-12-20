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
        return Ok(new AuthResponse(token, new UserDto(user.Id, user.Email, user.Username, user.DisplayName, user.Role, user.CreatedAt)));
    }

    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req)
    {
        var key = req.EmailOrUsername.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == key || u.Username == key);
        if (user is null || !BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
            return Unauthorized(new { message = "Tài khoản hoặc mật khẩu không đúng." });

        var token = jwtService.GenerateToken(user);
        return Ok(new AuthResponse(token, new UserDto(user.Id, user.Email, user.Username, user.DisplayName, user.Role, user.CreatedAt)));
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
