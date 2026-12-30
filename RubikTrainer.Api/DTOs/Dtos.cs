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

// ===== Player Analytics =====
public record AnalyticsInsightDto(
    string Badge,
    string Tone, // info | success | warning | danger
    string Text,
    string TargetTab); // overview | cfop | habits | battle

public record AnalyticsKpiDto(
    int TotalSolves,
    int ValidSolves,
    int? BestSingleMs,
    int? BestAo5Ms,
    int? BestAo12Ms,
    int? CurrentAo50Ms,
    int? PreviousAo50Ms,
    int? MeanMs,
    int? StdDevMs,
    double? CvPct,
    int OkCount,
    int Plus2Count,
    int DnfCount,
    int CurrentStreakDays,
    int LongestStreakDays);

public record AnalyticsTrendPointDto(
    string Label,
    DateTime Timestamp,
    int? SingleMs,
    int? Ao5Ms,
    int? Ao12Ms,
    int? Ao50Ms,
    bool IsPbSingle,
    bool IsPbAo5);

public record AnalyticsHistogramBinDto(
    string Label,
    int MinMs,
    int MaxMs,
    int Count);

public record AnalyticsInspectionBucketDto(
    string Label,
    string Tone, // success | warning | danger | info
    int Count,
    double Pct,
    int? AvgSolveMs);

public record AnalyticsInspectionDto(
    int SampleCount,
    int? AvgInspectionMs,
    List<AnalyticsInspectionBucketDto> Buckets);

public record AnalyticsAlgMasteryItemDto(
    string Category,
    string Label,
    int LearnedCount,
    int TotalCount,
    int SlowCount);

public record AnalyticsLlComboSummaryDto(
    int ComboCount,
    int? AvgComboMs,
    int? AvgSeparateSumMs,
    int? TransitionOverheadMs);

public record AnalyticsWeakCaseDto(
    string CaseId,
    string Category,
    int AvgMs,
    int DiffMs,
    int Count,
    double PenaltyRatePct,
    int? DaysSinceLastPractice,
    string Tag);

public record AnalyticsCfopDto(
    List<AnalyticsAlgMasteryItemDto> Mastery,
    AnalyticsLlComboSummaryDto LlCombo,
    List<AnalyticsWeakCaseDto> WeakCases);

public record AnalyticsHeatmapDayDto(string DateKey, int Count);

public record AnalyticsTimeOfDayDto(
    string Slot,
    int Count,
    int? AvgMs,
    double DnfPct,
    bool IsBest,
    bool IsWorst);

public record AnalyticsFatiguePointDto(
    string Bucket,
    int Count,
    int? AvgMs);

public record AnalyticsHabitsDto(
    List<AnalyticsHeatmapDayDto> Heatmap,
    List<AnalyticsTimeOfDayDto> TimeOfDay,
    List<AnalyticsFatiguePointDto> FatigueCurve);

public record AnalyticsBattleFormatDto(
    string Format,
    int Played,
    int Wins,
    double WinratePct);

public record AnalyticsHeadToHeadDto(
    string OpponentName,
    int Matches,
    int Wins,
    int Losses,
    double WinratePct,
    int? MyAvgMs,
    int? OpponentAvgMs);

public record AnalyticsBattleDto(
    int TotalMatches,
    int Wins,
    int Losses,
    double WinratePct,
    int? PracticeAvgMs,
    int? BattleAvgMs,
    int? PressureDeltaMs,
    double PracticePenaltyPct,
    double BattlePenaltyPct,
    int ClutchPlayed,
    int ClutchWins,
    double ClutchRatePct,
    List<AnalyticsBattleFormatDto> FormatStats,
    List<AnalyticsHeadToHeadDto> HeadToHead);

public record PlayerAnalyticsResponse(
    string EventType,
    string Range,
    Guid? SessionId,
    List<string> AvailableEvents,
    List<SessionDto> AvailableSessions,
    AnalyticsKpiDto Kpi,
    List<AnalyticsInsightDto> Insights,
    List<AnalyticsTrendPointDto> Trend,
    List<AnalyticsHistogramBinDto> Histogram,
    AnalyticsInspectionDto Inspection,
    AnalyticsCfopDto Cfop,
    AnalyticsHabitsDto Habits,
    AnalyticsBattleDto Battle);

// ===== Friends & Online Invites =====
public record FriendItemDto(
    Guid UserId,
    string Username,
    string DisplayName,
    bool IsOnline,
    bool InRoom,
    int SoloWins,
    int SoloLosses,
    int? BestSingleMs,
    DateTime Since);

public record FriendRequestItemDto(
    Guid FriendshipId,
    Guid UserId,
    string Username,
    string DisplayName,
    bool IsOnline,
    DateTime CreatedAt);

public record FriendsOverviewDto(
    List<FriendItemDto> Friends,
    List<FriendRequestItemDto> IncomingRequests,
    List<FriendRequestItemDto> OutgoingRequests);

public record UserSearchItemDto(
    Guid UserId,
    string Username,
    string DisplayName,
    bool IsOnline,
    string RelationStatus); // NONE | FRIEND | PENDING_OUT | PENDING_IN

public record SendFriendRequestDto(Guid? TargetUserId, string? Username);
