namespace RubikTrainer.Api.Models;

public static class UserRole
{
    public const int Admin = 1;
    public const int User = 2;
}

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public int Role { get; set; } = UserRole.User; // 1 = Admin, 2 = User
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Session> Sessions { get; set; } = new List<Session>();
    public ICollection<Solve> Solves { get; set; } = new List<Solve>();
    public ICollection<UserRecord> Records { get; set; } = new List<UserRecord>();
}

public class Session
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Name { get; set; } = "3x3x3 Main";
    public string EventType { get; set; } = "333";
    public bool IsDefault { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public User User { get; set; } = null!;
    public ICollection<Solve> Solves { get; set; } = new List<Solve>();
}

public static class SolvePenalty
{
    public const string Ok = "OK";
    public const string Plus2 = "PLUS2";
    public const string Dnf = "DNF";

    public static int? CalculateEffectiveMs(int rawMs, string penalty) => penalty switch
    {
        Ok => rawMs,
        Plus2 => rawMs + 2000,
        Dnf => null,
        _ => rawMs
    };
}

public class Solve
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public Guid UserId { get; set; }
    public string EventType { get; set; } = "333";
    public int RawMs { get; set; }
    public string Penalty { get; set; } = SolvePenalty.Ok;
    public int? EffectiveMs { get; set; }
    public string Scramble { get; set; } = string.Empty;
    public string? Comment { get; set; }
    public int? InspectionMs { get; set; }
    public string? OllCaseId { get; set; }
    public string? PllCaseId { get; set; }
    public int? Ao5Ms { get; set; }
    public int? Ao12Ms { get; set; }
    public bool Ao5Dnf { get; set; }
    public bool Ao12Dnf { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Session Session { get; set; } = null!;
    public User User { get; set; } = null!;
}

public class UserRecord
{
    public Guid UserId { get; set; }
    public string EventType { get; set; } = "333";
    public int? BestSingleMs { get; set; }
    public Guid? BestSingleSolveId { get; set; }
    public int? BestAo5Ms { get; set; }
    public int? BestAo12Ms { get; set; }
    public int TotalSolves { get; set; }
    public int SoloWins { get; set; }
    public int SoloLosses { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public User User { get; set; } = null!;
}

public class Match
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string RoomCode { get; set; } = string.Empty;
    public string EventType { get; set; } = "333";
    public string Format { get; set; } = "FIRST_TO_5"; // FIRST_TO_5 | BO5 | AO5 | AO12
    public string Status { get; set; } = "FINISHED";
    public Guid Player1Id { get; set; }
    public Guid Player2Id { get; set; }
    public Guid? WinnerId { get; set; }
    public int Player1Score { get; set; }
    public int Player2Score { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }

    public User Player1 { get; set; } = null!;
    public User Player2 { get; set; } = null!;
    public ICollection<MatchRound> Rounds { get; set; } = new List<MatchRound>();
}

public class MatchRound
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MatchId { get; set; }
    public int RoundNumber { get; set; }
    public string Scramble { get; set; } = string.Empty;
    public int? P1EffectiveMs { get; set; }
    public string P1Penalty { get; set; } = SolvePenalty.Ok;
    public int? P2EffectiveMs { get; set; }
    public string P2Penalty { get; set; } = SolvePenalty.Ok;
    public Guid? WinnerId { get; set; }

    public Match Match { get; set; } = null!;
}

public class AlgPracticeSolve
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string CaseId { get; set; } = string.Empty; // e.g. "oll-CR1", "f2l-B1", "pll-U1"
    public string Category { get; set; } = "oll"; // f2l | oll | pll
    public int RawMs { get; set; }
    public string Penalty { get; set; } = SolvePenalty.Ok;
    public int? EffectiveMs { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public User User { get; set; } = null!;
}

public class UserLearnedCase
{
    public Guid UserId { get; set; }
    public string CaseId { get; set; } = string.Empty;
    public string Category { get; set; } = "oll";
    public DateTime LearnedAt { get; set; } = DateTime.UtcNow;

    public User User { get; set; } = null!;
}

public class AppSetting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class DailyChallengeEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string DateKey { get; set; } = string.Empty; // YYYY-MM-DD (UTC+7)
    public Guid UserId { get; set; }
    public string SolvesJson { get; set; } = "[]";
    public int? Ao5Ms { get; set; }
    public bool Ao5Dnf { get; set; }
    public int? BestSingleMs { get; set; }
    public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;

    public User User { get; set; } = null!;
}

public class LlComboSolve
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string OllCaseId { get; set; } = string.Empty;
    public string PllCaseId { get; set; } = string.Empty;
    public string SetupScramble { get; set; } = string.Empty;
    public int RawMs { get; set; }
    public int? InspectionMs { get; set; }
    public string Penalty { get; set; } = SolvePenalty.Ok;
    public int? EffectiveMs { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public User User { get; set; } = null!;
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? RevokedAt { get; set; }
    public string? ReplacedByTokenHash { get; set; }

    public User User { get; set; } = null!;
}

public static class FriendshipStatus
{
    public const string Pending = "PENDING";
    public const string Accepted = "ACCEPTED";
}

public class Friendship
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RequesterId { get; set; }
    public Guid AddresseeId { get; set; }
    public string Status { get; set; } = FriendshipStatus.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? RespondedAt { get; set; }

    public User Requester { get; set; } = null!;
    public User Addressee { get; set; } = null!;
}
