using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.Hubs;
using RubikTrainer.Api.Models;

namespace RubikTrainer.Api.Services;

public class SoloPlayerState
{
    public Guid UserId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Status { get; set; } = "SCRAMBLING"; // SCRAMBLING | INSPECTING | SOLVING | DONE
    public int Score { get; set; }
    public int? CurrentRoundEffectiveMs { get; set; }
    public string? CurrentRoundPenalty { get; set; }
    public bool CurrentRoundSubmitted { get; set; }
}

public class SoloRoundRecord
{
    public int RoundNumber { get; set; }
    public string Scramble { get; set; } = string.Empty;
    public int? P1EffectiveMs { get; set; }
    public string P1Penalty { get; set; } = SolvePenalty.Ok;
    public int? P2EffectiveMs { get; set; }
    public string P2Penalty { get; set; } = SolvePenalty.Ok;
    public Guid? WinnerId { get; set; }
}

public record SoloChatMessage(
    string Id,
    Guid SenderId,
    string SenderName,
    string Content,
    string Kind, // "text" | "sticker" | "system"
    DateTime SentAtUtc);

public record SoloRoomInvite(
    string RoomCode,
    string Format,
    Guid FromUserId,
    string FromDisplayName,
    DateTime SentAtUtc);

public class SoloRoom
{
    public string RoomCode { get; set; } = string.Empty;
    public string Format { get; set; } = "FIRST_TO_5"; // FIRST_TO_5 | BO5 | AO5
    public string Status { get; set; } = "WAITING"; // WAITING | IN_PROGRESS | FINISHED
    public int MatchNumber { get; set; } = 1;
    public int CurrentRound { get; set; } = 1;
    public string CurrentScramble { get; set; } = string.Empty;
    public SoloPlayerState Player1 { get; set; } = null!;
    public SoloPlayerState? Player2 { get; set; }
    public Guid? WinnerId { get; set; }
    public int? P1Ao5Ms { get; set; }
    public int? P2Ao5Ms { get; set; }
    public List<SoloRoundRecord> Rounds { get; set; } = new();
    public List<SoloChatMessage> ChatMessages { get; set; } = new();
    public HashSet<Guid> ReadyUserIds { get; } = new();
    public HashSet<Guid> RematchVotes { get; } = new();
    public string? RematchRequestedFormat { get; set; }
    public HashSet<Guid> LeftUserIds { get; } = new();
    public HashSet<string> SpectatorConnectionIds { get; } = new();
    public DateTime LastActivityUtc { get; set; } = DateTime.UtcNow;
    public object SyncLock { get; } = new();
}

public record SoloRoomSnapshot(
    string RoomCode,
    string Format,
    string Status,
    int CurrentRound,
    string CurrentScramble,
    SoloPlayerView Player1,
    SoloPlayerView? Player2,
    Guid? WinnerId,
    int? P1Ao5Ms,
    int? P2Ao5Ms,
    List<SoloRoundRecord> Rounds,
    int SpectatorCount = 0,
    int MatchNumber = 1,
    List<Guid>? RematchVotes = null,
    List<Guid>? LeftUserIds = null,
    List<SoloChatMessage>? ChatMessages = null,
    List<Guid>? ReadyUserIds = null);

public record SoloPlayerView(
    Guid UserId,
    string DisplayName,
    string Status,
    int Score,
    bool SubmittedCurrentRound);

public class SoloRoomManager(IServiceScopeFactory scopeFactory, IHubContext<SoloHub> hubContext)
{
    private static readonly TimeSpan WaitingRoomTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DisconnectForfeitGrace = TimeSpan.FromSeconds(45);

    private readonly ConcurrentDictionary<string, SoloRoom> _rooms = new();
    private readonly ConcurrentDictionary<string, string> _connectionToRoom = new();

