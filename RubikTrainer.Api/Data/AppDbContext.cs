using Microsoft.EntityFrameworkCore;
using RubikTrainer.Api.Models;

namespace RubikTrainer.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Solve> Solves => Set<Solve>();
    public DbSet<UserRecord> UserRecords => Set<UserRecord>();
    public DbSet<Match> Matches => Set<Match>();
    public DbSet<MatchRound> MatchRounds => Set<MatchRound>();
    public DbSet<AlgPracticeSolve> AlgPracticeSolves => Set<AlgPracticeSolve>();
    public DbSet<UserLearnedCase> UserLearnedCases => Set<UserLearnedCase>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<DailyChallengeEntry> DailyChallengeEntries => Set<DailyChallengeEntry>();
    public DbSet<LlComboSolve> LlComboSolves => Set<LlComboSolve>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Friendship> Friendships => Set<Friendship>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<User>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.Email).HasMaxLength(200).IsRequired();
            e.Property(x => x.Username).HasMaxLength(64).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(100).IsRequired();
        });

        modelBuilder.Entity<Session>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.UserId, x.EventType });
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.EventType).HasMaxLength(16).IsRequired();
            e.HasOne(x => x.User)
                .WithMany(u => u.Sessions)
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Solve>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SessionId, x.CreatedAt });
            e.HasIndex(x => new { x.UserId, x.EventType, x.CreatedAt });
            e.Property(x => x.EventType).HasMaxLength(16).IsRequired();
            e.Property(x => x.Penalty).HasMaxLength(16).IsRequired();
            e.Property(x => x.Scramble).HasMaxLength(256).IsRequired();
            e.Property(x => x.Comment).HasMaxLength(300);

            e.HasOne(x => x.Session)
                .WithMany(s => s.Solves)
                .HasForeignKey(x => x.SessionId)
                .OnDelete(DeleteBehavior.Cascade);

            e.HasOne(x => x.User)
                .WithMany(u => u.Solves)
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserRecord>(e =>
        {
            e.HasKey(x => new { x.UserId, x.EventType });
            e.HasIndex(x => new { x.EventType, x.BestSingleMs });
            e.HasIndex(x => new { x.EventType, x.BestAo5Ms });
            e.HasIndex(x => new { x.EventType, x.BestAo12Ms });
            e.Property(x => x.EventType).HasMaxLength(16).IsRequired();

            e.HasOne(x => x.User)
                .WithMany(u => u.Records)
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Match>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.RoomCode);
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.RoomCode).HasMaxLength(16).IsRequired();
            e.Property(x => x.EventType).HasMaxLength(16).IsRequired();
            e.Property(x => x.Format).HasMaxLength(24).IsRequired();
            e.Property(x => x.Status).HasMaxLength(24).IsRequired();

            e.HasOne(x => x.Player1)
                .WithMany()
                .HasForeignKey(x => x.Player1Id)
                .OnDelete(DeleteBehavior.Restrict);

            e.HasOne(x => x.Player2)
                .WithMany()
                .HasForeignKey(x => x.Player2Id)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MatchRound>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.MatchId, x.RoundNumber });
            e.Property(x => x.Scramble).HasMaxLength(256).IsRequired();
            e.Property(x => x.P1Penalty).HasMaxLength(16).IsRequired();
            e.Property(x => x.P2Penalty).HasMaxLength(16).IsRequired();

            e.HasOne(x => x.Match)
                .WithMany(m => m.Rounds)
                .HasForeignKey(x => x.MatchId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AlgPracticeSolve>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.UserId, x.CaseId, x.CreatedAt });
            e.Property(x => x.CaseId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Category).HasMaxLength(16).IsRequired();
            e.Property(x => x.Penalty).HasMaxLength(16).IsRequired();
            e.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserLearnedCase>(e =>
        {
            e.HasKey(x => new { x.UserId, x.CaseId });
            e.HasIndex(x => new { x.UserId, x.Category });
            e.Property(x => x.CaseId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Category).HasMaxLength(16).IsRequired();
            e.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AppSetting>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64).IsRequired();
            e.Property(x => x.Value).HasMaxLength(256).IsRequired();
        });

        modelBuilder.Entity<DailyChallengeEntry>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.DateKey, x.UserId }).IsUnique();
            e.HasIndex(x => new { x.DateKey, x.Ao5Dnf, x.Ao5Ms });
            e.Property(x => x.DateKey).HasMaxLength(16).IsRequired();
            e.Property(x => x.SolvesJson).IsRequired();
            e.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LlComboSolve>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
            e.HasIndex(x => new { x.UserId, x.OllCaseId, x.PllCaseId });
            e.Property(x => x.OllCaseId).HasMaxLength(64).IsRequired();
            e.Property(x => x.PllCaseId).HasMaxLength(64).IsRequired();
            e.Property(x => x.SetupScramble).HasMaxLength(256).IsRequired();
            e.Property(x => x.Penalty).HasMaxLength(16).IsRequired();
            e.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RefreshToken>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.UserId, x.ExpiresAt });
            e.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            e.Property(x => x.ReplacedByTokenHash).HasMaxLength(128);
            e.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Friendship>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.RequesterId, x.AddresseeId }).IsUnique();
            e.HasIndex(x => new { x.AddresseeId, x.Status });
            e.Property(x => x.Status).HasMaxLength(16).IsRequired();
            e.HasOne(x => x.Requester)
                .WithMany()
                .HasForeignKey(x => x.RequesterId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Addressee)
                .WithMany()
                .HasForeignKey(x => x.AddresseeId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
