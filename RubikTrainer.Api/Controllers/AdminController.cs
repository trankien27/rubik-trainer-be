using System.Data;
using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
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
public class AdminController(AppDbContext db, WcaStatsService statsService, AppCacheService appCache) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private async Task<bool> IsCurrentUserAdminAsync()
    {
        return await db.Users
            .AsNoTracking()
            .Where(u => u.Id == CurrentUserId)
            .Select(u => u.Role == UserRole.Admin)
            .FirstOrDefaultAsync();
    }

    [HttpGet("dashboard")]
    public async Task<ActionResult<AdminDashboardDto>> GetDashboard([FromQuery] string? search = null)
    {
        if (!await IsCurrentUserAdminAsync())
            return Forbid();

        var totalUsers = await db.Users.CountAsync();
        var totalSolves = await db.Solves.CountAsync() + await db.DailyChallengeEntries.CountAsync() * 5;
        var totalMatches = await db.Matches.CountAsync();
        var adminCount = await db.Users.CountAsync(u => u.Role == UserRole.Admin);

        var query = db.Users.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(u =>
                u.Username.ToLower().Contains(term) ||
                u.Email.ToLower().Contains(term) ||
                u.DisplayName.ToLower().Contains(term));
        }

        var users = await query
            .OrderBy(u => u.Role)
            .ThenByDescending(u => u.CreatedAt)
            .Select(u => new
            {
                u.Id,
                u.Email,
                u.Username,
                u.DisplayName,
                u.Role,
                u.CreatedAt,
                Record = u.Records.FirstOrDefault(r => r.EventType == "333"),
                SolveCount = u.Solves.Count,
                DailySolveCount = db.DailyChallengeEntries.Count(e => e.UserId == u.Id) * 5
            })
            .ToListAsync();

        var userDtos = users.Select(u => new AdminUserDto(
            u.Id,
            u.Email,
            u.Username,
            u.DisplayName,
            u.Role,
            u.Record?.TotalSolves ?? (u.SolveCount + u.DailySolveCount),
            u.Record?.BestSingleMs,
            u.Record?.BestAo5Ms,
            u.Record?.BestAo12Ms,
            u.Record?.SoloWins ?? 0,
            u.Record?.SoloLosses ?? 0,
            u.CreatedAt)).ToList();

        return Ok(new AdminDashboardDto(
            new AdminStatsDto(totalUsers, totalSolves, totalMatches, adminCount),
            userDtos));
    }

    [HttpGet("users/{id:guid}/achievements")]
    public async Task<ActionResult<AdminUserAchievementsDto>> GetUserAchievements(Guid id)
    {
        if (!await IsCurrentUserAdminAsync())
            return Forbid();

        var userRow = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => new
            {
                u.Id,
                u.Email,
                u.Username,
                u.DisplayName,
                u.Role,
                u.CreatedAt,
                Record = u.Records.FirstOrDefault(r => r.EventType == "333"),
                SolveCount = u.Solves.Count,
                DailySolveCount = db.DailyChallengeEntries.Count(e => e.UserId == u.Id) * 5
            })
            .FirstOrDefaultAsync();

        if (userRow is null)
            return NotFound(new { message = "Không tìm thấy người dùng." });

        var userDto = new AdminUserDto(
            userRow.Id,
            userRow.Email,
            userRow.Username,
            userRow.DisplayName,
            userRow.Role,
            userRow.Record?.TotalSolves ?? (userRow.SolveCount + userRow.DailySolveCount),
            userRow.Record?.BestSingleMs,
            userRow.Record?.BestAo5Ms,
            userRow.Record?.BestAo12Ms,
            userRow.Record?.SoloWins ?? 0,
            userRow.Record?.SoloLosses ?? 0,
            userRow.CreatedAt);

        var sessions = await db.Sessions
            .AsNoTracking()
            .Where(s => s.UserId == id)
            .OrderByDescending(s => s.IsDefault)
            .ThenBy(s => s.CreatedAt)
            .Select(s => new AdminUserSessionSummaryDto(
                s.Id,
                s.Name,
                s.EventType,
                s.Solves.Count,
                s.CreatedAt))
            .ToListAsync();

        var recentSolves = await db.Solves
            .AsNoTracking()
            .Where(s => s.UserId == id)
            .OrderByDescending(s => s.CreatedAt)
            .Take(30)
            .Select(s => new AdminUserSolveDto(
                s.Id,
                s.Session.Name,
                s.RawMs,
                s.Penalty,
                s.EffectiveMs,
                s.Scramble,
                s.Ao5Ms,
                s.Ao12Ms,
                s.CreatedAt))
            .ToListAsync();

        var recentMatches = await db.Matches
            .AsNoTracking()
            .Include(m => m.Player1)
            .Include(m => m.Player2)
            .Include(m => m.Rounds)
            .Where(m => m.Player1Id == id || m.Player2Id == id)
            .OrderByDescending(m => m.CreatedAt)
            .Take(15)
            .ToListAsync();

        var matchDtos = recentMatches.Select(m => new MatchHistoryDto(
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
            m.Rounds.OrderBy(r => r.RoundNumber)
                .Select(r => new MatchHistoryRoundDto(
                    r.RoundNumber,
                    r.Scramble,
                    r.P1EffectiveMs,
                    r.P1Penalty,
                    r.P2EffectiveMs,
                    r.P2Penalty,
                    r.WinnerId))
                .ToList())).ToList();

        return Ok(new AdminUserAchievementsDto(userDto, sessions, recentSolves, matchDtos));
    }

    [HttpPost("users/{id:guid}/reset-password")]
    public async Task<ActionResult<AdminResetPasswordResponse>> ResetPassword(Guid id, AdminResetPasswordRequest req)
    {
        if (!await IsCurrentUserAdminAsync())
            return Forbid();

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (user is null)
            return NotFound(new { message = "Không tìm thấy người dùng." });

        string newPassword;
        if (!string.IsNullOrWhiteSpace(req.NewPassword))
        {
            newPassword = req.NewPassword.Trim();
            if (newPassword.Length < 6)
                return BadRequest(new { message = "Mật khẩu mới phải có ít nhất 6 ký tự." });
        }
        else
        {
            newPassword = GenerateTemporaryPassword();
        }

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
        await db.SaveChangesAsync();

        return Ok(new AdminResetPasswordResponse(user.Id, user.Username, newPassword));
    }

    [HttpPut("users/{id:guid}/role")]
    public async Task<ActionResult<AdminUserDto>> SetRole(Guid id, AdminSetRoleRequest req)
    {
        if (!await IsCurrentUserAdminAsync())
            return Forbid();

        if (req.Role is not (UserRole.Admin or UserRole.User))
            return BadRequest(new { message = "Role không hợp lệ (1 = Admin, 2 = User)." });

        if (id == CurrentUserId && req.Role != UserRole.Admin)
            return BadRequest(new { message = "Không thể tự gỡ quyền Admin của chính mình." });

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (user is null)
            return NotFound(new { message = "Không tìm thấy người dùng." });

        user.Role = req.Role;
        await db.SaveChangesAsync();

        var rec = await db.UserRecords.AsNoTracking().FirstOrDefaultAsync(r => r.UserId == id && r.EventType == "333");
        var solveCount = await db.Solves.CountAsync(s => s.UserId == id);
        var dailySolveCount = await db.DailyChallengeEntries.CountAsync(e => e.UserId == id) * 5;

        return Ok(new AdminUserDto(
            user.Id,
            user.Email,
            user.Username,
            user.DisplayName,
            user.Role,
            rec?.TotalSolves ?? (solveCount + dailySolveCount),
            rec?.BestSingleMs,
            rec?.BestAo5Ms,
            rec?.BestAo12Ms,
            rec?.SoloWins ?? 0,
            rec?.SoloLosses ?? 0,
            user.CreatedAt));
    }

    [HttpDelete("solves/{solveId:guid}")]
    public async Task<IActionResult> DeleteSolve(Guid solveId)
    {
        if (!await IsCurrentUserAdminAsync())
            return Forbid();

        var solve = await db.Solves.FirstOrDefaultAsync(s => s.Id == solveId);
        if (solve is null)
            return NotFound(new { message = "Không tìm thấy lượt giải." });

        var userId = solve.UserId;
        var sessionId = solve.SessionId;
        var eventType = solve.EventType;

        db.Solves.Remove(solve);
        await db.SaveChangesAsync();
        await statsService.RecalculateSessionAndUserRecordAsync(userId, sessionId, eventType);

        return NoContent();
    }

    private const string UiThemeSettingKey = "ui_theme";
    private const string DefaultUiTheme = "stripe";
    private static readonly HashSet<string> AllowedThemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "stripe",
        "linear",
        "bento",
        "obsidian",
        "swiss",
        "hud",
        "paper",
        "neo2",
        "classic"
    };

    [AllowAnonymous]
    [HttpGet("/api/settings/theme")]
    public async Task<ActionResult<ThemeSettingDto>> GetActiveTheme()
    {
        try
        {
            var dto = await appCache.GetOrCreateAsync(
                appCache.ActiveThemeKey,
                TimeSpan.FromMinutes(10),
                async () =>
                {
                    var setting = await db.AppSettings
                        .AsNoTracking()
                        .FirstOrDefaultAsync(s => s.Key == UiThemeSettingKey);

                    if (setting is null || !AllowedThemes.Contains(setting.Value))
                        return new ThemeSettingDto(DefaultUiTheme, null);

                    return new ThemeSettingDto(setting.Value.ToLowerInvariant(), setting.UpdatedAt);
                });
            return Ok(dto);
        }
        catch
        {
            return Ok(new ThemeSettingDto(DefaultUiTheme, null));
        }
    }

    [HttpPut("theme")]
    public async Task<ActionResult<ThemeSettingDto>> UpdateActiveTheme([FromBody] UpdateThemeRequest req)
    {
        if (!await IsCurrentUserAdminAsync())
            return Forbid();

        var normalized = req.Theme?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!AllowedThemes.Contains(normalized))
            return BadRequest(new { message = "Mẫu giao diện không hợp lệ." });

        var existing = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == UiThemeSettingKey);
        var now = DateTime.UtcNow;
        if (existing is null)
        {
            db.AppSettings.Add(new AppSetting
            {
                Key = UiThemeSettingKey,
                Value = normalized,
                UpdatedAt = now
            });
        }
        else
        {
            existing.Value = normalized;
            existing.UpdatedAt = now;
        }

        await db.SaveChangesAsync();
        appCache.InvalidateTheme();
        return Ok(new ThemeSettingDto(normalized, now));
    }

    [HttpPost("sql")]
    public async Task<ActionResult<AdminSqlResponse>> ExecuteSql([FromBody] AdminSqlRequest req)
    {
        if (!await IsCurrentUserAdminAsync())
            return Forbid();

        var sql = req.Sql?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sql))
            return BadRequest(new { message = "Vui lòng nhập câu lệnh SQL." });

        const int maxRows = 200;
        var sw = Stopwatch.StartNew();
        var conn = db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;

        try
        {
            if (shouldClose) await conn.OpenAsync();

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 15;

            var columns = new List<string>();
            var rows = new List<List<string?>>();
            var truncated = false;
            var affectedRows = 0;

            await using var reader = await cmd.ExecuteReaderAsync();
            affectedRows = reader.RecordsAffected;

            if (reader.FieldCount > 0)
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    columns.Add(reader.GetName(i));
                }

                while (await reader.ReadAsync())
                {
                    if (rows.Count >= maxRows)
                    {
                        truncated = true;
                        break;
                    }
                    var row = new List<string?>(reader.FieldCount);
                    for (var i = 0; i < reader.FieldCount; i++)
                    {
                        if (reader.IsDBNull(i)) row.Add(null);
                        else row.Add(Convert.ToString(reader.GetValue(i)));
                    }
                    rows.Add(row);
                }
            }

            sw.Stop();

            // If statement mutated data, invalidate global caches immediately
            if (affectedRows > 0 || sql.Contains("DELETE", StringComparison.OrdinalIgnoreCase) ||
                sql.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) ||
                sql.Contains("INSERT", StringComparison.OrdinalIgnoreCase))
            {
                appCache.InvalidateGlobalLeaderboards();
                appCache.InvalidateTheme();
                appCache.InvalidateDailyLeaderboard(DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd"));
            }

            return Ok(new AdminSqlResponse(columns, rows, Math.Max(0, affectedRows), truncated, sw.ElapsedMilliseconds));
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = $"Lỗi SQL: {ex.Message}" });
        }
        finally
        {
            if (shouldClose && conn.State == ConnectionState.Open)
                await conn.CloseAsync();
        }
    }

    private static string GenerateTemporaryPassword()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
        var buffer = new char[8];
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
        }
        return $"Rbk-{new string(buffer)}";
    }
}
