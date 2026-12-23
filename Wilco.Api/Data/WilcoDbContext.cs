using Entities.Models;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>
///     PostgreSQL database of the application. snake_case names (EFCore.NamingConventions); access point names compared without
///     regard to case (non-deterministic ICU collation "ci"). The schema only evolves through migrations
///     (<c>dotnet ef migrations add</c>), applied at startup.
/// </summary>
public sealed partial class WilcoDbContext(DbContextOptions<WilcoDbContext> options) : DbContext(options)
{
    /// <summary>Collation insensitive to case and secondary accents ("Paris" = "paris").</summary>
    internal const string CaseInsensitive = "ci";

    internal DbSet<EndpointRow> Endpoints => Set<EndpointRow>();
    /// <summary>Owner of the table in the schema (migrations); the application reads and writes the audit through <see cref="AuditDbContext" />.</summary>
    internal DbSet<AuditEntryRow> AuditLog => Set<AuditEntryRow>();
    internal DbSet<EvacuationRow> Evacuations => Set<EvacuationRow>();
    internal DbSet<UserRow> Users => Set<UserRow>();
    internal DbSet<GroupRow> Groups => Set<GroupRow>();
    internal DbSet<GroupMemberRow> GroupMembers => Set<GroupMemberRow>();
    internal DbSet<RoleAssignmentRow> RoleAssignments => Set<RoleAssignmentRow>();
    internal DbSet<LaboSettingsRow> LaboSettings => Set<LaboSettingsRow>();
    internal DbSet<LaboTemplateRow> LaboTemplates => Set<LaboTemplateRow>();
    internal DbSet<LaboModelRow> LaboModels => Set<LaboModelRow>();
    internal DbSet<LaboQuotaRow> LaboQuotas => Set<LaboQuotaRow>();
    internal DbSet<LaboEnvironmentRow> LaboEnvironments => Set<LaboEnvironmentRow>();
    internal DbSet<LaboVmRow> LaboVms => Set<LaboVmRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasCollation(CaseInsensitive, locale: "und-u-ks-level2", provider: "icu", deterministic: false);

