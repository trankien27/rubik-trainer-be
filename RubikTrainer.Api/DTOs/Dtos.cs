namespace RubikTrainer.Api.DTOs;

public record RegisterRequest(string Email, string Username, string DisplayName, string Password);
public record LoginRequest(string EmailOrUsername, string Password);
public record UserDto(Guid Id, string Email, string Username, string DisplayName, int Role, DateTime CreatedAt);
public record AuthResponse(string Token, UserDto User, string? RefreshToken = null);
public record RefreshTokenRequest(string RefreshToken);
public record LogoutRequest(string? RefreshToken);

public record CreateSessionRequest(string Name, string EventType = "333");
public record UpdateSessionRequest(string Name);
public record SessionDto(Guid Id, string Name, string EventType, bool IsDefault, int SolveCount, DateTime CreatedAt);

public record CreateSolveRequest(
    Guid SessionId,
    int RawMs,
    string Penalty,
    string Scramble,
    string? Comment,
    int? InspectionMs = null,
    string? OllCaseId = null,
    string? PllCaseId = null);

public record UpdateSolveRequest(
    string Penalty,
    string? Comment,
    string? OllCaseId = null,
    string? PllCaseId = null);

public record SolveDto(
    Guid Id,
    Guid SessionId,
    string EventType,
    int RawMs,
    string Penalty,
    int? EffectiveMs,
    string Scramble,
    string? Comment,
    int? Ao5Ms,
    bool Ao5Dnf,
    int? Ao12Ms,
    bool Ao12Dnf,
    DateTime CreatedAt,
    int? InspectionMs = null,
    string? OllCaseId = null,
    string? PllCaseId = null);

public record SessionStatsDto(
    int TotalSolves,
    int ValidSolves,
    int? BestSingleMs,
    int? WorstSingleMs,
    int? MeanMs,
    int? CurrentAo5Ms,
    bool CurrentAo5Dnf,
    int? BestAo5Ms,
    int? CurrentAo12Ms,
    bool CurrentAo12Dnf,
    int? BestAo12Ms,
    int? CurrentAo50Ms,
    bool CurrentAo50Dnf);

public record SessionSolvesResponse(SessionStatsDto Stats, List<SolveDto> Solves);

public record PersonalRecordEntryDto(Guid SolveId, int TimeMs, string Scramble, string SessionName, DateTime CreatedAt);

public record PersonalLeaderboardDto(
    string EventType,
    int TotalSolves,
    int SoloWins,
    int SoloLosses,
    int? BestSingleMs,
    int? BestAo5Ms,
    int? BestAo12Ms,
    List<PersonalRecordEntryDto> TopSingles,
    List<PersonalRecordEntryDto> TopAo5,
    List<PersonalRecordEntryDto> TopAo12);

public record GlobalLeaderboardEntryDto(
    int Rank,
    Guid UserId,
    string Username,
    string DisplayName,
    int TimeMs,
    int TotalSolves,
    int SoloWins,
    DateTime UpdatedAt);

public record MatchHistoryRoundDto(
    int RoundNumber,
    string Scramble,
    int? P1EffectiveMs,
    string P1Penalty,
    int? P2EffectiveMs,
    string P2Penalty,
    Guid? WinnerId);

public record MatchHistoryDto(
    Guid Id,
    string RoomCode,
    string Format,
    string Status,
    string Player1Name,
    string Player2Name,
    int Player1Score,
    int Player2Score,
    Guid? WinnerId,
    DateTime CreatedAt,
    DateTime? FinishedAt,
    List<MatchHistoryRoundDto> Rounds);

public record AdminStatsDto(int TotalUsers, int TotalSolves, int TotalMatches, int AdminCount);

public record AdminUserDto(
    Guid Id,
    string Email,
    string Username,
    string DisplayName,
    int Role,
    int TotalSolves,
    int? BestSingleMs,
    int? BestAo5Ms,
    int? BestAo12Ms,
    int SoloWins,
    int SoloLosses,
    DateTime CreatedAt);

public record AdminDashboardDto(AdminStatsDto Stats, List<AdminUserDto> Users);

public record AdminResetPasswordRequest(string? NewPassword);

public record AdminResetPasswordResponse(Guid UserId, string Username, string TemporaryPassword);

public record AdminSetRoleRequest(int Role);

public record AdminSqlRequest(string Sql);

public record AdminSqlResponse(
    List<string> Columns,
    List<List<string?>> Rows,
    int AffectedRows,
    bool Truncated,
    long ElapsedMs);

public record AdminUserSessionSummaryDto(Guid Id, string Name, string EventType, int SolveCount, DateTime CreatedAt);

public record AdminUserSolveDto(
    Guid Id,
    string SessionName,
    int RawMs,
    string Penalty,
    int? EffectiveMs,
    string Scramble,
    int? Ao5Ms,
    int? Ao12Ms,
    DateTime CreatedAt);

public record AdminUserAchievementsDto(
    AdminUserDto User,
    List<AdminUserSessionSummaryDto> Sessions,
    List<AdminUserSolveDto> RecentSolves,
    List<MatchHistoryDto> RecentMatches);

public record AlgPracticeSolveDto(
    Guid Id,
    string CaseId,
    string Category,
    int RawMs,
    string Penalty,
    int? EffectiveMs,
    DateTime CreatedAt);

public record AlgPracticeStateResponse(
    List<string> LearnedCaseIds,
    List<AlgPracticeSolveDto> Solves);

public record CreateAlgPracticeSolveRequest(
    string CaseId,
    string Category,
    int RawMs,
    string Penalty);

public record ThemeSettingDto(string Theme, DateTime? UpdatedAt);

public record UpdateThemeRequest(string Theme);

public record DailySolveItemDto(int RawMs, string Penalty, int? EffectiveMs);

public record SubmitDailyChallengeRequest(List<DailySolveItemDto> Solves);

public record DailyLeaderboardEntryDto(
    int Rank,
    Guid UserId,
    string Username,
    string DisplayName,
    int? Ao5Ms,
    bool Ao5Dnf,
    int? BestSingleMs,
    DateTime SubmittedAt);

public record DailyChallengeStateDto(
    string DateKey,
    List<string> Scrambles,
    DailyLeaderboardEntryDto? MyEntry,
    List<DailySolveItemDto>? MySolves,
    List<DailyLeaderboardEntryDto> Leaderboard);

public record LlComboSolveDto(
    Guid Id,
    string OllCaseId,
    string PllCaseId,
    string SetupScramble,
    int RawMs,
    int? InspectionMs,
    string Penalty,
    int? EffectiveMs,
    DateTime CreatedAt);

public record CreateLlComboSolveRequest(
    string OllCaseId,
    string PllCaseId,
    string SetupScramble,
    int RawMs,
    int? InspectionMs,
    string Penalty);

public record UpdateLlComboSolveRequest(string Penalty);

public record LlComboStateResponse(List<LlComboSolveDto> Solves);

public record UpdateAlgPracticeSolveRequest(string Penalty);

public record SetLearnedCaseRequest(string Category, bool Learned);
