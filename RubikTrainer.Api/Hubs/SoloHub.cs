using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using RubikTrainer.Api.Services;

namespace RubikTrainer.Api.Hubs;

[Authorize]
public class SoloHub(SoloRoomManager roomManager) : Hub
{
    private Guid CurrentUserId => Guid.Parse(Context.User!.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private string CurrentDisplayName =>
        Context.User?.FindFirst("displayName")?.Value
        ?? Context.User?.Identity?.Name
        ?? "Cuber";

    public async Task<SoloRoomSnapshot> CreateRoom(string format)
    {
        var snapshot = roomManager.CreateRoom(CurrentUserId, CurrentDisplayName, Context.ConnectionId, format);
        await Groups.AddToGroupAsync(Context.ConnectionId, snapshot.RoomCode);
        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
        return snapshot;
    }

    public async Task<SoloRoomSnapshot> JoinRoom(string roomCode)
    {
        var (snapshot, error) = roomManager.JoinRoom(roomCode, CurrentUserId, CurrentDisplayName, Context.ConnectionId);
        if (error is not null || snapshot is null)
            throw new HubException(error ?? "Không thể tham gia phòng.");

        await Groups.AddToGroupAsync(Context.ConnectionId, snapshot.RoomCode);
        await Clients.Group(snapshot.RoomCode).SendAsync("RoomStateUpdated", snapshot);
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
            roomManager.HandleDisconnect(Context.ConnectionId, CurrentUserId);
        }
        await base.OnDisconnectedAsync(exception);
    }
}
