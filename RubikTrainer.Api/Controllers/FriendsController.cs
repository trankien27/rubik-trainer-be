using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.DTOs;
using RubikTrainer.Api.Hubs;
using RubikTrainer.Api.Models;
using RubikTrainer.Api.Services;

namespace RubikTrainer.Api.Controllers;

[ApiController]
[Route("api/friends")]
[Authorize]
public class FriendsController(
    AppDbContext db,
    OnlinePresenceService presence,
    SoloRoomManager roomManager,
    IHubContext<SoloHub> hubContext) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<ActionResult<FriendsOverviewDto>> GetOverview()
    {
        var me = CurrentUserId;
        var friendships = await db.Friendships
            .AsNoTracking()
            .Include(f => f.Requester)
            .Include(f => f.Addressee)
            .Where(f => f.RequesterId == me || f.AddresseeId == me)
            .OrderByDescending(f => f.CreatedAt)
            .ToListAsync();

        var accepted = friendships.Where(f => f.Status == FriendshipStatus.Accepted).ToList();
        var friendUserIds = accepted
            .Select(f => f.RequesterId == me ? f.AddresseeId : f.RequesterId)
            .Distinct()
            .ToList();

        var records = await db.UserRecords
            .AsNoTracking()
            .Where(r => friendUserIds.Contains(r.UserId) && r.EventType == "333")
            .ToDictionaryAsync(r => r.UserId);

        var friendItems = accepted.Select(f =>
        {
            var other = f.RequesterId == me ? f.Addressee : f.Requester;
            records.TryGetValue(other.Id, out var rec);
            var isOnline = presence.IsOnline(other.Id);
            var inRoom = isOnline && roomManager.IsUserInAnyActiveRoom(other.Id);
            return new FriendItemDto(
                other.Id,
                other.Username,
                other.DisplayName,
                isOnline,
                inRoom,
                rec?.SoloWins ?? 0,
                rec?.SoloLosses ?? 0,
                rec?.BestSingleMs,
                f.RespondedAt ?? f.CreatedAt);
        })
        .OrderByDescending(x => x.IsOnline)
        .ThenBy(x => x.InRoom)
        .ThenBy(x => x.DisplayName)
        .ToList();

        var incoming = friendships
            .Where(f => f.Status == FriendshipStatus.Pending && f.AddresseeId == me)
            .Select(f => new FriendRequestItemDto(
                f.Id,
                f.Requester.Id,
                f.Requester.Username,
                f.Requester.DisplayName,
                presence.IsOnline(f.Requester.Id),
                f.CreatedAt))
            .ToList();

        var outgoing = friendships
            .Where(f => f.Status == FriendshipStatus.Pending && f.RequesterId == me)
            .Select(f => new FriendRequestItemDto(
                f.Id,
                f.Addressee.Id,
                f.Addressee.Username,
                f.Addressee.DisplayName,
                presence.IsOnline(f.Addressee.Id),
                f.CreatedAt))
            .ToList();

        return Ok(new FriendsOverviewDto(friendItems, incoming, outgoing));
    }

    [HttpGet("search")]
    public async Task<ActionResult<List<UserSearchItemDto>>> SearchUsers([FromQuery] string? q)
    {
        var rawQuery = (q ?? string.Empty).Trim();
        var normQuery = NormalizeSearch(rawQuery);
        if (normQuery.Length < 1)
            return Ok(new List<UserSearchItemDto>());

        var me = CurrentUserId;
        var allCandidates = await db.Users
            .AsNoTracking()
            .Where(u => u.Id != me)
            .Select(u => new { u.Id, u.Username, u.DisplayName })
            .ToListAsync();

        var users = allCandidates
            .Select(u => new
            {
                u.Id,
                u.Username,
                u.DisplayName,
                NormUser = NormalizeSearch(u.Username),
                NormDisplay = NormalizeSearch(u.DisplayName),
            })
            .Where(u => u.NormUser.Contains(normQuery) || u.NormDisplay.Contains(normQuery))
            .OrderByDescending(u => u.NormUser == normQuery || u.NormDisplay == normQuery)
            .ThenByDescending(u => u.NormDisplay.StartsWith(normQuery) || u.NormUser.StartsWith(normQuery))
            .ThenBy(u => u.DisplayName)
            .Take(15)
            .ToList();

        if (users.Count == 0)
            return Ok(new List<UserSearchItemDto>());

        var targetIds = users.Select(u => u.Id).ToList();
        var rels = await db.Friendships
            .AsNoTracking()
            .Where(f =>
                (f.RequesterId == me && targetIds.Contains(f.AddresseeId)) ||
                (f.AddresseeId == me && targetIds.Contains(f.RequesterId)))
            .ToListAsync();

        var result = users.Select(u =>
        {
            var rel = rels.FirstOrDefault(f =>
                (f.RequesterId == me && f.AddresseeId == u.Id) ||
                (f.AddresseeId == me && f.RequesterId == u.Id));

            var status = "NONE";
            if (rel is not null)
            {
                if (rel.Status == FriendshipStatus.Accepted) status = "FRIEND";
                else if (rel.RequesterId == me) status = "PENDING_OUT";
                else status = "PENDING_IN";
            }

            return new UserSearchItemDto(
                u.Id,
                u.Username,
                u.DisplayName,
                presence.IsOnline(u.Id),
                status);
        }).ToList();

        return Ok(result);
    }

    private static string NormalizeSearch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var decomposed = input.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (ch == 'đ' || ch == 'Đ') sb.Append('d');
            else sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    [HttpPost("request")]
    public async Task<IActionResult> SendRequest([FromBody] SendFriendRequestDto req)
    {
        var me = CurrentUserId;
        User? target = null;

        if (req.TargetUserId.HasValue)
        {
            target = await db.Users.FirstOrDefaultAsync(u => u.Id == req.TargetUserId.Value);
        }
        else if (!string.IsNullOrWhiteSpace(req.Username))
        {
            var normInput = NormalizeSearch(req.Username);
            var candidates = await db.Users
                .Where(u => u.Id != me)
                .ToListAsync();
            target = candidates.FirstOrDefault(u => NormalizeSearch(u.Username) == normInput)
                  ?? candidates.FirstOrDefault(u => NormalizeSearch(u.DisplayName) == normInput);
        }

        if (target is null)
            return NotFound(new { message = "Không tìm thấy người chơi này." });

        if (target.Id == me)
            return BadRequest(new { message = "Bạn không thể tự kết bạn với chính mình." });

        var existing = await db.Friendships.FirstOrDefaultAsync(f =>
            (f.RequesterId == me && f.AddresseeId == target.Id) ||
            (f.RequesterId == target.Id && f.AddresseeId == me));

        if (existing is not null)
        {
            if (existing.Status == FriendshipStatus.Accepted)
                return BadRequest(new { message = "Hai bạn đã là bạn bè rồi." });

            // If the target already sent us a request, auto-accept!
            if (existing.RequesterId == target.Id && existing.AddresseeId == me)
            {
                existing.Status = FriendshipStatus.Accepted;
                existing.RespondedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
                await NotifyFriendsUpdated(me, target.Id);
                return Ok(new { status = "ACCEPTED", message = $"Đã trở thành bạn bè với {target.DisplayName}!" });
            }

            return BadRequest(new { message = "Bạn đã gửi lời mời kết bạn cho người này rồi." });
        }

        var friendship = new Friendship
        {
            RequesterId = me,
            AddresseeId = target.Id,
            Status = FriendshipStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
        db.Friendships.Add(friendship);
        await db.SaveChangesAsync();

        await NotifyFriendsUpdated(me, target.Id);
        return Ok(new { status = "PENDING", message = $"Đã gửi lời mời kết bạn tới {target.DisplayName}." });
    }

    [HttpPost("requests/{friendshipId:guid}/accept")]
    public async Task<IActionResult> AcceptRequest(Guid friendshipId)
    {
        var me = CurrentUserId;
        var friendship = await db.Friendships.FirstOrDefaultAsync(f => f.Id == friendshipId);
        if (friendship is null)
            return NotFound(new { message = "Lời mời kết bạn không tồn tại." });

        if (friendship.AddresseeId != me)
            return Forbid();

        if (friendship.Status == FriendshipStatus.Accepted)
            return Ok(new { status = "ACCEPTED" });

        friendship.Status = FriendshipStatus.Accepted;
        friendship.RespondedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        await NotifyFriendsUpdated(me, friendship.RequesterId);
        return Ok(new { status = "ACCEPTED" });
    }

    [HttpPost("requests/{friendshipId:guid}/decline")]
    public async Task<IActionResult> DeclineOrCancelRequest(Guid friendshipId)
    {
        var me = CurrentUserId;
        var friendship = await db.Friendships.FirstOrDefaultAsync(f => f.Id == friendshipId);
        if (friendship is null)
            return NotFound(new { message = "Lời mời kết bạn không tồn tại." });

        if (friendship.AddresseeId != me && friendship.RequesterId != me)
            return Forbid();

        var otherId = friendship.RequesterId == me ? friendship.AddresseeId : friendship.RequesterId;
        db.Friendships.Remove(friendship);
        await db.SaveChangesAsync();

        await NotifyFriendsUpdated(me, otherId);
        return NoContent();
    }

    [HttpDelete("{friendUserId:guid}")]
    public async Task<IActionResult> RemoveFriend(Guid friendUserId)
    {
        var me = CurrentUserId;
        var friendship = await db.Friendships.FirstOrDefaultAsync(f =>
            (f.RequesterId == me && f.AddresseeId == friendUserId) ||
            (f.RequesterId == friendUserId && f.AddresseeId == me));

        if (friendship is null)
            return NotFound(new { message = "Không tìm thấy quan hệ bạn bè." });

        db.Friendships.Remove(friendship);
        await db.SaveChangesAsync();

        await NotifyFriendsUpdated(me, friendUserId);
        return NoContent();
    }

    private Task NotifyFriendsUpdated(Guid userA, Guid userB)
    {
        return Task.WhenAll(
            hubContext.Clients.Group($"user:{userA}").SendAsync("FriendUpdated"),
            hubContext.Clients.Group($"user:{userB}").SendAsync("FriendUpdated"));
    }
}