        modelBuilder.Entity<EndpointRow>(e =>
        {
            e.ToTable("endpoints");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.Name).HasMaxLength(100).UseCollation(CaseInsensitive);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.ApiUrl).HasMaxLength(500);
            e.Property(x => x.TokenId).HasMaxLength(200);
            e.Property(x => x.TlsFingerprint).HasMaxLength(200);
            e.Property(x => x.Color).HasMaxLength(7);
            // Existing rows: no fallback URL, no CA (TLS policy unchanged: fingerprint, verification or nothing).
            e.Property(x => x.FallbackUrls).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.TlsCaCertificate).HasMaxLength(Entities.Services.CaCertificatePem.MaxLength);
            e.Property(x => x.Protection).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            // Default backup: null on existing rows (no default).
            e.Property(x => x.BackupStorage).HasMaxLength(64);
            e.Property(x => x.BackupMode).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.BackupCompression).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => new { x.Kind, x.Name }).IsUnique();
            // Number of the datacenter (or PBS server), given on addition, never reused: unique within its kind.
            e.HasIndex(x => new { x.Kind, x.Number }).IsUnique();
        });

        modelBuilder.Entity<EvacuationRow>(e =>
        {
            e.ToTable("evacuations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.HasIndex(x => new { x.DatacenterId, x.SourceNode }).HasFilter("returned_at IS NULL");
        });

        modelBuilder.Entity<UserRow>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(40);
            e.Property(x => x.Login).HasMaxLength(50).UseCollation(CaseInsensitive);
            e.Property(x => x.DisplayName).HasMaxLength(100);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.PasswordHash).HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.HasIndex(x => x.Login).IsUnique();
        });

        modelBuilder.Entity<GroupRow>(e =>
        {
            e.ToTable("groups");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(40);
            e.Property(x => x.Name).HasMaxLength(60).UseCollation(CaseInsensitive);
            e.Property(x => x.Description).HasMaxLength(500);
            // Key of the linked group: Entra ID object identifier, "ldap:<dn>", "oidc:<fournisseur>:<nom>".
            e.Property(x => x.EntraGroupId).HasMaxLength(400);
            e.Property(x => x.Source).HasMaxLength(40);
            e.HasIndex(x => x.Name).IsUnique();
            e.HasIndex(x => x.EntraGroupId).IsUnique().HasFilter("entra_group_id IS NOT NULL");
        });

        modelBuilder.Entity<GroupMemberRow>(e =>
        {
            e.ToTable("group_members");
            e.HasKey(x => new { x.GroupId, x.UserId });
            e.HasOne<GroupRow>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UserRow>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.UserId);
        });

        modelBuilder.Entity<RoleAssignmentRow>(e =>
        {
            e.ToTable("role_assignments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.PrincipalType).HasConversion<string>().HasMaxLength(8);
            e.Property(x => x.PrincipalId).HasMaxLength(100);
            e.Property(x => x.Profile).HasMaxLength(40);
            e.Property(x => x.ScopeType).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.ScopeId).HasMaxLength(100);
            e.Property(x => x.ScopeLabel).HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.HasIndex(x => new { x.PrincipalType, x.PrincipalId });
            // An identical right only once (double click); "all" (empty scope) counts as a value.
            e.HasIndex(x => new { x.PrincipalType, x.PrincipalId, x.Profile, x.ScopeType, x.ScopeId }).IsUnique().AreNullsDistinct(false);
        });

        modelBuilder.Entity<LaboSettingsRow>(e =>
        {
            e.ToTable("labo_settings");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.DatacenterId).HasMaxLength(64);
            e.Property(x => x.Pool).HasMaxLength(40);
            e.Property(x => x.Storage).HasMaxLength(100);
            e.Property(x => x.Bridge).HasMaxLength(20);
            e.Property(x => x.AdminUser).HasMaxLength(40);
            e.Property(x => x.GuacamoleGroup).HasMaxLength(64);
        });

        modelBuilder.Entity<LaboTemplateRow>(e =>
        {
            e.ToTable("labo_templates");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.AddedBy).HasMaxLength(200);
            e.HasIndex(x => x.VmId).IsUnique();
        });

        modelBuilder.Entity<LaboModelRow>(e =>
        {
            e.ToTable("labo_models");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.Name).HasMaxLength(80).UseCollation(CaseInsensitive);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.VmsJson).HasColumnType("jsonb");
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<LaboQuotaRow>(e =>
        {
            e.ToTable("labo_quotas");
            e.HasKey(x => x.Profile);
            e.Property(x => x.Profile).HasMaxLength(40);
        });

        modelBuilder.Entity<LaboEnvironmentRow>(e =>
        {
            e.ToTable("labo_environments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(40);
            e.Property(x => x.Name).HasMaxLength(40);
            e.Property(x => x.OwnerId).HasMaxLength(100);
            e.Property(x => x.OwnerName).HasMaxLength(200);
            e.Property(x => x.ModelName).HasMaxLength(80);
            e.Property(x => x.DatacenterId).HasMaxLength(64);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.Property(x => x.JobId).HasMaxLength(40);
            e.Property(x => x.OwnerEmail).HasMaxLength(200);
            e.Property(x => x.Notice).HasMaxLength(1000);
            e.Property(x => x.AppVersion).HasMaxLength(40);
            e.Property(x => x.Note).HasMaxLength(LaboValidator.NoteMaxLength);
            e.HasIndex(x => new { x.OwnerId, x.Name }).IsUnique();
            // One VLAN per environment: two simultaneous creations never receive the same one (the second one takes another).
            e.HasIndex(x => x.VlanTag).IsUnique().HasFilter("vlan_tag IS NOT NULL");
        });

        modelBuilder.Entity<LaboVmRow>(e =>
        {
            e.ToTable("labo_vms");
            e.HasKey(x => new { x.EnvironmentId, x.VmId });
            e.Property(x => x.Name).HasMaxLength(63);
            e.Property(x => x.Role).HasMaxLength(60);
            e.Property(x => x.PasswordEncrypted).HasMaxLength(500);
            e.Property(x => x.SshUser).HasMaxLength(32);
            e.Property(x => x.GuacamoleConnectionId).HasMaxLength(64);
            e.Property(x => x.GuacamoleHost).HasMaxLength(64);
            e.Property(x => x.GuacamoleUser).HasMaxLength(200);
            e.HasOne<LaboEnvironmentRow>().WithMany().HasForeignKey(x => x.EnvironmentId).OnDelete(DeleteBehavior.Cascade);
        });

        // Tables added per feature: one IEntityTypeConfiguration<T> configuration per table, in the partial file
        // WilcoDbContext.<Fonctionnalité>.cs (DbSet, row and configuration together).
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WilcoDbContext).Assembly);
    }
}

