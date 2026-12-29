using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Tidybox.Data;

public sealed class TidyboxDb(DbContextOptions<TidyboxDb> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<GoogleToken> GoogleTokens => Set<GoogleToken>();
    public DbSet<GmailLabel> GmailLabels => Set<GmailLabel>();
    public DbSet<ActionLog> ActionLogs => Set<ActionLog>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Classification> Classifications => Set<Classification>();
    public DbSet<Rule> Rules => Set<Rule>();
    public DbSet<ServiceDomain> ServiceDomains => Set<ServiceDomain>();
    public DbSet<Preview> Previews => Set<Preview>();
    public DbSet<AppFlag> AppFlags => Set<AppFlag>();
    public DbSet<ResortJob> ResortJobs => Set<ResortJob>();
    public DbSet<AiJob> AiJobs => Set<AiJob>();
    public DbSet<AiRun> AiRuns => Set<AiRun>();
    public DbSet<AiState> AiStates => Set<AiState>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite hands DateTime back as Unspecified; every DateTime stored here is UTC.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>().HasIndex(a => a.Email).IsUnique();
        modelBuilder.Entity<Account>().Property(a => a.Status).HasConversion<string>();
        modelBuilder.Entity<GoogleToken>().HasKey(t => t.Key);
        modelBuilder.Entity<GmailLabel>().HasKey(l => new { l.AccountId, l.Name });
        modelBuilder.Entity<GmailLabel>().Property(l => l.GmailLabelId).IsRequired();
        modelBuilder.Entity<GmailLabel>().HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ActionLog>().HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ActionLog>().HasIndex(l => l.ExecutedAtUtc);
        modelBuilder.Entity<Message>().HasOne<Account>().WithMany().HasForeignKey(m => m.AccountId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Message>().HasIndex(m => new { m.AccountId, m.GmailId }).IsUnique();
        modelBuilder.Entity<Message>().HasIndex(m => new { m.AccountId, m.InternalDateUtc });
        modelBuilder.Entity<Message>().HasIndex(m => m.FromDomain);
        modelBuilder.Entity<Message>().HasIndex(m => new { m.AccountId, m.State });
        modelBuilder.Entity<Message>().HasIndex(m => m.FromAddress);
        modelBuilder.Entity<Message>().Property(m => m.State).HasConversion<string>();
        modelBuilder.Entity<Classification>().HasKey(c => c.MessageId);
        modelBuilder.Entity<Classification>().HasOne<Message>().WithOne().HasForeignKey<Classification>(c => c.MessageId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Classification>().Property(c => c.Source).HasConversion<string>();
        modelBuilder.Entity<Rule>().Property(r => r.Combinator).HasConversion<string>();
        modelBuilder.Entity<ServiceDomain>().HasKey(s => s.Domain);
        modelBuilder.Entity<ServiceDomain>().Property(s => s.Source).HasConversion<string>();
        modelBuilder.Entity<Preview>().HasOne<Rule>().WithMany().HasForeignKey(p => p.RuleId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AppFlag>().HasKey(f => f.Key);
        modelBuilder.Entity<ResortJob>().HasOne<Account>().WithMany().HasForeignKey(j => j.AccountId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ResortJob>().Property(j => j.State).HasConversion<string>().IsConcurrencyToken();
        modelBuilder.Entity<AiJob>().HasOne<Message>().WithOne().HasForeignKey<AiJob>(j => j.MessageId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AiJob>().HasIndex(j => j.State);
        modelBuilder.Entity<AiJob>().Property(j => j.State).HasConversion<string>();
        modelBuilder.Entity<AiJob>().Property(j => j.Priority).HasConversion<string>();
        modelBuilder.Entity<AiRun>().HasIndex(r => r.StartedAtUtc);
        modelBuilder.Entity<AiRun>().Property(r => r.Outcome).HasConversion<string>();
        modelBuilder.Entity<AiState>().HasData(new AiState { Id = AiState.SingleId, ReviewAll = true });
    }
}

public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

public enum AccountStatus { Connected, NeedsReauth }

public sealed class Account
{
    public required string Id { get; init; }
    public required string Email { get; set; }
    public ulong? HistoryId { get; set; }
    public AccountStatus Status { get; set; }
    public DateTime ConnectedAtUtc { get; set; }
    public DateTime? LastSyncAtUtc { get; set; }
    public DateTime? GapFromUtc { get; set; }
    public DateTime? GapToUtc { get; set; }
    public int? InboxUnread { get; set; }
    // Later than now = rules paused (DateTime.MaxValue until resumed by hand); a past value starts the hourly cap window.
    public DateTime? RulesPausedUntilUtc { get; set; }
    // Null: the default from Ai:OffByDefaultDomains (D19).
    public bool? AiEnabled { get; set; }
}

public sealed class GoogleToken
{
    public required string Key { get; init; }
    public required string ProtectedJson { get; set; }
}

public sealed class GmailLabel
{
    public required string AccountId { get; init; }
    public required string Name { get; init; }
    public required string GmailLabelId { get; set; }
}

public sealed class ActionLog
{
    public long Id { get; init; }
    public required string AccountId { get; init; }
    public required string GmailIdsJson { get; init; }
    public required string InverseJson { get; init; }
    public required string Reason { get; init; }
    public DateTime ExecutedAtUtc { get; init; }
    public DateTime? UndoneAtUtc { get; set; }
    public int? RuleId { get; init; }
    public string? LabelPath { get; init; }
    // Gmail id -> the category the message had before, for undo; messages that had none are left out.
    public string? BeforeJson { get; init; }
    // Written before the Gmail call and cleared when Gmail answers; after a timeout the next sync round decides.
    public bool Unconfirmed { get; set; }
}

public enum MessageState { New, Ruled, NoMatch, Skipped, AiQueued }

public sealed class Message
{
    public long Id { get; init; }
    public required string AccountId { get; init; }
    public required string GmailId { get; init; }
    public string? ThreadId { get; init; }
    public string? FromAddress { get; init; }
    public string? FromDomain { get; init; }
    public string? Subject { get; init; }
    public string? ListId { get; init; }
    public bool HasUnsubscribe { get; init; }
    public DateTime? InternalDateUtc { get; init; }
    public required string LabelIdsJson { get; set; }
    public bool IsInbound { get; init; }
    public bool IsDeleted { get; set; }
    public MessageState State { get; set; }
    public bool DmarcPass { get; init; }
    // Null: not fetched yet (mail stored before Phase 3); empty: Gmail has none.
    public string? Snippet { get; set; }
}

public enum ClassificationSource { Rule, User, Ai }

public sealed class Classification
{
    public long MessageId { get; init; }
    public string? Category { get; set; }
    public string? LabelPath { get; set; }
    public ClassificationSource Source { get; set; }
    public int? RuleId { get; set; }
    public bool NoAi { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    // The user moved the message to another Hub label; the old one is still to be removed from Gmail.
    public bool CleanupPending { get; set; }
    public double? Confidence { get; set; }
    public string? Action { get; set; }
}

public enum Combinator { And, Or }

public sealed class Rule
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public int Priority { get; set; }
    public bool Enabled { get; set; }
    public string AccountIdsJson { get; set; } = "[]";
    public Combinator Combinator { get; set; }
    public string? FromPattern { get; set; }
    public string? DomainPattern { get; set; }
    public string? SubjectContains { get; set; }
    public string? SubjectRegex { get; set; }
    public string? ListIdPattern { get; set; }
    public bool? HasUnsubscribe { get; set; }
    public required string Category { get; set; }
    public bool MarkRead { get; set; }
    public bool MarkImportant { get; set; }
    public bool NoAi { get; set; }
    public bool IsTemplate { get; init; }
}

public enum ServiceSource { Seed, User }

public sealed class ServiceDomain
{
    public required string Domain { get; init; }
    public required string Name { get; set; }
    public bool IsBank { get; set; }
    public ServiceSource Source { get; init; }
}

public sealed class Preview
{
    public Guid Id { get; init; }
    public int RuleId { get; init; }
    public required string MessageIdsJson { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
}

public sealed class AppFlag
{
    public required string Key { get; init; }
}

public enum ResortState { Queued, Running, Done, Cancelled, Failed }

public sealed class ResortJob
{
    public int Id { get; init; }
    public required string AccountId { get; init; }
    // Null: the whole mailbox up to ToUtc.
    public DateTime? FromUtc { get; init; }
    public DateTime ToUtc { get; init; }
    public ResortState State { get; set; }
    // Where the scan resumes after a restart; null once every page is read.
    public string? PageToken { get; set; }
    public int Scanned { get; set; }
    public int Imported { get; set; }
    // The first matching rule per message when the scan ended, in rule order: [{RuleId, MessageIds}].
    public string? MatchesJson { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? FinishedAtUtc { get; set; }
    public DateTime? AppliedAtUtc { get; set; }
}

public enum AiPriority { New, Backfill }

// Ready: sure enough, waiting for the account's sync round to label it. NeedsReview: waiting for the user.
public enum AiJobState { Queued, Running, Ready, NeedsReview, Done, Failed, Skipped }

public sealed class AiJob
{
    public long Id { get; init; }
    public long MessageId { get; init; }
    public AiPriority Priority { get; init; }
    public AiJobState State { get; set; }
    public int Attempts { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public DateTime EnqueuedAtUtc { get; init; }
    public string? Category { get; set; }
    public double? Confidence { get; set; }
    public string? Action { get; set; }
    public string? Reason { get; set; }
    public string? Model { get; set; }
    public string? Error { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    // D14: set when the user decides on the review screen; null category = skipped without a label.
    public string? ReviewedCategory { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
}

public enum AiRunOutcome { Ok, BatchError, Timeout, NotLoggedIn, LimitHit, GatePassed, GateFailed }

// One row per claude call: the daily cap counts these.
public sealed class AiRun
{
    public long Id { get; init; }
    public DateTime StartedAtUtc { get; init; }
    public long DurationMs { get; init; }
    public int Items { get; init; }
    public AiRunOutcome Outcome { get; init; }
    public string? CliVersion { get; init; }
    public string? Model { get; init; }
}

public sealed class AiState
{
    public const int SingleId = 1;
    public int Id { get; init; }
    public bool Enabled { get; set; }
    // D14: every result waits for the user until the measured accuracy is good enough.
    public bool ReviewAll { get; set; }
    public DateTime? PausedUntilUtc { get; set; }
    public string? PauseReason { get; set; }
    public string? GatePassedVersion { get; set; }
    // Names of the AIs in use, first choice first, comma separated; null = Claude alone.
    public string? Priority { get; set; }
}
