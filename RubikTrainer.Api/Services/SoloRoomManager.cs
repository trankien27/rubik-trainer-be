using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Data;
using RubikTrainer.Api.Hubs;
using RubikTrainer.Api.Models;

namespace RubikTrainer.Api.Services;

public class SoloPlayerSolveRecord
{
    public int RoundNumber { get; set; }
    public int RawMs { get; set; }
    public int? EffectiveMs { get; set; }
    public string Penalty { get; set; } = SolvePenalty.Ok;
}

public class SoloPlayerState
{
    public Guid UserId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Status { get; set; } = "SCRAMBLING"; // SCRAMBLING | INSPECTING | SOLVING | DONE
    public int Score { get; set; }
    public int? CurrentRoundRawMs { get; set; }
    public int? CurrentRoundEffectiveMs { get; set; }
    public string? CurrentRoundPenalty { get; set; }
    public bool CurrentRoundSubmitted { get; set; }
    public List<SoloPlayerSolveRecord> AverageSolves { get; } = new();
}

public class SoloSpectatorState
{
    public Guid UserId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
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
    [System.Text.Json.Serialization.JsonIgnore]
    public int? P1RawMs { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int? P2RawMs { get; set; }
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

public record SoloSpectatorView(
    Guid UserId,
    string DisplayName);

public class SoloRoom
{
    public string RoomCode { get; set; } = string.Empty;
    public Guid HostUserId { get; set; }
    public string Format { get; set; } = "FIRST_TO_5"; // FIRST_TO_5 | BO5 | AO5 | AO12
    public string Status { get; set; } = "WAITING"; // WAITING | IN_PROGRESS | FINISHED
    public int MatchNumber { get; set; } = 1;
    public int CurrentRound { get; set; } = 1;
    public string CurrentScramble { get; set; } = string.Empty;
    public List<string> Scrambles { get; } = new();
    public SoloPlayerState? Player1 { get; set; }
    public SoloPlayerState? Player2 { get; set; }
    public List<SoloSpectatorState> Spectators { get; } = new();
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
    SoloPlayerView? Player1,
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
    List<Guid>? ReadyUserIds = null,
    Guid HostUserId = default,
    List<SoloSpectatorView>? Spectators = null,
    List<string>? Scrambles = null);

public record SoloPlayerView(
    Guid UserId,
    string DisplayName,
    string Status,
    int Score,
    bool SubmittedCurrentRound,
    int CompletedRounds = 0);

public class SoloRoomManager(IServiceScopeFactory scopeFactory, IHubContext<SoloHub> hubContext)
{
    private static readonly TimeSpan WaitingRoomTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DisconnectForfeitGrace = TimeSpan.FromSeconds(45);

    private readonly ConcurrentDictionary<string, SoloRoom> _rooms = new();
    private readonly ConcurrentDictionary<string, string> _connectionToRoom = new();

    public SoloRoomSnapshot CreateRoom(Guid userId, string displayName, string connectionId, string format)
    {
        PruneExpiredWaitingRooms();

        var normalizedFormat = NormalizeFormat(format);

        string code;
        do
        {
            code = GenerateCode();
        } while (_rooms.ContainsKey(code));

        var room = new SoloRoom
        {
            RoomCode = code,
            HostUserId = userId,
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

        AppendSystemMessage(room, $"{displayName} đã tạo phòng chờ ({normalizedFormat.Replace("_", " ")})");

        _rooms[code] = room;
        _connectionToRoom[connectionId] = code;
        return ToSnapshot(room);
    }

    public (SoloRoomSnapshot? Snapshot, SoloChatMessage? SystemMsg, string? Error) JoinRoom(
        string roomCode,
        Guid userId,
        string displayName,
        string connectionId)
    {
        PruneExpiredWaitingRooms();

        var code = NormalizeCode(roomCode);
        if (string.IsNullOrEmpty(code) || !_rooms.TryGetValue(code, out var room))
            return (null, null, "Không tìm thấy phòng với mã này.");

        lock (room.SyncLock)
        {
            if (room.Status == "FINISHED")
                return (null, null, "Trận đấu này đã kết thúc.");

            room.LastActivityUtc = DateTime.UtcNow;

            // Reconnect existing Player1
            if (room.Player1 is not null && room.Player1.UserId == userId)
            {
                UpdateConnectionMapping(room.Player1.ConnectionId, connectionId, code);
                room.Player1.ConnectionId = connectionId;
                return (ToSnapshot(room), null, null);
            }

            // Reconnect existing Player2
            if (room.Player2 is not null && room.Player2.UserId == userId)
            {
                UpdateConnectionMapping(room.Player2.ConnectionId, connectionId, code);
                room.Player2.ConnectionId = connectionId;
                return (ToSnapshot(room), null, null);
            }

            // Reconnect existing Spectator
            var existingSpec = room.Spectators.FirstOrDefault(s => s.UserId == userId);
            if (existingSpec is not null)
            {
                UpdateConnectionMapping(existingSpec.ConnectionId, connectionId, code);
                existingSpec.ConnectionId = connectionId;
                return (ToSnapshot(room), null, null);
            }

            SoloChatMessage sysMsg;
            if (room.Status == "WAITING" && room.Player1 is null)
            {
                room.Player1 = new SoloPlayerState
                {
                    UserId = userId,
                    DisplayName = displayName,
                    ConnectionId = connectionId,
                    Status = "SCRAMBLING"
                };
                sysMsg = AppendSystemMessage(room, $"{displayName} đã vào Bên Xanh (P1)");
            }
            else if (room.Status == "WAITING" && room.Player2 is null)
            {
                room.Player2 = new SoloPlayerState
                {
                    UserId = userId,
                    DisplayName = displayName,
                    ConnectionId = connectionId,
                    Status = "SCRAMBLING"
                };
                sysMsg = AppendSystemMessage(room, $"{displayName} đã vào Bên Đỏ (P2)");
            }
            else
            {
                room.Spectators.Add(new SoloSpectatorState
                {
                    UserId = userId,
                    DisplayName = displayName,
                    ConnectionId = connectionId
                });
                sysMsg = AppendSystemMessage(room, $"{displayName} đã vào khu vực Khán giả");
            }

            _connectionToRoom[connectionId] = code;
            return (ToSnapshot(room), sysMsg, null);
        }
    }

    public (SoloRoomSnapshot? Snapshot, SoloChatMessage? SystemMsg, string? Error) SwitchSlot(
        string roomCode,
        Guid userId,
        string displayName,
        string connectionId,
        string targetSlot)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, null, "Phòng không tồn tại.");

        var normTarget = (targetSlot ?? string.Empty).Trim().ToLowerInvariant();
        if (normTarget is not ("p1" or "p2" or "spectator"))
            return (null, null, "Vị trí chuyển đến không hợp lệ.");

        lock (room.SyncLock)
        {
            if (room.Status != "WAITING")
                return (null, null, "Chỉ có thể đổi vị trí khi đang ở phòng chờ.");

            if (!IsParticipantUnlocked(room, userId))
                return (null, null, "Bạn không thuộc phòng này.");

            if (normTarget == "p1" && room.Player1 is not null && room.Player1.UserId != userId)
                return (null, null, "Bên Xanh (P1) đã có người.");
            if (normTarget == "p2" && room.Player2 is not null && room.Player2.UserId != userId)
                return (null, null, "Bên Đỏ (P2) đã có người.");

            // Check no-op
            if ((normTarget == "p1" && room.Player1?.UserId == userId) ||
                (normTarget == "p2" && room.Player2?.UserId == userId) ||
                (normTarget == "spectator" && room.Spectators.Any(s => s.UserId == userId)))
            {
                return (ToSnapshot(room), null, null);
            }

            var resolvedName = RemoveParticipantUnlocked(room, userId) ?? displayName;
            room.ReadyUserIds.Remove(userId);
            room.LastActivityUtc = DateTime.UtcNow;

            SoloChatMessage sysMsg;
            if (normTarget == "p1")
            {
                room.Player1 = new SoloPlayerState
                {
                    UserId = userId,
                    DisplayName = resolvedName,
                    ConnectionId = connectionId,
                    Status = "SCRAMBLING"
                };
                sysMsg = AppendSystemMessage(room, $"{resolvedName} đã chuyển sang Bên Xanh (P1)");
            }
            else if (normTarget == "p2")
            {
                room.Player2 = new SoloPlayerState
                {
                    UserId = userId,
                    DisplayName = resolvedName,
                    ConnectionId = connectionId,
                    Status = "SCRAMBLING"
                };
                sysMsg = AppendSystemMessage(room, $"{resolvedName} đã chuyển sang Bên Đỏ (P2)");
            }
            else
            {
                room.Spectators.Add(new SoloSpectatorState
                {
                    UserId = userId,
                    DisplayName = resolvedName,
                    ConnectionId = connectionId
                });
                sysMsg = AppendSystemMessage(room, $"{resolvedName} đã chuyển xuống Khán giả");
            }

            return (ToSnapshot(room), sysMsg, null);
        }
    }

    public (SoloRoomSnapshot? Snapshot, SoloChatMessage? SystemMsg, string? Error) MoveUserToSlot(
        string roomCode,
        Guid requesterUserId,
        Guid targetUserId,
        string targetSlot)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, null, "Phòng không tồn tại.");