/// <summary>Proxmox VE datacenter or PBS server; <see cref="TokenSecret" /> encrypted (AES-256-GCM) by the repository.</summary>
internal sealed class EndpointRow
{
    public required string Id { get; set; }
    public EndpointKind Kind { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public required string ApiUrl { get; set; }
    public required string TokenId { get; set; }
    public required string TokenSecret { get; set; }
    public bool VerifyTls { get; set; } = true;
    public string? TlsFingerprint { get; set; }
    public DatacenterProtection Protection { get; set; } = DatacenterProtection.Production;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string CreatedBy { get; set; } = "";

    /// <summary>Fallback URLs, in the order they are tried (PostgreSQL array, empty by default).</summary>
    public List<string> FallbackUrls { get; set; } = [];

    /// <summary>Pinned CA (PEM), public: stored in clear text.</summary>
    public string? TlsCaCertificate { get; set; }

    /// <summary>Default backup (PVE datacenter): storage, mode, compression; null = no default (existing rows).</summary>
    public string? BackupStorage { get; set; }

    public BackupMode? BackupMode { get; set; }
    public BackupCompression? BackupCompression { get; set; }

    /// <summary>Own RAM thresholds (Health and placements, %); null: those of Settings.</summary>
    public int? RamWarningPercent { get; set; }

    public int? RamCriticalPercent { get; set; }

    /// <summary>Number given on addition (1, 2, 3… within its kind), never reused: it is part of the operation numbers.</summary>
    public int Number { get; set; }

    /// <summary>Colour chosen with a click ("#7C5CFA"); null: that of its number.</summary>
    public string? Color { get; set; }
}

/// <summary>Audit log entry (append-only; only the outcome of a task is carried over afterwards).</summary>
internal sealed class AuditEntryRow
{
    public long Id { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public required string UserId { get; set; }
    public required string UserEmail { get; set; }
    public required string Action { get; set; }
    public required string EntityType { get; set; }
    public required string EntityId { get; set; }
    public string? EntityName { get; set; }
    public string? DatacenterId { get; set; }
    public string? DatacenterName { get; set; }
    public string? Details { get; set; }

    /// <summary>Detail in neutral form (JSON: Messages key and values), read in each person's language; null: older row, <see cref="Details" /> as is.</summary>
    public string? DetailParts { get; set; }

    public bool Success { get; set; }
    public long DurationMs { get; set; }
    public string? IpAddress { get; set; }
    public string? CorrelationId { get; set; }
    public string? Upid { get; set; }
    public string? TaskStatus { get; set; }

    /// <summary>Operation number ("11131.26A-42"), null for an entry from before the numbering.</summary>
    public string? OperationNumber { get; set; }

    /// <summary>Short form of the number ("26A-42"), column computed by the database (indexed search).</summary>
    public string? OperationShort { get; set; }

    /// <summary>Origin of the action: ui, token, mcp or system; null: older row.</summary>
    public string? Origin { get; set; }

    /// <summary>Hash of the previous chained row (<see cref="AuditChain.Genesis" /> for the first one); null: row from before the chain.</summary>
    public byte[]? PreviousHash { get; set; }

    /// <summary>SHA-256(<see cref="PreviousHash" /> ‖ canonical row); null: row from before the chain.</summary>
    public byte[]? Hash { get; set; }
}

/// <summary>Local account (PBKDF2 password, like the admin account of the configuration).</summary>
internal sealed class UserRow
{
    public required string Id { get; set; }
    public required string Login { get; set; }
    public required string DisplayName { get; set; }
    public string? Email { get; set; }
    public string? PasswordHash { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset? LastLoginAt { get; set; }

    /// <summary>
    ///     Temporary password (creation, reset): no right as long as the person has not changed it. False for the accounts
    ///     from before this column (default value of the migration), which stay in service.
    /// </summary>
    public bool MustChangePassword { get; set; }

    /// <summary>Last password change by the person themselves.</summary>
    public DateTimeOffset? PasswordChangedAt { get; set; }

    /// <summary>Mail address verified with a code (My account); reset to null when the address changes.</summary>
    public DateTimeOffset? EmailVerifiedAt { get; set; }

    /// <summary>Break-glass account (Settings › Security): Infra admin on all, never Blocked, absent from the Permissions page.</summary>
    public bool BreakGlass { get; set; }
}

internal sealed class GroupRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    /// <summary>Linked group of a provider or of the directory: its key (object identifier for Entra ID, see <c>SignInRules.GroupKey</c>).</summary>
    public string? EntraGroupId { get; set; }