    public SoloRoomSnapshot CreateRoom(Guid userId, string displayName, string connectionId, string format)
    {
        PruneExpiredWaitingRooms();

        var normalizedFormat = format?.ToUpperInvariant() switch
        {
            "BO5" => "BO5",
            "AO5" => "AO5",
            _ => "FIRST_TO_5"
        };

        string code;
        do
        {
            code = GenerateCode();
        } while (_rooms.ContainsKey(code));

        var room = new SoloRoom
        {
            RoomCode = code,
            Format = normalizedFormat,
            Status = "WAITING",
            CurrentRound = 1,
            CurrentScramble = ScrambleGenerator.Generate3x3(),
            LastActivityUtc = DateTime.UtcNow,
            Player1 = new SoloPlayerState
            {
                UserId = userId,
                DisplayName = displayName,
                ConnectionId = connectionId,
                Status = "SCRAMBLING"
            }
        };

        _rooms[code] = room;
        _connectionToRoom[connectionId] = code;
        return ToSnapshot(room);
    }

    public (SoloRoomSnapshot? Snapshot, string? Error) JoinRoom(string roomCode, Guid userId, string displayName, string connectionId)
    {
        PruneExpiredWaitingRooms();

        var code = NormalizeCode(roomCode);
        if (string.IsNullOrEmpty(code) || !_rooms.TryGetValue(code, out var room))
            return (null, "Không tìm thấy phòng với mã này.");

        lock (room.SyncLock)
        {
            if (room.Status == "FINISHED")
                return (null, "Trận đấu này đã kết thúc.");

            room.LastActivityUtc = DateTime.UtcNow;

            // Reconnect existing player
            if (room.Player1.UserId == userId)
            {
                if (!string.IsNullOrEmpty(room.Player1.ConnectionId) && room.Player1.ConnectionId != connectionId)
                    _connectionToRoom.TryRemove(room.Player1.ConnectionId, out _);
                room.Player1.ConnectionId = connectionId;
                _connectionToRoom[connectionId] = code;
                return (ToSnapshot(room), null);
            }
            if (room.Player2 is not null && room.Player2.UserId == userId)
            {
                if (!string.IsNullOrEmpty(room.Player2.ConnectionId) && room.Player2.ConnectionId != connectionId)
                    _connectionToRoom.TryRemove(room.Player2.ConnectionId, out _);
                room.Player2.ConnectionId = connectionId;
                _connectionToRoom[connectionId] = code;
                return (ToSnapshot(room), null);
            }

            if (room.Player2 is not null)
                return (null, "Phòng đã đủ 2 người chơi.");

            room.Player2 = new SoloPlayerState
            {
                UserId = userId,
                DisplayName = displayName,
                ConnectionId = connectionId,
                Status = "SCRAMBLING"
            };
            // Stay in WAITING until both players confirm Ready
            room.Status = "WAITING";
            room.ReadyUserIds.Clear();
            room.CurrentRound = 1;
            _connectionToRoom[connectionId] = code;
            return (ToSnapshot(room), null);
        }
    }