        var normTarget = (targetSlot ?? string.Empty).Trim().ToLowerInvariant();
        if (normTarget is not ("p1" or "p2" or "spectator"))
            return (null, null, "Vị trí chuyển đến không hợp lệ.");

        lock (room.SyncLock)
        {
            if (room.Status != "WAITING")
                return (null, null, "Chỉ có thể sắp xếp vị trí khi đang ở phòng chờ.");

            if (room.HostUserId != requesterUserId)
                return (null, null, "Chỉ chủ phòng mới có thể sắp xếp vị trí người khác.");

            if (!IsParticipantUnlocked(room, targetUserId))
                return (null, null, "Người chơi không còn trong phòng.");

            if (normTarget == "p1" && room.Player1 is not null && room.Player1.UserId != targetUserId)
                return (null, null, "Bên Xanh (P1) đã có người.");
            if (normTarget == "p2" && room.Player2 is not null && room.Player2.UserId != targetUserId)
                return (null, null, "Bên Đỏ (P2) đã có người.");

            var connId = GetParticipantConnectionIdUnlocked(room, targetUserId) ?? string.Empty;
            var name = RemoveParticipantUnlocked(room, targetUserId) ?? "Cuber";
            room.ReadyUserIds.Remove(targetUserId);
            room.LastActivityUtc = DateTime.UtcNow;

            SoloChatMessage sysMsg;
            if (normTarget == "p1")
            {
                room.Player1 = new SoloPlayerState
                {
                    UserId = targetUserId,
                    DisplayName = name,
                    ConnectionId = connId,
                    Status = "SCRAMBLING"
                };
                sysMsg = AppendSystemMessage(room, $"Chủ phòng đã đưa {name} lên Bên Xanh (P1)");
            }
            else if (normTarget == "p2")
            {
                room.Player2 = new SoloPlayerState
                {
                    UserId = targetUserId,
                    DisplayName = name,
                    ConnectionId = connId,
                    Status = "SCRAMBLING"
                };
                sysMsg = AppendSystemMessage(room, $"Chủ phòng đã đưa {name} lên Bên Đỏ (P2)");
            }
            else
            {
                room.Spectators.Add(new SoloSpectatorState
                {
                    UserId = targetUserId,
                    DisplayName = name,
                    ConnectionId = connId
                });
                sysMsg = AppendSystemMessage(room, $"Chủ phòng đã chuyển {name} xuống Khán giả");
            }

            return (ToSnapshot(room), sysMsg, null);
        }
    }

    public (SoloRoomSnapshot? Snapshot, SoloChatMessage? SystemMsg, string? Error) SwapSides(
        string roomCode,
        Guid requesterUserId)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, null, "Phòng không tồn tại.");

        lock (room.SyncLock)
        {
            if (room.Status != "WAITING")
                return (null, null, "Chỉ có thể đổi bên khi đang ở phòng chờ.");

            if (room.HostUserId != requesterUserId)
                return (null, null, "Chỉ chủ phòng mới có thể đổi bên.");

            (room.Player1, room.Player2) = (room.Player2, room.Player1);
            room.ReadyUserIds.Clear();
            room.LastActivityUtc = DateTime.UtcNow;
            var sysMsg = AppendSystemMessage(room, "⇄ Chủ phòng đã đổi bên giữa P1 và P2");
            return (ToSnapshot(room), sysMsg, null);
        }
    }

    public (SoloRoomSnapshot? Snapshot, string? Error) UpdateRoomFormat(
        string roomCode,
        Guid requesterUserId,
        string format)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, "Phòng không tồn tại.");

        lock (room.SyncLock)
        {
            if (room.Status != "WAITING")
                return (null, "Chỉ có thể đổi thể thức khi đang ở phòng chờ.");

            if (room.HostUserId != requesterUserId)
                return (null, "Chỉ chủ phòng mới có thể đổi thể thức.");

            room.Format = NormalizeFormat(format);
            room.LastActivityUtc = DateTime.UtcNow;
            return (ToSnapshot(room), null);
        }
    }

    public (SoloRoomSnapshot? Snapshot, SoloChatMessage? SystemMsg, string? Error) StartMatch(
        string roomCode,
        Guid requesterUserId)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, null, "Phòng không tồn tại.");

        lock (room.SyncLock)
        {
            if (room.Status != "WAITING")
                return (ToSnapshot(room), null, null);

            if (room.HostUserId != requesterUserId)
                return (null, null, "Chỉ chủ phòng mới có thể bắt đầu trận đấu.");

            if (room.Player1 is null || room.Player2 is null)
                return (null, null, "Cần đủ 2 người chơi ở Bên Xanh (P1) và Bên Đỏ (P2).");

            if (!room.ReadyUserIds.Contains(room.Player1.UserId) || !room.ReadyUserIds.Contains(room.Player2.UserId))
                return (null, null, "Cả 2 người chơi cần xác nhận Sẵn sàng trước khi bắt đầu.");

            room.Status = "IN_PROGRESS";
            room.CurrentRound = 1;
            InitializeMatchScrambles(room);
            room.WinnerId = null;
            room.P1Ao5Ms = null;
            room.P2Ao5Ms = null;
            room.Rounds.Clear();
            room.ReadyUserIds.Clear();
            room.Player1.Score = 0;
            room.Player2.Score = 0;
            room.Player1.AverageSolves.Clear();
            room.Player2.AverageSolves.Clear();
            ResetPlayerForNextRound(room.Player1);
            ResetPlayerForNextRound(room.Player2);
            room.LastActivityUtc = DateTime.UtcNow;

            var sysMsg = AppendSystemMessage(room, $"🚀 Trận đấu ({room.Format.Replace("_", " ")}) bắt đầu!");
            return (ToSnapshot(room), sysMsg, null);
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
        int solvedRoundNumber;
        string solvedScramble;
        string opponentName;
        int normalizedRawMs;
        string submittedPenalty;
        int? submittedEffectiveMs;

        lock (room.SyncLock)
        {
            if (room.Status != "IN_PROGRESS" || room.Player1 is null || room.Player2 is null)
                return (null, "Trận đấu chưa bắt đầu hoặc đã kết thúc.");

            var player = GetPlayer(room, userId);
            if (player is null) return (null, "Bạn không phải người thi đấu trong phòng này.");

            var normPenalty = penalty?.ToUpperInvariant() switch
            {
                SolvePenalty.Plus2 => SolvePenalty.Plus2,
                SolvePenalty.Dnf => SolvePenalty.Dnf,
                _ => SolvePenalty.Ok
            };

            normalizedRawMs = Math.Max(1, rawMs);
            submittedPenalty = normPenalty;
            submittedEffectiveMs = SolvePenalty.CalculateEffectiveMs(normalizedRawMs, normPenalty);
            opponentName = player.UserId == room.Player1.UserId
                ? room.Player2.DisplayName
                : room.Player1.DisplayName;

            if (IsAverageFormat(room.Format))
            {
                int targetCount = GetAverageTargetCount(room.Format);
                if (player.AverageSolves.Count >= targetCount)
                    return (ToSnapshot(room), null);

                solvedRoundNumber = player.AverageSolves.Count + 1;
                solvedScramble = solvedRoundNumber - 1 < room.Scrambles.Count
                    ? room.Scrambles[solvedRoundNumber - 1]
                    : room.CurrentScramble;

                player.AverageSolves.Add(new SoloPlayerSolveRecord
                {
                    RoundNumber = solvedRoundNumber,
                    RawMs = normalizedRawMs,
                    EffectiveMs = submittedEffectiveMs,
                    Penalty = normPenalty
                });
                player.CurrentRoundRawMs = normalizedRawMs;
                player.CurrentRoundPenalty = normPenalty;
                player.CurrentRoundEffectiveMs = submittedEffectiveMs;

                if (player.AverageSolves.Count >= targetCount)
                {
                    player.CurrentRoundSubmitted = true;
                    player.Status = "DONE";
                }
                else
                {
                    player.CurrentRoundSubmitted = false;
                    player.Status = "SCRAMBLING";
                }

                SyncAverageRoundsUnlocked(room);

                if (room.Player1.AverageSolves.Count >= targetCount &&
                    room.Player2.AverageSolves.Count >= targetCount)
                {
                    FinalizeAverageMatchUnlocked(room);
                    room.Status = "FINISHED";
                    shouldPersist = true;
                }
                else
                {
                    int minCompleted = Math.Min(room.Player1.AverageSolves.Count, room.Player2.AverageSolves.Count);
                    room.CurrentRound = Math.Min(targetCount, minCompleted + 1);
                }

                room.LastActivityUtc = DateTime.UtcNow;
                snapshot = ToSnapshot(room);
            }
            else
            {
                if (player.CurrentRoundSubmitted) return (ToSnapshot(room), null);

                solvedRoundNumber = room.CurrentRound;
                solvedScramble = room.CurrentScramble;

                player.CurrentRoundRawMs = normalizedRawMs;
                player.CurrentRoundPenalty = normPenalty;
                player.CurrentRoundEffectiveMs = submittedEffectiveMs;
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
                        P1RawMs = room.Player1.CurrentRoundRawMs,
                        P1EffectiveMs = p1Ms,
                        P1Penalty = room.Player1.CurrentRoundPenalty ?? SolvePenalty.Ok,
                        P2RawMs = room.Player2.CurrentRoundRawMs,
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

                    if (finished)
                    {
                        room.Status = "FINISHED";
                        shouldPersist = true;
                    }
                    else
                    {
                        room.CurrentRound++;
                        room.CurrentScramble = ScrambleGenerator.Generate3x3();
                        ResetPlayerForNextRound(room.Player1);
                        ResetPlayerForNextRound(room.Player2);
                    }
                }

                room.LastActivityUtc = DateTime.UtcNow;
                snapshot = ToSnapshot(room);
            }
        }

        await PersistSoloSolveAsync(
            userId,
            code,
            solvedRoundNumber,
            solvedScramble,
            normalizedRawMs,
            submittedPenalty,
            submittedEffectiveMs,
            opponentName);

        if (shouldPersist)
        {
            await PersistFinishedMatchAsync(room);
        }

        return (snapshot, null);
    }

    public async Task<(SoloRoomSnapshot? Snapshot, string? Error)> UpdateSolvePenaltyAsync(
        string roomCode,
        Guid userId,
        int roundNumber,
        string penalty)
    {
        var code = NormalizeCode(roomCode);
        if (!_rooms.TryGetValue(code, out var room))
            return (null, "Phòng không còn tồn tại.");

        var normPenalty = penalty?.ToUpperInvariant() switch
        {
            SolvePenalty.Plus2 => SolvePenalty.Plus2,
            SolvePenalty.Dnf => SolvePenalty.Dnf,
            _ => SolvePenalty.Ok
        };

        SoloRoomSnapshot snapshot;
        int? updatedEffectiveMs = null;
        bool updated = false;
        bool shouldPersistFinish = false;

        lock (room.SyncLock)
        {
            if (room.Status == "WAITING" || room.Player1 is null || room.Player2 is null)
                return (null, "Trận đấu chưa bắt đầu.");

            var player = GetPlayer(room, userId);
            if (player is null) return (null, "Bạn không phải người thi đấu trong phòng này.");

            if (IsAverageFormat(room.Format))
            {
                if (player.AverageSolves.Count == 0 || player.AverageSolves[^1].RoundNumber != roundNumber)
                    return (ToSnapshot(room), null);

                var solve = player.AverageSolves[^1];
                solve.Penalty = normPenalty;
                solve.EffectiveMs = SolvePenalty.CalculateEffectiveMs(solve.RawMs, normPenalty);
                updatedEffectiveMs = solve.EffectiveMs;
                updated = true;

                SyncAverageRoundsUnlocked(room);

                if (room.Status == "FINISHED")
                {
                    FinalizeAverageMatchUnlocked(room);
                }
            }
            else
            {
                if (roundNumber == room.CurrentRound && player.CurrentRoundSubmitted && player.CurrentRoundRawMs.HasValue)
                {
                    player.CurrentRoundPenalty = normPenalty;
                    player.CurrentRoundEffectiveMs = SolvePenalty.CalculateEffectiveMs(player.CurrentRoundRawMs.Value, normPenalty);
                    updatedEffectiveMs = player.CurrentRoundEffectiveMs;
                    updated = true;
                }
                else if (room.Rounds.Count > 0 && room.Rounds[^1].RoundNumber == roundNumber)
                {
                    var rec = room.Rounds[^1];
                    bool isP1 = player.UserId == room.Player1.UserId;
                    int? raw = isP1 ? rec.P1RawMs : rec.P2RawMs;
                    if (!raw.HasValue) return (ToSnapshot(room), null);

                    int? eff = SolvePenalty.CalculateEffectiveMs(raw.Value, normPenalty);
                    if (isP1)
                    {
                        rec.P1Penalty = normPenalty;
                        rec.P1EffectiveMs = eff;
                    }
                    else
                    {
                        rec.P2Penalty = normPenalty;
                        rec.P2EffectiveMs = eff;
                    }

                    updatedEffectiveMs = eff;
                    updated = true;

                    if (rec.P1EffectiveMs.HasValue && (!rec.P2EffectiveMs.HasValue || rec.P1EffectiveMs.Value < rec.P2EffectiveMs.Value))
                        rec.WinnerId = room.Player1.UserId;
                    else if (rec.P2EffectiveMs.HasValue && (!rec.P1EffectiveMs.HasValue || rec.P2EffectiveMs.Value < rec.P1EffectiveMs.Value))
                        rec.WinnerId = room.Player2.UserId;
                    else
                        rec.WinnerId = null;

                    room.Player1.Score = room.Rounds.Count(r => r.WinnerId == room.Player1.UserId);
                    room.Player2.Score = room.Rounds.Count(r => r.WinnerId == room.Player2.UserId);

                    if (room.Status == "IN_PROGRESS")
                    {
                        if (room.Format == "FIRST_TO_5" && (room.Player1.Score >= 5 || room.Player2.Score >= 5))
                        {
                            room.Status = "FINISHED";
                            room.WinnerId = room.Player1.Score >= 5 ? room.Player1.UserId : room.Player2.UserId;
                            shouldPersistFinish = true;
                        }
                        else if (room.Format == "BO5" && (room.Player1.Score >= 3 || room.Player2.Score >= 3))
                        {
                            room.Status = "FINISHED";
                            room.WinnerId = room.Player1.Score >= 3 ? room.Player1.UserId : room.Player2.UserId;
                            shouldPersistFinish = true;
                        }
                    }
                }
            }

            room.LastActivityUtc = DateTime.UtcNow;
            snapshot = ToSnapshot(room);
        }

        if (updated)
        {
            await UpdatePersistedSoloSolvePenaltyAsync(userId, code, roundNumber, normPenalty, updatedEffectiveMs);
        }

        if (shouldPersistFinish)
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
                var leftName = RemoveParticipantUnlocked(room, userId);
                room.ReadyUserIds.Remove(userId);

                if (leftName is not null)
                    AppendSystemMessage(room, $"{leftName} đã rời phòng");

                // Transfer host if needed
                if (room.HostUserId == userId)
                {
                    if (room.Player1 is not null) room.HostUserId = room.Player1.UserId;
                    else if (room.Player2 is not null) room.HostUserId = room.Player2.UserId;
                    else if (room.Spectators.Count > 0) room.HostUserId = room.Spectators[0].UserId;
                }

                // If room is completely empty, remove it
                if (room.Player1 is null && room.Player2 is null && room.Spectators.Count == 0)
                {
                    _rooms.TryRemove(code, out _);
                    return (code, null);
                }

                return (code, ToSnapshot(room));
            }

            // Spectator leaving during IN_PROGRESS or FINISHED
            var removedSpec = room.Spectators.RemoveAll(s => s.UserId == userId);
            if (removedSpec > 0)
            {
                return (code, ToSnapshot(room));
            }

            if (room.Status == "IN_PROGRESS" && room.Player1 is not null && room.Player2 is not null)
            {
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
                var p1Left = room.Player1 is null || room.LeftUserIds.Contains(room.Player1.UserId);
                var p2Left = room.Player2 is null || room.LeftUserIds.Contains(room.Player2.UserId);
                if (p1Left && p2Left && room.Spectators.Count == 0)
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
            if (room.Status == "WAITING")
            {
                room.LastActivityUtc = DateTime.UtcNow;
                return (code, false, 0);
            }

            // Spectators disconnecting don't trigger forfeit
            if (room.Spectators.Any(s => s.UserId == userId))
            {
                return (code, false, 0);
            }

            if (room.Status == "IN_PROGRESS" && room.Player1 is not null && room.Player2 is not null)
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
                    if (currentRoom.Status != "IN_PROGRESS" || currentRoom.Player1 is null || currentRoom.Player2 is null)
                        return;

                    var player = GetPlayer(currentRoom, userId);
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

    private static string NormalizeFormat(string? format) => format?.ToUpperInvariant() switch
    {
        "BO5" => "BO5",
        "AO5" => "AO5",
        "AO12" => "AO12",
        _ => "FIRST_TO_5"
    };

    private void UpdateConnectionMapping(string? oldConnId, string newConnId, string code)
    {
        if (!string.IsNullOrEmpty(oldConnId) && oldConnId != newConnId)
            _connectionToRoom.TryRemove(oldConnId, out _);
        _connectionToRoom[newConnId] = code;
    }

    private static SoloChatMessage AppendSystemMessage(SoloRoom room, string text)
    {
        var msg = new SoloChatMessage(
            Guid.NewGuid().ToString("N")[..12],
            Guid.Empty,
            "Hệ thống",
            text,
            "system",
            DateTime.UtcNow);
        room.ChatMessages.Add(msg);
        if (room.ChatMessages.Count > 100)
            room.ChatMessages.RemoveAt(0);
        return msg;
    }

    private static bool IsParticipantUnlocked(SoloRoom room, Guid userId) =>
        room.Player1?.UserId == userId ||
        room.Player2?.UserId == userId ||
        room.Spectators.Any(s => s.UserId == userId);

    private static string? GetParticipantConnectionIdUnlocked(SoloRoom room, Guid userId)
    {
        if (room.Player1?.UserId == userId) return room.Player1.ConnectionId;
        if (room.Player2?.UserId == userId) return room.Player2.ConnectionId;
        return room.Spectators.FirstOrDefault(s => s.UserId == userId)?.ConnectionId;
    }

    private static string? RemoveParticipantUnlocked(SoloRoom room, Guid userId)
    {
        if (room.Player1?.UserId == userId)
        {
            var name = room.Player1.DisplayName;
            room.Player1 = null;
            return name;
        }
        if (room.Player2?.UserId == userId)
        {
            var name = room.Player2.DisplayName;
            room.Player2 = null;
            return name;
        }
        var spec = room.Spectators.FirstOrDefault(s => s.UserId == userId);
        if (spec is not null)
        {
            room.Spectators.Remove(spec);
            return spec.DisplayName;
        }
        return null;
    }

    private const string SoloSessionName = "Solo 1v1";

    private async Task PersistSoloSolveAsync(
        Guid userId,
        string roomCode,
        int roundNumber,
        string scramble,
        int rawMs,
        string penalty,
        int? effectiveMs,
        string opponentName)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var statsService = scope.ServiceProvider.GetRequiredService<WcaStatsService>();

            var soloSession = await db.Sessions
                .FirstOrDefaultAsync(s => s.UserId == userId && s.EventType == "333" && s.Name == SoloSessionName);

            if (soloSession is null)
            {
                soloSession = new Session
                {
                    UserId = userId,
                    Name = SoloSessionName,
                    EventType = "333",
                    IsDefault = false
                };
                db.Sessions.Add(soloSession);
                await db.SaveChangesAsync();
            }

            var solve = new Solve
            {
                SessionId = soloSession.Id,
                UserId = userId,
                EventType = "333",
                RawMs = rawMs,
                Penalty = penalty,
                EffectiveMs = effectiveMs,
                Scramble = scramble.Trim(),
                Comment = $"Solo 1v1 · Phòng {roomCode} · Ván #{roundNumber} vs {opponentName}"
            };

            db.Solves.Add(solve);
            await db.SaveChangesAsync();

            await statsService.RecalculateSessionAndUserRecordAsync(userId, soloSession.Id, "333");
        }
        catch
        {
            // Keep realtime room responsive even if solve persistence fails transiently
        }
    }

    private async Task UpdatePersistedSoloSolvePenaltyAsync(
        Guid userId,
        string roomCode,
        int roundNumber,
        string penalty,
        int? effectiveMs)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var statsService = scope.ServiceProvider.GetRequiredService<WcaStatsService>();

            var prefix = $"Solo 1v1 · Phòng {roomCode} · Ván #{roundNumber} ";
            var solve = await db.Solves
                .Where(s => s.UserId == userId && s.Comment != null && s.Comment.StartsWith(prefix))
                .OrderByDescending(s => s.CreatedAt)
                .FirstOrDefaultAsync();

            if (solve is null) return;

            solve.Penalty = penalty;
            solve.EffectiveMs = effectiveMs;
            await db.SaveChangesAsync();

            await statsService.RecalculateSessionAndUserRecordAsync(userId, solve.SessionId, "333");
        }
        catch
        {
            // ignore transient DB error
        }
    }

    private async Task PersistFinishedMatchAsync(SoloRoom room)
    {
        if (room.Player1 is null || room.Player2 is null) return;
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
        var code = NormalizeCode(roomCode);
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
            return IsParticipantUnlocked(room, userId);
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
                if (IsParticipantUnlocked(room, userId))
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
            if (!IsParticipantUnlocked(room, userId))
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

            if (room.Player1?.UserId != userId && room.Player2?.UserId != userId)
                return (null, null, "Chỉ người chơi ở Bên Xanh (P1) hoặc Bên Đỏ (P2) mới có thể bấm Sẵn sàng.");

            room.LastActivityUtc = DateTime.UtcNow;
            if (ready) room.ReadyUserIds.Add(userId);
            else room.ReadyUserIds.Remove(userId);

            return (ToSnapshot(room), null, null);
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
            if (room.Status != "FINISHED" || room.Player1 is null || room.Player2 is null)
                return (null, null, "Chỉ có thể đấu lại sau khi trận đấu kết thúc.");

            if (room.Player1.UserId != userId && room.Player2.UserId != userId)
                return (null, null, "Bạn không phải người thi đấu trong phòng này.");

            if (room.LeftUserIds.Count > 0)
                return (null, null, "Đối thủ đã rời phòng, không thể đấu lại.");

            room.LastActivityUtc = DateTime.UtcNow;

            if (!string.IsNullOrWhiteSpace(nextFormat))
            {
                var norm = nextFormat.Trim().ToUpperInvariant();
                if (norm is "FIRST_TO_5" or "BO5" or "AO5" or "AO12")
                    room.RematchRequestedFormat = norm;
            }

            room.RematchVotes.Add(userId);
            SoloChatMessage? sysMsg = null;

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
                InitializeMatchScrambles(room);
                room.WinnerId = null;
                room.P1Ao5Ms = null;
                room.P2Ao5Ms = null;
                room.Rounds.Clear();

                room.Player1.Score = 0;
                room.Player1.AverageSolves.Clear();
                ResetPlayerForNextRound(room.Player1);
                room.Player2.Score = 0;
                room.Player2.AverageSolves.Clear();
                ResetPlayerForNextRound(room.Player2);

                sysMsg = AppendSystemMessage(room, $"🔄 Bắt đầu trận đấu lại (Trận #{room.MatchNumber} • {room.Format.Replace("_", " ")})!");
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
            if (room.Status == "FINISHED")
                return (null, "Trận đấu đã kết thúc.");

            if (!IsParticipantUnlocked(room, inviterUserId))
                return (null, "Bạn không thuộc phòng này.");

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
        if (room.Player1?.UserId == userId) return room.Player1;
        if (room.Player2?.UserId == userId) return room.Player2;
        return null;
    }

    private static bool IsAverageFormat(string format) => format is "AO5" or "AO12";

    private static int GetAverageTargetCount(string format) => format == "AO12" ? 12 : 5;

    private static void InitializeMatchScrambles(SoloRoom room)
    {
        room.Scrambles.Clear();
        if (IsAverageFormat(room.Format))
        {
            int target = GetAverageTargetCount(room.Format);
            for (int i = 0; i < target; i++)
                room.Scrambles.Add(ScrambleGenerator.Generate3x3());
            room.CurrentScramble = room.Scrambles[0];
        }
        else
        {
            room.CurrentScramble = ScrambleGenerator.Generate3x3();
            room.Scrambles.Add(room.CurrentScramble);
        }
    }

    private static void SyncAverageRoundsUnlocked(SoloRoom room)
    {
        if (room.Player1 is null || room.Player2 is null) return;
        int bothCount = Math.Min(room.Player1.AverageSolves.Count, room.Player2.AverageSolves.Count);
        room.Rounds.Clear();
        for (int i = 0; i < bothCount; i++)
        {
            var s1 = room.Player1.AverageSolves[i];
            var s2 = room.Player2.AverageSolves[i];
            Guid? winner = null;
            if (s1.EffectiveMs.HasValue && (!s2.EffectiveMs.HasValue || s1.EffectiveMs.Value < s2.EffectiveMs.Value))
                winner = room.Player1.UserId;
            else if (s2.EffectiveMs.HasValue && (!s1.EffectiveMs.HasValue || s2.EffectiveMs.Value < s1.EffectiveMs.Value))
                winner = room.Player2.UserId;

            room.Rounds.Add(new SoloRoundRecord
            {
                RoundNumber = i + 1,
                Scramble = i < room.Scrambles.Count ? room.Scrambles[i] : room.CurrentScramble,
                P1RawMs = s1.RawMs,
                P1EffectiveMs = s1.EffectiveMs,
                P1Penalty = s1.Penalty,
                P2RawMs = s2.RawMs,
                P2EffectiveMs = s2.EffectiveMs,
                P2Penalty = s2.Penalty,
                WinnerId = winner
            });
        }
        room.Player1.Score = room.Rounds.Count(r => r.WinnerId == room.Player1.UserId);
        room.Player2.Score = room.Rounds.Count(r => r.WinnerId == room.Player2.UserId);
    }

    private static void FinalizeAverageMatchUnlocked(SoloRoom room)
    {
        if (room.Player1 is null || room.Player2 is null) return;
        var p1Times = room.Player1.AverageSolves.Select(s => s.EffectiveMs).ToList();
        var p2Times = room.Player2.AverageSolves.Select(s => s.EffectiveMs).ToList();
        var p1Avg = WcaStatsService.CalculateTrimmedAverage(p1Times);
        var p2Avg = WcaStatsService.CalculateTrimmedAverage(p2Times);
        room.P1Ao5Ms = p1Avg?.ValueMs;
        room.P2Ao5Ms = p2Avg?.ValueMs;
        room.WinnerId = null;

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
            int? p1Best = p1Times.Where(t => t.HasValue).Min();
            int? p2Best = p2Times.Where(t => t.HasValue).Min();
            if (p1Best.HasValue && (!p2Best.HasValue || p1Best.Value < p2Best.Value))
                room.WinnerId = room.Player1.UserId;
            else if (p2Best.HasValue && (!p1Best.HasValue || p2Best.Value < p1Best.Value))
                room.WinnerId = room.Player2.UserId;
        }
    }

    private static void ResetPlayerForNextRound(SoloPlayerState p)
    {
        p.Status = "SCRAMBLING";
        p.CurrentRoundRawMs = null;
        p.CurrentRoundEffectiveMs = null;
        p.CurrentRoundPenalty = null;
        p.CurrentRoundSubmitted = false;
    }

    private static SoloRoomSnapshot ToSnapshot(SoloRoom r)
    {
        bool isAvg = IsAverageFormat(r.Format);
        int avgTarget = GetAverageTargetCount(r.Format);
        SoloPlayerView? ToPlayerView(SoloPlayerState? p) =>
            p is null
                ? null
                : new SoloPlayerView(
                    p.UserId,
                    p.DisplayName,
                    p.Status,
                    p.Score,
                    isAvg ? p.AverageSolves.Count >= avgTarget : p.CurrentRoundSubmitted,
                    isAvg ? p.AverageSolves.Count : r.Rounds.Count + (p.CurrentRoundSubmitted ? 1 : 0));

        return new SoloRoomSnapshot(
            r.RoomCode,
            r.Format,
            r.Status,
            r.CurrentRound,
            r.CurrentScramble,
            ToPlayerView(r.Player1),
            ToPlayerView(r.Player2),
            r.WinnerId,
            r.P1Ao5Ms,
            r.P2Ao5Ms,
            r.Rounds.ToList(),
            r.Spectators.Count + r.SpectatorConnectionIds.Count,
            r.MatchNumber,
            r.RematchVotes.ToList(),
            r.LeftUserIds.ToList(),
            r.ChatMessages.ToList(),
            r.ReadyUserIds.ToList(),
            r.HostUserId,
            r.Spectators.Select(s => new SoloSpectatorView(s.UserId, s.DisplayName)).ToList(),
            r.Scrambles.ToList()
        );
    }

    private static string GenerateCode()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return new string(Enumerable.Range(0, 6).Select(_ => chars[Random.Shared.Next(chars.Length)]).ToArray());
    }
}