    /// <summary>Where the linked group comes from: an OpenID provider (identifier), "ldap", or null (old Entra ID group).</summary>
    public string? Source { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class GroupMemberRow
{
    public required string GroupId { get; set; }
    public required string UserId { get; set; }
}

/// <summary>Profile given to a person (local account or Entra identity) or to a group, over a scope.</summary>
internal sealed class RoleAssignmentRow
{
    public long Id { get; set; }
    public PrincipalType PrincipalType { get; set; }
    public required string PrincipalId { get; set; }
    public required string Profile { get; set; }
    public ScopeType ScopeType { get; set; }
    public string? ScopeId { get; set; }
    public string? ScopeLabel { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>Lab settings: a single row (Id = 1).</summary>
internal sealed class LaboSettingsRow
{
    public int Id { get; set; } = 1;
    public string? DatacenterId { get; set; }
    public string Pool { get; set; } = "labo";
    public string? Storage { get; set; }
    public string? Bridge { get; set; }
    public int? VlanTag { get; set; }
    public bool LinkedClone { get; set; } = true;
    public int ShutdownHour { get; set; } = 20;
    public int NightlyResetHour { get; set; } = 2;
    public int ReminderDays { get; set; } = 3;
    public int GraceDays { get; set; } = 7;
    public string AdminUser { get; set; } = "Administrateur";

    // Lab: capacity safeguards, lifetime and extensions, snapshots with RAM, Teams reminders, VLAN per environment.
    public int ClusterRamMaxPercent { get; set; } = 85;
    public int NodeRamMaxPercent { get; set; } = 90;
    public int LaboRamMaxGb { get; set; }
    public int LifetimeDays { get; set; } = 30;
    public int ExtensionDays { get; set; } = 30;
    public int MaxExtensions { get; set; } = 2;
    public bool SnapshotWithRam { get; set; } = true;
    public bool ReminderTeams { get; set; }
    public bool VlanPerEnvironment { get; set; }
    public int? VlanRangeStart { get; set; }
    public int? VlanRangeEnd { get; set; }

    // RDP in the browser: option and Guacamole connection group of the lab.
    public bool GuacamoleEnabled { get; set; }
    public string? GuacamoleGroup { get; set; }
}

internal sealed class LaboTemplateRow
{
    public long Id { get; set; }
    public int VmId { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public string AddedBy { get; set; } = "";
}

internal sealed class LaboModelRow
{
    public long Id { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";

    /// <summary>VMs of the template (template and role), in JSON.</summary>
    public string VmsJson { get; set; } = "[]";

    /// <summary>Allowed profiles (empty: all those that have the lab).</summary>
    public List<string> Profiles { get; set; } = [];
}

internal sealed class LaboQuotaRow
{
    public required string Profile { get; set; }
    public int MaxEnvironments { get; set; }
    public long MaxMemoryMb { get; set; }
    public int MaxDays { get; set; }
}

internal sealed class LaboEnvironmentRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string OwnerId { get; set; }
    public string OwnerName { get; set; } = "";
    public required string DatacenterId { get; set; }
    public long? ModelId { get; set; }
    public string ModelName { get; set; } = "";
    public LaboState State { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public bool AutoShutdown { get; set; } = true;
    public bool NightlyReset { get; set; }
    public DateTimeOffset? CleanAt { get; set; }
    public long MemoryMb { get; set; }
    public string? LastError { get; set; }
    public string? JobId { get; set; }
    public DateTimeOffset? LastAutoShutdownAt { get; set; }
    public DateTimeOffset? LastNightlyResetAt { get; set; }

    /// <summary>Extensions done (self-service and granted by the administrators).</summary>
    public int Extensions { get; set; }

    /// <summary>VLAN specific to the environment ("one VLAN per environment" option), otherwise null.</summary>
    public int? VlanTag { get; set; }

    /// <summary>E-mail of the owner, kept at creation (local account or identity), for the reminders.</summary>
    public string? OwnerEmail { get; set; }

    /// <summary>Reminders sent (once each; reset by an extension).</summary>
    public DateTimeOffset? ReminderSentAt { get; set; }

    public DateTimeOffset? ExpiredNoticeAt { get; set; }
    public DateTimeOffset? DeletionNoticeAt { get; set; }

    /// <summary>Warning of the last operation (clean state taken without the RAM…), displayed without blocking the environment.</summary>
    public string? Notice { get; set; }

    /// <summary>Version of the application chosen at creation ("2.3.0"), for its channel badge; null if none.</summary>
    public string? AppVersion { get; set; }

    /// <summary>Optional note (why, ticket), entered at creation or on the page; null if none.</summary>
    public string? Note { get; set; }
}

internal sealed class LaboVmRow
{
    public required string EnvironmentId { get; set; }
    public int VmId { get; set; }
    public required string Name { get; set; }
    public string Role { get; set; } = "";
    public int TemplateVmId { get; set; }
    public int Index { get; set; }

    /// <summary>Administrator password set by cloudbase-init, encrypted (AES-256-GCM).</summary>
    public string? PasswordEncrypted { get; set; }

    /// <summary>SSH account of a Linux VM (keys placed by cloud-init); null for Windows.</summary>
    public string? SshUser { get; set; }

    /// <summary>
    ///     Guacamole connection created for this VM (RDP in the browser): identifier, written address and Guacamole account that has
    ///     read access to it. Only these connections are updated or deleted by the application.
    /// </summary>
    public string? GuacamoleConnectionId { get; set; }

    public string? GuacamoleHost { get; set; }
    public string? GuacamoleUser { get; set; }
}

/// <summary>VM moved by the "Drain a node" tool, to bring back afterwards.</summary>
internal sealed class EvacuationRow
{
    public long Id { get; set; }
    public required string DatacenterId { get; set; }
    public required string SourceNode { get; set; }
    public int VmId { get; set; }
    public required string TargetNode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset? ReturnedAt { get; set; }

    /// <summary>Name of the VM at evacuation (null: note from an older version): the VM with the number on return must be the same.</summary>
    public string? VmName { get; set; }

    /// <summary>Creation of the VM ("meta: ctime") at evacuation; null: container, old VM or note from an older version.</summary>
    public DateTimeOffset? VmCreatedAt { get; set; }
}
