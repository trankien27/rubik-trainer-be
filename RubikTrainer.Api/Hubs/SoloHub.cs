using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.Models;
using RubikTrainer.Api.Services;

namespace RubikTrainer.Api.Hubs;

[Authorize]
public class SoloHub(
    SoloRoomManager roomManager,
    OnlinePresenceService presence,
    IServiceScopeFactory scopeFactory) : Hub
{
    private Guid CurrentUserId => Guid.Parse(Context.User!.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string CurrentDisplayName =>
        Context.User?.FindFirst("displayName")?.Value
        ?? Context.User?.Identity?.Name
        ?? "Cuber";

    public override async Task OnConnectedAsync()
    {
        if (Context.User?.Identity?.IsAuthenticated == true)
        {
            var userId = CurrentUserId;
            await Groups.AddToGroupAsync(Context.ConnectionId, $"user:{userId}");
            var becameOnline = presence.AddConnection(userId, Context.ConnectionId);
            if (becameOnline)
            {
                await NotifyFriendsPresenceAsync(userId, isOnline: true);
            }
        }
        await base.OnConnectedAsync();
    }

    public async Task<SoloRoomSnapshot> CreateRoom(string format)
    {
        var snapshot = roomManager.CreateRoom(CurrentUserId, CurrentDisplayName, Context.ConnectionId, format);
        await Groups.AddToGroupAsync(Context.ConnectionId, snapshot.RoomCode);
        await Clients.OthersInGroup(snapshot.RoomCode).SendAsync("OpponentConnectionChanged", CurrentUserId, false, 0);
        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        await NotifyFriendsPresenceAsync(CurrentUserId, isOnline: true);
        return snapshot;
    }

    public async Task<SoloRoomSnapshot> JoinRoom(string roomCode)
    {
        var (snapshot, sysMsg, error) = roomManager.JoinRoom(roomCode, CurrentUserId, CurrentDisplayName, Context.ConnectionId);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể tham gia phòng.");

        await Groups.AddToGroupAsync(Context.ConnectionId, snapshot.RoomCode);
        await Clients.OthersInGroup(snapshot.RoomCode).SendAsync("OpponentConnectionChanged", CurrentUserId, false, 0);
        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        if (sysMsg is not null)
            await Clients.Group(snapshot.RoomCode).SendAsync("RoomChatMessage", sysMsg);
        await NotifyFriendsPresenceAsync(CurrentUserId, isOnline: true);
        return snapshot;
    }

    public async Task<SoloRoomSnapshot> SwitchSlot(string roomCode, string targetSlot)
    {
        var (snapshot, sysMsg, error) = roomManager.SwitchSlot(
            roomCode, CurrentUserId, CurrentDisplayName, Context.ConnectionId, targetSlot);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể đổi vị trí.");

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        if (sysMsg is not null)
            await Clients.Group(snapshot.RoomCode).SendAsync("RoomChatMessage", sysMsg);
        return snapshot;
    }

    public async Task<SoloRoomSnapshot> MoveUserToSlot(string roomCode, Guid targetUserId, string targetSlot)
    {
        var (snapshot, sysMsg, error) = roomManager.MoveUserToSlot(
            roomCode, CurrentUserId, targetUserId, targetSlot);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể sắp xếp vị trí.");

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        if (sysMsg is not null)
            await Clients.Group(snapshot.RoomCode).SendAsync("RoomChatMessage", sysMsg);
        return snapshot;
    }

    public async Task<SoloRoomSnapshot> SwapSides(string roomCode)
    {
        var (snapshot, sysMsg, error) = roomManager.SwapSides(roomCode, CurrentUserId);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể đổi bên.");

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        if (sysMsg is not null)
            await Clients.Group(snapshot.RoomCode).SendAsync("RoomChatMessage", sysMsg);
        return snapshot;
    }

    public async Task<SoloRoomSnapshot> UpdateRoomFormat(string roomCode, string format)
    {
        var (snapshot, error) = roomManager.UpdateRoomFormat(roomCode, CurrentUserId, format);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể đổi thể thức.");

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        return snapshot;
    }

    public async Task<SoloRoomSnapshot> StartMatch(string roomCode)
    {
        var (snapshot, sysMsg, error) = roomManager.StartMatch(roomCode, CurrentUserId);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể bắt đầu trận đấu.");

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        if (sysMsg is not null)
            await Clients.Group(snapshot.RoomCode).SendAsync("RoomChatMessage", sysMsg);
        return snapshot;
    }

    public async Task<SoloRoomSnapshot> WatchRoom(string roomCode)
    {
        var (snapshot, error) = roomManager.WatchRoom(roomCode, Context.ConnectionId);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể xem phòng này.");

        await Groups.AddToGroupAsync(Context.ConnectionId, snapshot.RoomCode);
        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        return snapshot;
    }

    public async Task LeaveWatch(string roomCode)
    {
        var (code, snapshot) = roomManager.LeaveWatch(Context.ConnectionId);
        var targetCode = code ?? roomCode?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(targetCode))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, targetCode);
            if (snapshot is not null)
            {
                await Clients.Group(targetCode).SendAsync("RoomStateUpdated", snapshot);
            }
        }
    }

    public async Task UpdateStatus(string roomCode, string status)
    {
        var snapshot = roomManager.UpdatePlayerStatus(roomCode, CurrentUserId, status);
        if (snapshot is not null)
        {
            await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        }
    }

    public async Task SubmitSolve(string roomCode, int rawMs, string penalty)
    {
        var (snapshot, error) = await roomManager.SubmitSolveAsync(roomCode, CurrentUserId, rawMs, penalty);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể gửi kết quả.");

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
    }

    public async Task UpdateSolvePenalty(string roomCode, int roundNumber, string penalty)
    {
        var (snapshot, error) = await roomManager.UpdateSolvePenaltyAsync(roomCode, CurrentUserId, roundNumber, penalty);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể cập nhật phạt thời gian.");

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
    }

    public async Task SetReady(string roomCode, bool ready = true)
    {
        var (snapshot, sysMsg, error) = roomManager.SetPlayerReady(roomCode, CurrentUserId, ready);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể xác nhận sẵn sàng.");

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        if (sysMsg is not null)
        {
            await Clients.Group(snapshot.RoomCode).SendAsync("RoomChatMessage", sysMsg);
        }
    }

    public async Task RequestRematch(string roomCode, string? nextFormat = null)
    {
        var (snapshot, sysMsg, error) = roomManager.RequestRematch(roomCode, CurrentUserId, nextFormat);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể yêu cầu đấu lại.");

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        if (sysMsg is not null)
        {
            await Clients.Group(snapshot.RoomCode).SendAsync("RoomChatMessage", sysMsg);
        }
    }

    public async Task CancelRematch(string roomCode)
    {
        var (snapshot, error) = roomManager.CancelRematch(roomCode, CurrentUserId);
        if (error is not null || snapshot is null)
            return;

        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
    }

    public async Task SendChatMessage(string roomCode, string content, string kind = "text")
    {
        var code = roomCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var (msg, error) = roomManager.AddChatMessage(code, CurrentUserId, CurrentDisplayName, content, kind);
        if (error is not null || msg is null)
            throw new HubException(error ?? "Không thể gửi tin nhắn.");

        await Clients.Group(code).SendAsync("RoomChatMessage", msg);
        if (msg.Kind == "sticker")
        {
            await Clients.Group(code).SendAsync("RoomReaction", CurrentUserId, msg.Content);
        }
    }

    public async Task InviteFriendToRoom(string roomCode, Guid friendUserId)
    {
        if (friendUserId == CurrentUserId)
            throw new HubException("Không thể tự mời chính mình.");

        if (!presence.IsOnline(friendUserId))
            throw new HubException("Bạn bè này hiện đang offline.");

        var (invite, error) = roomManager.BuildRoomInvite(roomCode, CurrentUserId, CurrentDisplayName);
        if (error is not null || invite is null)
            throw new HubException(error ?? "Không thể gửi lời mời.");

        await Clients.Group($"user:{friendUserId}").SendAsync("RoomInviteReceived", invite);
    }

    public async Task DeclineRoomInvite(string roomCode, Guid fromUserId)
    {
        await Clients.Group($"user:{fromUserId}").SendAsync(
            "RoomInviteDeclined",
            roomCode,
            CurrentUserId,
            CurrentDisplayName);
    }

    public async Task LeaveRoom(string roomCode)
    {
        var (code, snapshot) = roomManager.HandleExplicitLeave(Context.ConnectionId, CurrentUserId);
        if (code is not null)
        {
            await Clients.OthersInGroup(code).SendAsync("PeerMediaStateUpdated", CurrentUserId, false, false);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, code);
            if (snapshot is not null)
            {
                await Clients.Group(code).SendAsync("RoomStateUpdated", snapshot);
            }
            await NotifyFriendsPresenceAsync(CurrentUserId, isOnline: true);
        }
    }

    public async Task SendWebRtcSignal(string roomCode, string type, string payload)
    {
        var code = roomCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(code) || !roomManager.IsUserInRoom(code, CurrentUserId))
            return;

        await Clients.OthersInGroup(code).SendAsync("WebRtcSignal", CurrentUserId, type, payload);
    }

    public async Task UpdateMediaState(string roomCode, bool camEnabled, bool micEnabled)
    {
        var code = roomCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(code) || !roomManager.IsUserInRoom(code, CurrentUserId))
            return;

        await Clients.OthersInGroup(code).SendAsync("PeerMediaStateUpdated", CurrentUserId, camEnabled, micEnabled);
    }

    public async Task SendReaction(string roomCode, string reaction)
    {
        var code = roomCode?.Trim().ToUpperInvariant() ?? string.Empty;
        var text = reaction?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(text) || text.Length > 32)
            return;
        if (!roomManager.IsUserInRoom(code, CurrentUserId))
            return;

        await Clients.Group(code).SendAsync("RoomReaction", CurrentUserId, text);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var (watchCode, watchSnapshot) = roomManager.LeaveWatch(Context.ConnectionId);
        if (watchCode is not null && watchSnapshot is not null)
        {
            await Clients.Group(watchCode).SendAsync("RoomStateUpdated", watchSnapshot);
        }

        if (Context.User?.Identity?.IsAuthenticated == true)
        {
            var userId = CurrentUserId;
            var (roomCode, notifyOpponent, graceSec) = roomManager.HandleDisconnect(Context.ConnectionId, userId);
            if (notifyOpponent && !string.IsNullOrEmpty(roomCode))
            {
                await Clients.OthersInGroup(roomCode).SendAsync("OpponentConnectionChanged", userId, true, graceSec);
            }
            var (_, wentOffline) = presence.RemoveConnection(Context.ConnectionId);
            if (wentOffline)
            {
                await NotifyFriendsPresenceAsync(userId, isOnline: false);
            }
        }
        await base.OnDisconnectedAsync(exception);
    }

    private async Task NotifyFriendsPresenceAsync(Guid userId, bool isOnline)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var friendIds = await db.Friendships
                .AsNoTracking()
                .Where(f => f.Status == FriendshipStatus.Accepted &&
                            (f.RequesterId == userId || f.AddresseeId == userId))
                .Select(f => f.RequesterId == userId ? f.AddresseeId : f.RequesterId)
                .ToListAsync();

            var inRoom = isOnline && roomManager.IsUserInAnyActiveRoom(userId);
            foreach (var fid in friendIds)
            {
                if (presence.IsOnline(fid))
                {
                    await Clients.Group($"user:{fid}").SendAsync("FriendPresenceChanged", userId, isOnline, inRoom);
                }
            }
        }
        catch
        {
            // Keep SignalR hub responsive if DB is temporarily unreachable
        }
    }
}
