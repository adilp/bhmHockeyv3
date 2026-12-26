using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using BHMHockey.Api.Models.Entities;

namespace BHMHockey.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    // Tables
    public DbSet<User> Users { get; set; }
    public DbSet<Organization> Organizations { get; set; }
    public DbSet<OrganizationSubscription> OrganizationSubscriptions { get; set; }
    public DbSet<OrganizationAdmin> OrganizationAdmins { get; set; }
    public DbSet<OrganizationAutoRosterMember> OrganizationAutoRosterMembers { get; set; }
    public DbSet<OrganizationWaiver> OrganizationWaivers { get; set; }
    public DbSet<OrganizationJoinRequest> OrganizationJoinRequests { get; set; }
    public DbSet<WaiverAcceptance> WaiverAcceptances { get; set; }
    public DbSet<PasswordResetToken> PasswordResetTokens { get; set; }
    public DbSet<EmailVerificationToken> EmailVerificationTokens { get; set; }
    public DbSet<RevokedToken> RevokedTokens { get; set; }
    public DbSet<DevicePushToken> DevicePushTokens { get; set; }
    public DbSet<Event> Events { get; set; }
    public DbSet<EventRegistration> EventRegistrations { get; set; }
    public DbSet<Notification> Notifications { get; set; }
    public DbSet<BadgeType> BadgeTypes { get; set; }
    public DbSet<UserBadge> UserBadges { get; set; }
    public DbSet<Tournament> Tournaments { get; set; }
    public DbSet<TournamentAdmin> TournamentAdmins { get; set; }
    public DbSet<TournamentAuditLog> TournamentAuditLogs { get; set; }
    public DbSet<TournamentTeam> TournamentTeams { get; set; }
    public DbSet<TournamentTeamMember> TournamentTeamMembers { get; set; }
    public DbSet<TournamentMatch> TournamentMatches { get; set; }
    public DbSet<TournamentRegistration> TournamentRegistrations { get; set; }
    public DbSet<TournamentAnnouncement> TournamentAnnouncements { get; set; }
    public DbSet<GameResult> GameResults { get; set; }
    public DbSet<GamePlayerLine> GamePlayerLines { get; set; }
    public DbSet<GameGoal> GameGoals { get; set; }
    public DbSet<LeagueSeason> LeagueSeasons { get; set; }
    public DbSet<LeagueTeam> LeagueTeams { get; set; }
    public DbSet<LeagueTeamMember> LeagueTeamMembers { get; set; }
    public DbSet<LeagueSubRequest> LeagueSubRequests { get; set; }
    public DbSet<UserGameReminder> UserGameReminders { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Check if using InMemory database (for tests) vs PostgreSQL (production)
        var isInMemory = Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory";

        // User configuration
        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Email).IsUnique();
            entity.Property(e => e.Email).IsRequired().HasMaxLength(255);
            entity.Property(e => e.FirstName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.LastName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Role).HasMaxLength(50).HasDefaultValue("Player");
            entity.Property(e => e.TokenVersion).HasDefaultValue(0);
            // A database default, so rows written by an older build still insert
            entity.Property(e => e.MustChangePassword).HasDefaultValue(false);

            // Store Positions as JSONB for multi-position support
            if (isInMemory)
            {
                // InMemory needs a value converter to handle Dictionary
                var dictionaryConverter = new ValueConverter<Dictionary<string, string>?, string?>(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => v == null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(v, (JsonSerializerOptions?)null)
                );
                var dictionaryComparer = new ValueComparer<Dictionary<string, string>?>(
                    (c1, c2) => c1 != null && c2 != null ? c1.SequenceEqual(c2) : c1 == c2,
                    c => c == null ? 0 : c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
                    c => c == null ? null : new Dictionary<string, string>(c)
                );
                entity.Property(e => e.Positions)
                    .HasConversion(dictionaryConverter)
                    .Metadata.SetValueComparer(dictionaryComparer);
            }
            else
            {
                // PostgreSQL with EnableDynamicJson() handles Dictionary -> jsonb natively
                entity.Property(e => e.Positions).HasColumnType("jsonb");
            }
        });

        // Organization configuration
        modelBuilder.Entity<Organization>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
            entity.HasIndex(e => e.Name).IsUnique();  // Prevent duplicate org names
            entity.HasOne(e => e.Creator)
                .WithMany()
                .HasForeignKey(e => e.CreatorId)
                .OnDelete(DeleteBehavior.Restrict);

            // Store SkillLevels as JSONB array for multi-skill level support
            if (isInMemory)
            {
                var listConverter = new ValueConverter<List<string>?, string?>(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => v == null ? null : JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null)
                );
                var listComparer = new ValueComparer<List<string>?>(
                    (c1, c2) => c1 != null && c2 != null ? c1.SequenceEqual(c2) : c1 == c2,
                    c => c == null ? 0 : c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
                    c => c == null ? null : new List<string>(c)
                );
                entity.Property(e => e.SkillLevels)
                    .HasConversion(listConverter)
                    .Metadata.SetValueComparer(listComparer);
            }
            else
            {
                entity.Property(e => e.SkillLevels).HasColumnType("jsonb");
            }
        });

        // OrganizationSubscription configuration
        modelBuilder.Entity<OrganizationSubscription>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.OrganizationId, e.UserId }).IsUnique();
            entity.HasOne(e => e.Organization)
                .WithMany(o => o.Subscriptions)
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // OrganizationAdmin configuration
        modelBuilder.Entity<OrganizationAdmin>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.OrganizationId, e.UserId }).IsUnique();
            entity.HasOne(e => e.Organization)
                .WithMany(o => o.Admins)
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.AddedByUser)
                .WithMany()
                .HasForeignKey(e => e.AddedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // OrganizationAutoRosterMember configuration
        modelBuilder.Entity<OrganizationAutoRosterMember>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.OrganizationId, e.UserId }).IsUnique();
            entity.Property(e => e.Position).IsRequired().HasMaxLength(50);
            entity.HasOne(e => e.Organization)
                .WithMany()
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.AddedByUser)
                .WithMany()
                .HasForeignKey(e => e.AddedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // OrganizationJoinRequest configuration - one reusable row per (org, user)
        modelBuilder.Entity<EmailVerificationToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.TokenHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.CodeHash).IsRequired().HasMaxLength(64);
            entity.HasIndex(e => e.TokenHash).IsUnique();
            entity.HasIndex(e => new { e.UserId, e.CreatedAt });
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PasswordResetToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.TokenHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.CodeHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.RestoresAccount).HasDefaultValue(false);

            // Link tokens are looked up by hash
            entity.HasIndex(e => e.TokenHash).IsUnique();

            // Rate limiting and "the latest outstanding code" both read a user's recent rows
            entity.HasIndex(e => new { e.UserId, e.CreatedAt });

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // RevokedToken configuration - one row per logged-out token
        modelBuilder.Entity<RevokedToken>(entity =>
        {
            entity.HasKey(e => e.Jti);
            entity.Property(e => e.Jti).HasMaxLength(64);

            // The per-request session check reads one user's revoked tokens
            entity.HasIndex(e => e.UserId);

            // The purge of rows whose token has expired anyway
            entity.HasIndex(e => e.ExpiresAt);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DevicePushToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Token).IsRequired().HasMaxLength(255);
            entity.Property(e => e.SessionId).HasMaxLength(64);

            // A token names one device, and a device has one signed-in account
            entity.HasIndex(e => e.Token).IsUnique();
            entity.HasIndex(e => e.UserId);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OrganizationJoinRequest>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(50);

            // One request row per user per org; its Status moves through the flow
            entity.HasIndex(e => new { e.OrganizationId, e.UserId }).IsUnique();

            entity.HasOne(e => e.Organization)
                .WithMany()
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // SetNull so deleting the deciding admin cannot destroy the record
            entity.HasOne(e => e.DecidedByUser)
                .WithMany()
                .HasForeignKey(e => e.DecidedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // OrganizationWaiver configuration - immutable version rows (legal audit trail)
        modelBuilder.Entity<OrganizationWaiver>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Text).IsRequired();

            // One row per (org, version); latest version is the current waiver
            entity.HasIndex(e => new { e.OrganizationId, e.Version }).IsUnique();

            entity.HasOne(e => e.Organization)
                .WithMany()
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.CreatedByUser)
                .WithMany()
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // WaiverAcceptance configuration - user accepted a specific waiver version
        modelBuilder.Entity<WaiverAcceptance>(entity =>
        {
            entity.HasKey(e => e.Id);

            // Signature fields (nullable - rows predating signatures keep nulls)
            entity.Property(e => e.ParticipantName).HasMaxLength(200);
            entity.Property(e => e.MinorParticipantName).HasMaxLength(200);
            entity.Property(e => e.GuardianName).HasMaxLength(200);
            entity.Property(e => e.GuardianSignature).HasMaxLength(200);

            // A user accepts each waiver version at most once
            entity.HasIndex(e => new { e.UserId, e.WaiverId }).IsUnique();

            // Index for "who accepted this version" queries (roster/member flags)
            entity.HasIndex(e => e.WaiverId);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Waiver)
                .WithMany()
                .HasForeignKey(e => e.WaiverId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Event configuration
        modelBuilder.Entity<Event>(entity =>
        {
            entity.HasKey(e => e.Id);
            // Name is optional - entity property is string?
            entity.Property(e => e.Status).HasMaxLength(50).HasDefaultValue("Published");
            entity.HasOne(e => e.Organization)
                .WithMany(o => o.Events)
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Creator)
                .WithMany()
                .HasForeignKey(e => e.CreatorId)
                .OnDelete(DeleteBehavior.Restrict);

            // Store SkillLevels as JSONB array for multi-skill level support
            if (isInMemory)
            {
                var listConverter = new ValueConverter<List<string>?, string?>(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => v == null ? null : JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null)
                );
                var listComparer = new ValueComparer<List<string>?>(
                    (c1, c2) => c1 != null && c2 != null ? c1.SequenceEqual(c2) : c1 == c2,
                    c => c == null ? 0 : c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
                    c => c == null ? null : new List<string>(c)
                );
                entity.Property(e => e.SkillLevels)
                    .HasConversion(listConverter)
                    .Metadata.SetValueComparer(listComparer);

                // SlotPositionLabels - Dictionary<int, string> for slot position labels
                var slotLabelsConverter = new ValueConverter<Dictionary<int, string>?, string?>(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => v == null ? null : JsonSerializer.Deserialize<Dictionary<int, string>>(v, (JsonSerializerOptions?)null)
                );
                var slotLabelsComparer = new ValueComparer<Dictionary<int, string>?>(
                    (c1, c2) => c1 != null && c2 != null ? c1.SequenceEqual(c2) : c1 == c2,
                    c => c == null ? 0 : c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
                    c => c == null ? null : new Dictionary<int, string>(c)
                );
                entity.Property(e => e.SlotPositionLabels)
                    .HasConversion(slotLabelsConverter)
                    .Metadata.SetValueComparer(slotLabelsComparer);
            }
            else
            {
                entity.Property(e => e.SkillLevels).HasColumnType("jsonb");
                entity.Property(e => e.SlotPositionLabels).HasColumnType("jsonb");
            }
        });

        // EventRegistration configuration
        modelBuilder.Entity<EventRegistration>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.EventId, e.UserId }).IsUnique();
            entity.Property(e => e.Status).HasMaxLength(50).HasDefaultValue("Registered");
            entity.HasOne(e => e.Event)
                .WithMany(ev => ev.Registrations)
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Notification configuration
        modelBuilder.Entity<Notification>(entity =>
        {
            entity.HasKey(e => e.Id);

            // Index for fetching user's notifications ordered by date
            entity.HasIndex(e => new { e.UserId, e.CreatedAt });

            // Index for unread count queries
            entity.HasIndex(e => new { e.UserId, e.ReadAt });

            // Index for cleanup job (delete old notifications)
            entity.HasIndex(e => e.CreatedAt);

            entity.Property(e => e.Type).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Body).HasMaxLength(1000);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Organization)
                .WithMany()
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Event)
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // BadgeType configuration
        modelBuilder.Entity<BadgeType>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Code).IsUnique();
            entity.Property(e => e.Code).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Description).IsRequired().HasMaxLength(500);
            entity.Property(e => e.IconName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Category).IsRequired().HasMaxLength(50);
        });

        // UserBadge configuration
        modelBuilder.Entity<UserBadge>(entity =>
        {
            entity.HasKey(e => e.Id);

            // Unique constraint: user can only have each badge type once
            entity.HasIndex(e => new { e.UserId, e.BadgeTypeId }).IsUnique();

            // Index for querying user's badges
            entity.HasIndex(e => e.UserId);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.BadgeType)
                .WithMany()
                .HasForeignKey(e => e.BadgeTypeId)
                .OnDelete(DeleteBehavior.Cascade);

            // Store Context as JSONB
            if (isInMemory)
            {
                var contextConverter = new ValueConverter<Dictionary<string, object>?, string?>(
                    v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => v == null ? null : JsonSerializer.Deserialize<Dictionary<string, object>>(v, (JsonSerializerOptions?)null)
                );
                var contextComparer = new ValueComparer<Dictionary<string, object>?>(
                    (c1, c2) => c1 != null && c2 != null ? c1.Count == c2.Count && !c1.Except(c2).Any() : c1 == c2,
                    c => c == null ? 0 : c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
                    c => c == null ? null : new Dictionary<string, object>(c)
                );
                entity.Property(e => e.Context)
                    .HasConversion(contextConverter)
                    .Metadata.SetValueComparer(contextComparer);
            }
            else
            {
                entity.Property(e => e.Context).HasColumnType("jsonb");
            }
        });

        // Tournament configuration
        modelBuilder.Entity<Tournament>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Format).IsRequired().HasMaxLength(50).HasDefaultValue("SingleElimination");
            entity.Property(e => e.TeamFormation).IsRequired().HasMaxLength(50).HasDefaultValue("OrganizerAssigned");
            entity.Property(e => e.Status).IsRequired().HasMaxLength(50).HasDefaultValue("Draft");

            // Index on status for filtering public tournaments
            entity.HasIndex(e => e.Status);

            // Index on organization for org-scoped queries
            entity.HasIndex(e => e.OrganizationId);

            entity.HasOne(e => e.Organization)
                .WithMany()
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.Creator)
                .WithMany()
                .HasForeignKey(e => e.CreatorId)
                .OnDelete(DeleteBehavior.Restrict);

            // JSONB columns for configuration
            if (isInMemory)
            {
                // InMemory needs no special handling for string columns
                // The JSONB columns are stored as plain strings
            }
            else
            {
                entity.Property(e => e.NotificationSettings).HasColumnType("jsonb");
                entity.Property(e => e.CustomQuestions).HasColumnType("jsonb");
                entity.Property(e => e.EligibilityRequirements).HasColumnType("jsonb");
                entity.Property(e => e.TiebreakerOrder).HasColumnType("jsonb");
            }
        });

        // TournamentAdmin configuration
        modelBuilder.Entity<TournamentAdmin>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Role).IsRequired().HasMaxLength(50).HasDefaultValue("Admin");

            // Unique constraint: user can only have one admin role per tournament
            entity.HasIndex(e => new { e.TournamentId, e.UserId }).IsUnique();

            // Index for querying user's tournament history
            entity.HasIndex(e => e.UserId);

            entity.HasOne(e => e.Tournament)
                .WithMany(t => t.Admins)
                .HasForeignKey(e => e.TournamentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.AddedByUser)
                .WithMany()
                .HasForeignKey(e => e.AddedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // TournamentAuditLog configuration
        modelBuilder.Entity<TournamentAuditLog>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Action).IsRequired().HasMaxLength(50);
            entity.Property(e => e.FromStatus).HasMaxLength(50);
            entity.Property(e => e.ToStatus).HasMaxLength(50);

            // Index for querying audit logs by tournament
            entity.HasIndex(e => e.TournamentId);
            entity.HasIndex(e => e.Timestamp);

            entity.HasOne(e => e.Tournament)
                .WithMany()
                .HasForeignKey(e => e.TournamentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            // JSONB for PostgreSQL, regular string for InMemory
            if (!Database.ProviderName?.Contains("InMemory") ?? false)
            {
                entity.Property(e => e.Details).HasColumnType("jsonb");
            }
        });

        // TournamentTeam configuration
        modelBuilder.Entity<TournamentTeam>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(50).HasDefaultValue("Registered");

            // Index for querying teams by tournament
            entity.HasIndex(e => e.TournamentId);

            // Index for querying teams by status
            entity.HasIndex(e => new { e.TournamentId, e.Status });

            entity.HasOne(e => e.Tournament)
                .WithMany()
                .HasForeignKey(e => e.TournamentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Captain)
                .WithMany()
                .HasForeignKey(e => e.CaptainUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // TournamentMatch configuration
        modelBuilder.Entity<TournamentMatch>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(50).HasDefaultValue("Scheduled");
            entity.Property(e => e.BracketPosition).HasMaxLength(50);
            entity.Property(e => e.Venue).HasMaxLength(255);

            // Index for querying matches by tournament
            entity.HasIndex(e => e.TournamentId);

            // Index for bracket position queries
            entity.HasIndex(e => new { e.TournamentId, e.Round, e.MatchNumber });

            entity.HasOne(e => e.Tournament)
                .WithMany()
                .HasForeignKey(e => e.TournamentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.HomeTeam)
                .WithMany()
                .HasForeignKey(e => e.HomeTeamId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.AwayTeam)
                .WithMany()
                .HasForeignKey(e => e.AwayTeamId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.WinnerTeam)
                .WithMany()
                .HasForeignKey(e => e.WinnerTeamId)
                .OnDelete(DeleteBehavior.SetNull);

            // Self-referencing relationships for bracket navigation
            entity.HasOne(e => e.NextMatch)
                .WithMany()
                .HasForeignKey(e => e.NextMatchId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(e => e.LoserNextMatch)
                .WithMany()
                .HasForeignKey(e => e.LoserNextMatchId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // TournamentRegistration configuration
        modelBuilder.Entity<TournamentRegistration>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(50).HasDefaultValue("Registered");
            entity.Property(e => e.Position).HasMaxLength(50);
            entity.Property(e => e.WaiverStatus).HasMaxLength(50);
            entity.Property(e => e.PaymentStatus).HasMaxLength(50);

            // Unique constraint: user can only have one registration per tournament
            entity.HasIndex(e => new { e.TournamentId, e.UserId }).IsUnique();

            // Index for querying registrations by tournament
            entity.HasIndex(e => e.TournamentId);

            // Index for querying registrations by status
            entity.HasIndex(e => new { e.TournamentId, e.Status });

            // Index for querying user's tournament history
            entity.HasIndex(e => e.UserId);

            entity.HasOne(e => e.Tournament)
                .WithMany()
                .HasForeignKey(e => e.TournamentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.AssignedTeam)
                .WithMany()
                .HasForeignKey(e => e.AssignedTeamId)
                .OnDelete(DeleteBehavior.SetNull);

            // JSONB for PostgreSQL, regular string for InMemory
            if (!Database.ProviderName?.Contains("InMemory") ?? false)
            {
                entity.Property(e => e.CustomResponses).HasColumnType("jsonb");
            }
        });

        // TournamentTeamMember configuration
        modelBuilder.Entity<TournamentTeamMember>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.HasOne(e => e.Team)
                .WithMany()
                .HasForeignKey(e => e.TeamId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // Unique constraint: one user per team
            entity.HasIndex(e => new { e.TeamId, e.UserId }).IsUnique();

            // Index for querying user's tournament history
            entity.HasIndex(e => e.UserId);
        });

        // TournamentAnnouncement configuration
        modelBuilder.Entity<TournamentAnnouncement>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Body).IsRequired();
            entity.Property(e => e.Target).HasMaxLength(50);

            // Index for querying announcements by tournament
            entity.HasIndex(e => e.TournamentId);

            // Index for ordering by CreatedAt
            entity.HasIndex(e => new { e.TournamentId, e.CreatedAt });

            entity.HasOne(e => e.Tournament)
                .WithMany(t => t.Announcements)
                .HasForeignKey(e => e.TournamentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.CreatedByUser)
                .WithMany()
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            // JSONB configuration for TargetTeamIds
            if (!isInMemory)
            {
                entity.Property(e => e.TargetTeamIds).HasColumnType("jsonb");
            }
        });

        ConfigureGameResults(modelBuilder, isInMemory);
        ConfigureLeagues(modelBuilder);

        // A person's own game reminder (one row per user, none = off)
        modelBuilder.Entity<UserGameReminder>(entity =>
        {
            entity.HasKey(e => e.UserId);
            entity.HasOne(e => e.User).WithOne().HasForeignKey<UserGameReminder>(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.Enabled).HasFilter("\"Enabled\" = true");
        });
    }

    /// <summary>
    /// Game results (published by AMP Vision). Three tables that nothing older
    /// references, plus Users.HideGameStats. Additive only.
    /// </summary>
    private static void ConfigureLeagues(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Organization>(entity =>
        {
            // Database defaults so an organization inserted by the previous build (which
            // does not know these columns) gets them, and existing rows need no rewrite.
            // ValueGeneratedNever: this build always writes its own value, so an explicit
            // false is stored as false rather than replaced by the default.
            entity.Property(e => e.Type).IsRequired().HasMaxLength(20)
                .HasDefaultValue(OrganizationTypes.Pickup).ValueGeneratedNever();
            entity.Property(e => e.RollOverTeams).HasDefaultValue(true).ValueGeneratedNever();
            entity.Property(e => e.RollOverRosters).HasDefaultValue(true).ValueGeneratedNever();
            entity.Property(e => e.RollOverCaptains).HasDefaultValue(true).ValueGeneratedNever();
            entity.Property(e => e.EnableRosterPositions).HasDefaultValue(false).ValueGeneratedNever();
        });

        modelBuilder.Entity<LeagueSeason>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.OrganizationId, e.Status });
            // At most one current season per organization
            entity.HasIndex(e => e.OrganizationId).IsUnique()
                .HasFilter("\"Status\" = 'Current'")
                .HasDatabaseName("IX_LeagueSeasons_OneCurrentPerOrganization");
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.HasOne(e => e.Organization).WithMany().HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LeagueTeam>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.SeasonId, e.Name }).IsUnique();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Color).IsRequired().HasMaxLength(7);
            entity.HasOne(e => e.Season).WithMany(s => s.Teams).HasForeignKey(e => e.SeasonId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Captain).WithMany().HasForeignKey(e => e.CaptainUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.AlternateCaptain).WithMany().HasForeignKey(e => e.AlternateCaptainUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Event>(entity =>
        {
            entity.HasIndex(e => e.LeagueSeasonId);
            entity.HasOne(e => e.LeagueSeason).WithMany().HasForeignKey(e => e.LeagueSeasonId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.LeagueTeam1).WithMany().HasForeignKey(e => e.LeagueTeam1Id)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.LeagueTeam2).WithMany().HasForeignKey(e => e.LeagueTeam2Id)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LeagueSubRequest>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.EventId, e.Status });
            // one open request per player per game
            entity.HasIndex(e => new { e.EventId, e.UserId }).IsUnique()
                .HasFilter("\"Status\" = 'Pending'")
                .HasDatabaseName("IX_LeagueSubRequests_OnePendingPerPlayer");
            entity.Property(e => e.Position).IsRequired().HasMaxLength(10);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.HasOne(e => e.Event).WithMany().HasForeignKey(e => e.EventId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Team).WithMany().HasForeignKey(e => e.TeamId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LeagueTeamMember>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.SeasonId, e.UserId }).IsUnique();   // one team per player per season
            entity.HasIndex(e => e.UserId);
            entity.HasOne(e => e.Team).WithMany(t => t.Members).HasForeignKey(e => e.TeamId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<LeagueSeason>().WithMany().HasForeignKey(e => e.SeasonId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureGameResults(ModelBuilder modelBuilder, bool isInMemory)
    {
        modelBuilder.Entity<User>(entity =>
        {
            // A database default, so rows written by an older build (which does not
            // know the column) still insert, and existing rows need no rewrite.
            entity.Property(e => e.HideGameStats).HasDefaultValue(false);
        });

        modelBuilder.Entity<GameResult>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.EventId).IsUnique();                       // one result per game
            entity.HasIndex(e => new { e.OrganizationId, e.Status });         // leaderboard, recent results
            entity.HasIndex(e => new { e.Source, e.SourceGameKey }).IsUnique();

            entity.Property(e => e.Status).IsRequired().HasMaxLength(20);
            entity.Property(e => e.BlackLabel).HasMaxLength(50);
            entity.Property(e => e.WhiteLabel).HasMaxLength(50);
            entity.Property(e => e.FinalScoreSource).IsRequired().HasMaxLength(20);
            entity.Property(e => e.VideoUrl).HasMaxLength(500);
            entity.Property(e => e.Source).IsRequired().HasMaxLength(50);
            entity.Property(e => e.SourceGameKey).IsRequired().HasMaxLength(100);
            entity.Property(e => e.SourceCodeVersion).HasMaxLength(64);
            entity.Property(e => e.PayloadHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.WithdrawnReason).HasMaxLength(500);
            entity.Property(e => e.ShootoutWinner).HasMaxLength(10);
            entity.Property(e => e.ShootoutScorerPlayerKey).HasMaxLength(64);
            entity.Property(e => e.ShootoutScorerSource).HasMaxLength(30);

            entity.HasOne(e => e.Event)
                .WithMany()
                .HasForeignKey(e => e.EventId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Organization)
                .WithMany()
                .HasForeignKey(e => e.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);

            if (!isInMemory)
            {
                entity.Property(e => e.VideoChaptersJson).HasColumnType("jsonb");
                entity.Property(e => e.MeasurementJson).HasColumnType("jsonb");
                entity.Property(e => e.NotesJson).HasColumnType("jsonb");
            }
        });

        modelBuilder.Entity<GamePlayerLine>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.GameResultId, e.SourcePlayerKey }).IsUnique(); // the upsert key
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.AmpPlayerId);

            entity.Property(e => e.SourcePlayerKey).IsRequired().HasMaxLength(64);
            entity.Property(e => e.DisplayName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Team).IsRequired().HasMaxLength(10);
            entity.Property(e => e.Position).IsRequired().HasMaxLength(10);
            entity.Property(e => e.Jersey).HasMaxLength(4);

            entity.HasOne(e => e.GameResult)
                .WithMany(r => r.PlayerLines)
                .HasForeignKey(e => e.GameResultId)
                .OnDelete(DeleteBehavior.Cascade);

            // A deleted account keeps its game lines as name-only (the goal still happened)
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.SetNull);

            if (!isInMemory)
            {
                entity.Property(e => e.EstimatesJson).HasColumnType("jsonb");
            }
        });

        modelBuilder.Entity<GameGoal>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.GameResultId, e.Sequence }).IsUnique();

            entity.Property(e => e.Team).IsRequired().HasMaxLength(10);
            entity.Property(e => e.ScorerSource).HasMaxLength(30);
            entity.Property(e => e.AssistsSource).IsRequired().HasMaxLength(30);

            entity.HasOne(e => e.GameResult)
                .WithMany(r => r.Goals)
                .HasForeignKey(e => e.GameResultId)
                .OnDelete(DeleteBehavior.Cascade);

            // Lines and goals are replaced together in one transaction (goals first).
            // Restrict keeps a goal from silently losing its scorer if a line were
            // ever deleted alone.
            entity.HasOne(e => e.ScorerLine).WithMany().HasForeignKey(e => e.ScorerLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.PrimaryAssistLine).WithMany().HasForeignKey(e => e.PrimaryAssistLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.SecondaryAssistLine).WithMany().HasForeignKey(e => e.SecondaryAssistLineId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