    public SoloRoomSnapshot? UpdatePlayerStatus(string roomCode, Guid userId, string status)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room)) return null;

        lock (room.SyncLock)
        {
            var player = GetPlayer(room, userId);
            if (player is null || player.CurrentRoundSubmitted) return ToSnapshot(room);

            player.Status = status.ToUpperInvariant() switch
            {
                "INSPECTING" => "INSPECTING",
                "SOLVING" => "SOLVING",
                _ => "SCRAMBLING"
            };
            return ToSnapshot(room);
        }
    }

    public async Task<(SoloRoomSnapshot? Snapshot, string? Error)> SubmitSolveAsync(string roomCode, Guid userId, int rawMs, string penalty)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, "Phòng không tồn tại.");

        bool shouldPersist = false;
        SoloRoomSnapshot snapshot;

        lock (room.SyncLock)
        {
            if (room.Status != "IN_PROGRESS" || room.Player2 is null)
                return (null, "Trận đấu chưa bắt đầu hoặc đã kết thúc.");

            var player = GetPlayer(room, userId);
            if (player is null) return (null, "Bạn không thuộc phòng này.");
            if (player.CurrentRoundSubmitted) return (ToSnapshot(room), null);

            var normPenalty = penalty?.ToUpperInvariant() switch
            {
                SolvePenalty.Plus2 => SolvePenalty.Plus2,
                SolvePenalty.Dnf => SolvePenalty.Dnf,
                _ => SolvePenalty.Ok
            };

            player.CurrentRoundPenalty = normPenalty;
            player.CurrentRoundEffectiveMs = SolvePenalty.CalculateEffectiveMs(Math.Max(1, rawMs), normPenalty);
            player.CurrentRoundSubmitted = true;
            player.Status = "DONE";

            // If both submitted, resolve round!
            if (room.Player1.CurrentRoundSubmitted && room.Player2.CurrentRoundSubmitted)
            {
                var p1Ms = room.Player1.CurrentRoundEffectiveMs;
                var p2Ms = room.Player2.CurrentRoundEffectiveMs;
                Guid? roundWinner = null;

                if (p1Ms.HasValue && (!p2Ms.HasValue || p1Ms.Value < p2Ms.Value))
                {
                    roundWinner = room.Player1.UserId;
                    room.Player1.Score++;
                }
                else if (p2Ms.HasValue && (!p1Ms.HasValue || p2Ms.Value < p1Ms.Value))
                {
                    roundWinner = room.Player2.UserId;
                    room.Player2.Score++;
                }

                room.Rounds.Add(new SoloRoundRecord
                {
                    RoundNumber = room.CurrentRound,
                    Scramble = room.CurrentScramble,
                    P1EffectiveMs = p1Ms,
                    P1Penalty = room.Player1.CurrentRoundPenalty ?? SolvePenalty.Ok,
                    P2EffectiveMs = p2Ms,
                    P2Penalty = room.Player2.CurrentRoundPenalty ?? SolvePenalty.Ok,
                    WinnerId = roundWinner
                });

                // Check match end condition
                bool finished = false;
                if (room.Format == "FIRST_TO_5" && (room.Player1.Score >= 5 || room.Player2.Score >= 5))
                {
                    finished = true;
                    room.WinnerId = room.Player1.Score >= 5 ? room.Player1.UserId : room.Player2.UserId;
                }
                else if (room.Format == "BO5" && (room.Player1.Score >= 3 || room.Player2.Score >= 3))
                {
                    finished = true;
                    room.WinnerId = room.Player1.Score >= 3 ? room.Player1.UserId : room.Player2.UserId;
                }
                else if (room.Format == "AO5" && room.Rounds.Count >= 5)
                {
                    finished = true;
                    var p1Times = room.Rounds.Select(r => r.P1EffectiveMs).ToList();
                    var p2Times = room.Rounds.Select(r => r.P2EffectiveMs).ToList();
                    var p1Ao5 = WcaStatsService.CalculateTrimmedAverage(p1Times);
                    var p2Ao5 = WcaStatsService.CalculateTrimmedAverage(p2Times);
                    room.P1Ao5Ms = p1Ao5?.ValueMs;
                    room.P2Ao5Ms = p2Ao5?.ValueMs;

                    if (room.P1Ao5Ms.HasValue && (!room.P2Ao5Ms.HasValue || room.P1Ao5Ms.Value < room.P2Ao5Ms.Value))
                    {
                        room.WinnerId = room.Player1.UserId;
                    }
                    else if (room.P2Ao5Ms.HasValue && (!room.P1Ao5Ms.HasValue || room.P2Ao5Ms.Value < room.P1Ao5Ms.Value))
                    {
                        room.WinnerId = room.Player2.UserId;
                    }
                    else
                    {
                        // WCA 9j/9f tie-breaker: compare Best Single among the 5 attempts
                        int? p1Best = p1Times.Where(t => t.HasValue).Min();
                        int? p2Best = p2Times.Where(t => t.HasValue).Min();
                        if (p1Best.HasValue && (!p2Best.HasValue || p1Best.Value < p2Best.Value))
                            room.WinnerId = room.Player1.UserId;
                        else if (p2Best.HasValue && (!p1Best.HasValue || p2Best.Value < p1Best.Value))
                            room.WinnerId = room.Player2.UserId;
                    }
                }

                if (finished)
                {
                    room.Status = "FINISHED";
                    shouldPersist = true;
                }
                else
                {
                    // Prepare next round
                    room.CurrentRound++;
                    room.CurrentScramble = ScrambleGenerator.Generate3x3();
                    ResetPlayerForNextRound(room.Player1);
                    ResetPlayerForNextRound(room.Player2);
                }
            }

            snapshot = ToSnapshot(room);
        }

        if (shouldPersist)
        {
            await PersistFinishedMatchAsync(room);
        }

        return (snapshot, null);
    }

    public (string? RoomCode, SoloRoomSnapshot? Snapshot) HandleExplicitLeave(string connectionId, Guid userId)
    {
        if (!_connectionToRoom.TryRemove(connectionId, out var code))
            return (null, null);

        if (!_rooms.TryGetValue(code, out var room))
            return (code, null);

        lock (room.SyncLock)
        {
            if (room.Status == "WAITING")
            {
                if (room.Player2 is not null && room.Player2.UserId == userId)
                {
                    room.Player2 = null;
                    room.ReadyUserIds.Clear();
                    return (code, ToSnapshot(room));
                }
                _rooms.TryRemove(code, out _);
                return (code, null);
            }

            if (room.Status == "IN_PROGRESS" && room.Player2 is not null)
            {
                // Award forfeit win to remaining player
                room.Status = "FINISHED";
                room.WinnerId = room.Player1.UserId == userId ? room.Player2.UserId : room.Player1.UserId;
                room.LeftUserIds.Add(userId);
                room.RematchVotes.Remove(userId);
                return (code, ToSnapshot(room));
            }

            if (room.Status == "FINISHED")
            {
                room.LeftUserIds.Add(userId);
                room.RematchVotes.Remove(userId);
                var p2Left = room.Player2 is null || room.LeftUserIds.Contains(room.Player2.UserId);
                if (room.LeftUserIds.Contains(room.Player1.UserId) && p2Left)
                {
                    _rooms.TryRemove(code, out _);
                    return (code, null);
                }
                return (code, ToSnapshot(room));
            }

            return (code, ToSnapshot(room));
        }
    }

    public (string? RoomCode, bool NotifyOpponent, int GraceSeconds) HandleDisconnect(string connectionId, Guid userId)
    {
        if (!_connectionToRoom.TryRemove(connectionId, out var code))
            return (null, false, 0);

        if (!_rooms.TryGetValue(code, out var room))
            return (null, false, 0);

        bool shouldScheduleForfeit = false;
        lock (room.SyncLock)
        {
            // Keep WAITING rooms alive across transient disconnects (e.g., mobile user switching
            // apps to share the room code, or SignalR auto-reconnecting) until WaitingRoomTtl expires.
            if (room.Status == "WAITING")
            {
                room.LastActivityUtc = DateTime.UtcNow;
                return (code, false, 0);
            }

            if (room.Status == "IN_PROGRESS" && room.Player2 is not null)
            {
                shouldScheduleForfeit = true;
            }
        }

        if (shouldScheduleForfeit)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(DisconnectForfeitGrace);
                if (!_rooms.TryGetValue(code, out var currentRoom))
                    return;

                SoloRoomSnapshot? forfeitSnapshot = null;
                lock (currentRoom.SyncLock)
                {
                    if (currentRoom.Status != "IN_PROGRESS" || currentRoom.Player2 is null)
                        return;

                    var player = GetPlayer(currentRoom, userId);
                    // Only forfeit if the player has NOT reconnected with a new ConnectionId
                    if (player is null || player.ConnectionId != connectionId)
                        return;

                    currentRoom.Status = "FINISHED";
                    currentRoom.WinnerId = currentRoom.Player1.UserId == userId
                        ? currentRoom.Player2.UserId
                        : currentRoom.Player1.UserId;
                    forfeitSnapshot = ToSnapshot(currentRoom);
                }

                if (forfeitSnapshot is not null)
                {
                    await hubContext.Clients.Group(code).SendAsync("RoomStateUpdated", forfeitSnapshot);
                }
            });
            return (code, true, (int)DisconnectForfeitGrace.TotalSeconds);
        }

        return (code, false, 0);
    }

    private void PruneExpiredWaitingRooms()
    {
        var cutoff = DateTime.UtcNow - WaitingRoomTtl;
        foreach (var kv in _rooms)
        {
            var r = kv.Value;
            if (r.Status == "WAITING" && r.LastActivityUtc < cutoff)
            {
                _rooms.TryRemove(kv.Key, out _);
            }
        }
    }

    private static string NormalizeCode(string? roomCode)
    {
        if (string.IsNullOrWhiteSpace(roomCode)) return string.Empty;
        return new string(roomCode.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
    }

    private async Task PersistFinishedMatchAsync(SoloRoom room)
    {
        if (room.Player2 is null) return;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var match = new Match
            {
                RoomCode = room.RoomCode,
                EventType = "333",
                Format = room.Format,
                Status = "FINISHED",
                Player1Id = room.Player1.UserId,
                Player2Id = room.Player2.UserId,
                WinnerId = room.WinnerId,
                Player1Score = room.Player1.Score,
                Player2Score = room.Player2.Score,
                FinishedAt = DateTime.UtcNow,
                Rounds = room.Rounds.Select(r => new MatchRound
                {
                    RoundNumber = r.RoundNumber,
                    Scramble = r.Scramble,
                    P1EffectiveMs = r.P1EffectiveMs,
                    P1Penalty = r.P1Penalty,
                    P2EffectiveMs = r.P2EffectiveMs,
                    P2Penalty = r.P2Penalty,
                    WinnerId = r.WinnerId
                }).ToList()
            };

            db.Matches.Add(match);

            if (room.WinnerId.HasValue)
            {
                var winnerId = room.WinnerId.Value;
                var loserId = winnerId == room.Player1.UserId ? room.Player2.UserId : room.Player1.UserId;

                var winRec = await db.UserRecords.FirstOrDefaultAsync(r => r.UserId == winnerId && r.EventType == "333");
                if (winRec is not null) { winRec.SoloWins++; winRec.UpdatedAt = DateTime.UtcNow; }

                var loseRec = await db.UserRecords.FirstOrDefaultAsync(r => r.UserId == loserId && r.EventType == "333");
                if (loseRec is not null) { loseRec.SoloLosses++; loseRec.UpdatedAt = DateTime.UtcNow; }
            }

            await db.SaveChangesAsync();
        }
        catch
        {
            // Keep realtime room responsive even if persistence fails transiently
        }
    }

    public (SoloRoomSnapshot? Snapshot, string? Error) WatchRoom(string roomCode, string connectionId)
    {
        var code = roomCode?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!_rooms.TryGetValue(code, out var room))
            return (null, "Không tìm thấy phòng để xem trực tiếp.");

        lock (room.SyncLock)
        {
            room.SpectatorConnectionIds.Add(connectionId);
            return (ToSnapshot(room), null);
        }
    }

    public (string? RoomCode, SoloRoomSnapshot? Snapshot) LeaveWatch(string connectionId)
    {
        foreach (var kv in _rooms)
        {
            var room = kv.Value;
            lock (room.SyncLock)
            {
                if (room.SpectatorConnectionIds.Remove(connectionId))
                {
                    return (room.RoomCode, ToSnapshot(room));
                }
            }
        }
        return (null, null);
    }

    public bool IsUserInRoom(string roomCode, Guid userId)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room)) return false;
        lock (room.SyncLock)
        {
            return room.Player1.UserId == userId || room.Player2?.UserId == userId;
        }
    }

    public bool IsUserInAnyActiveRoom(Guid userId)
    {
        foreach (var kv in _rooms)
        {
            var room = kv.Value;
            lock (room.SyncLock)
            {
                if (room.Status == "FINISHED" && room.LeftUserIds.Contains(userId))
                    continue;
                if (room.Player1.UserId == userId || room.Player2?.UserId == userId)
                    return true;
            }
        }
        return false;
    }

    public (SoloChatMessage? Message, string? Error) AddChatMessage(
        string roomCode,
        Guid userId,
        string displayName,
        string content,
        string kind)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, "Phòng không tồn tại.");

        var trimmed = (content ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
            return (null, "Nội dung tin nhắn trống.");
        if (trimmed.Length > 300)
            trimmed = trimmed[..300];

        var normKind = kind?.ToLowerInvariant() == "sticker" ? "sticker" : "text";

        lock (room.SyncLock)
        {
            if (room.Player1.UserId != userId && room.Player2?.UserId != userId)
                return (null, "Bạn không thuộc phòng này.");

            room.LastActivityUtc = DateTime.UtcNow;
            var msg = new SoloChatMessage(
                Guid.NewGuid().ToString("N")[..12],
                userId,
                displayName,
                trimmed,
                normKind,
                DateTime.UtcNow);

            room.ChatMessages.Add(msg);
            if (room.ChatMessages.Count > 100)
                room.ChatMessages.RemoveAt(0);

            return (msg, null);
        }
    }

    public (SoloRoomSnapshot? Snapshot, SoloChatMessage? SystemMsg, string? Error) SetPlayerReady(
        string roomCode,
        Guid userId,
        bool ready)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, null, "Phòng không tồn tại.");

        lock (room.SyncLock)
        {
            if (room.Status != "WAITING")
                return (ToSnapshot(room), null, null);

            if (room.Player2 is null)
                return (null, null, "Đang chờ đối thủ vào phòng.");

            if (room.Player1.UserId != userId && room.Player2.UserId != userId)
                return (null, null, "Bạn không thuộc phòng này.");

            room.LastActivityUtc = DateTime.UtcNow;
            if (ready) room.ReadyUserIds.Add(userId);
            else room.ReadyUserIds.Remove(userId);

            SoloChatMessage? sysMsg = null;
            if (room.ReadyUserIds.Contains(room.Player1.UserId) && room.ReadyUserIds.Contains(room.Player2.UserId))
            {
                room.Status = "IN_PROGRESS";
                room.CurrentRound = 1;
                room.CurrentScramble = ScrambleGenerator.Generate3x3();
                room.ReadyUserIds.Clear();
                ResetPlayerForNextRound(room.Player1);
                ResetPlayerForNextRound(room.Player2);

                sysMsg = new SoloChatMessage(
                    Guid.NewGuid().ToString("N")[..12],
                    Guid.Empty,
                    "Hệ thống",
                    "🚀 Cả hai đã sẵn sàng! Trận đấu bắt đầu!",
                    "system",
                    DateTime.UtcNow);
                room.ChatMessages.Add(sysMsg);
                if (room.ChatMessages.Count > 100)
                    room.ChatMessages.RemoveAt(0);
            }

            return (ToSnapshot(room), sysMsg, null);
        }
    }

    public (SoloRoomSnapshot? Snapshot, SoloChatMessage? SystemMsg, string? Error) RequestRematch(
        string roomCode,
        Guid userId,
        string? nextFormat = null)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, null, "Phòng không còn tồn tại.");

        lock (room.SyncLock)
        {
            if (room.Status != "FINISHED" || room.Player2 is null)
                return (null, null, "Chỉ có thể đấu lại sau khi trận đấu kết thúc.");

            if (room.Player1.UserId != userId && room.Player2.UserId != userId)
                return (null, null, "Bạn không thuộc phòng này.");

            if (room.LeftUserIds.Count > 0)
                return (null, null, "Đối thủ đã rời phòng, không thể đấu lại.");

            room.LastActivityUtc = DateTime.UtcNow;

            if (!string.IsNullOrWhiteSpace(nextFormat))
            {
                var norm = nextFormat.Trim().ToUpperInvariant();
                if (norm is "FIRST_TO_5" or "BO5" or "AO5")
                    room.RematchRequestedFormat = norm;
            }

            room.RematchVotes.Add(userId);
            SoloChatMessage? sysMsg = null;

            // Both players agreed -> reset room in-place!
            if (room.RematchVotes.Contains(room.Player1.UserId) && room.RematchVotes.Contains(room.Player2.UserId))
            {
                room.MatchNumber++;
                if (!string.IsNullOrEmpty(room.RematchRequestedFormat))
                    room.Format = room.RematchRequestedFormat;

                room.RematchRequestedFormat = null;
                room.RematchVotes.Clear();
                room.LeftUserIds.Clear();
                room.Status = "IN_PROGRESS";
                room.CurrentRound = 1;
                room.CurrentScramble = ScrambleGenerator.Generate3x3();
                room.WinnerId = null;
                room.P1Ao5Ms = null;
                room.P2Ao5Ms = null;
                room.Rounds.Clear();

                room.Player1.Score = 0;
                ResetPlayerForNextRound(room.Player1);
                room.Player2.Score = 0;
                ResetPlayerForNextRound(room.Player2);

                sysMsg = new SoloChatMessage(
                    Guid.NewGuid().ToString("N")[..12],
                    Guid.Empty,
                    "Hệ thống",
                    $"🔄 Bắt đầu trận đấu lại (Trận #{room.MatchNumber} • {room.Format.Replace("_", " ")})!",
                    "system",
                    DateTime.UtcNow);
                room.ChatMessages.Add(sysMsg);
                if (room.ChatMessages.Count > 100)
                    room.ChatMessages.RemoveAt(0);
            }

            return (ToSnapshot(room), sysMsg, null);
        }
    }

    public (SoloRoomSnapshot? Snapshot, string? Error) CancelRematch(string roomCode, Guid userId)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, "Phòng không tồn tại.");

        lock (room.SyncLock)
        {
            if (room.Status != "FINISHED")
                return (ToSnapshot(room), null);

            room.RematchVotes.Remove(userId);
            return (ToSnapshot(room), null);
        }
    }

    public (SoloRoomInvite? Invite, string? Error) BuildRoomInvite(
        string roomCode,
        Guid inviterUserId,
        string inviterDisplayName)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, "Phòng không tồn tại hoặc đã hết hạn.");

        lock (room.SyncLock)
        {
            if (room.Status != "WAITING" || room.Player2 is not null)
                return (null, "Phòng đã đủ người hoặc trận đấu đã bắt đầu.");

            if (room.Player1.UserId != inviterUserId)
                return (null, "Chỉ chủ phòng mới có thể mời bạn vào phòng.");

            room.LastActivityUtc = DateTime.UtcNow;
            var invite = new SoloRoomInvite(
                room.RoomCode,
                room.Format,
                inviterUserId,
                inviterDisplayName,
                DateTime.UtcNow);
            return (invite, null);
        }
    }

    private static SoloPlayerState? GetPlayer(SoloRoom room, Guid userId)
    {
        if (room.Player1.UserId == userId) return room.Player1;
        if (room.Player2?.UserId == userId) return room.Player2;
        return null;
    }

    private static void ResetPlayerForNextRound(SoloPlayerState p)
    {
        p.Status = "SCRAMBLING";
        p.CurrentRoundEffectiveMs = null;
        p.CurrentRoundPenalty = null;
        p.CurrentRoundSubmitted = false;
    }

    private static SoloRoomSnapshot ToSnapshot(SoloRoom r) => new(
        r.RoomCode,
        r.Format,
        r.Status,
        r.CurrentRound,
        r.CurrentScramble,
        new SoloPlayerView(r.Player1.UserId, r.Player1.DisplayName, r.Player1.Status, r.Player1.Score, r.Player1.CurrentRoundSubmitted),
        r.Player2 is null ? null : new SoloPlayerView(r.Player2.UserId, r.Player2.DisplayName, r.Player2.Status, r.Player2.Score, r.Player2.CurrentRoundSubmitted),
        r.WinnerId,
        r.P1Ao5Ms,
        r.P2Ao5Ms,
        r.Rounds.ToList(),
        r.SpectatorConnectionIds.Count,
        r.MatchNumber,
        r.RematchVotes.ToList(),
        r.LeftUserIds.ToList(),
        r.ChatMessages.ToList(),
        r.ReadyUserIds.ToList()
    );

    private static string GenerateCode()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return new string(Enumerable.Range(0, 6).Select(_ => chars[Random.Shared.Next(chars.Length)]).ToArray());
    }
}
