using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Client register: one page per client, attached to its Proxmox pool and to the connectors of the Clients space.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ClientRow> Clients => Set<ClientRow>();
}

/// <summary>
///     Page of a client. The code (lowercase) is the stable identifier: that of the "A client" scope of the rights
///     (<c>role_assignments.scope_id</c>), never changed; a client is never deleted, only disabled (its history stays).
/// </summary>
internal sealed class ClientRow
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string DatacenterId { get; set; }
    public required string Pool { get; set; }
    public int? SemaphoreProjectId { get; set; }
    public int? SemaphoreEnvironmentId { get; set; }
    public string? SemaphoreEnvironmentName { get; set; }
    public string? GuacamoleGroup { get; set; }
    public string? UptimeFilter { get; set; }
    public string? AppVersion { get; set; }

    /// <summary>Client number (network deployed by OpenTofu from wilco); null: imported, taken over or older client.</summary>
    public int? Cc { get; set; }

    /// <summary>Terrakube workspace of the client's OpenTofu state.</summary>
    public string? Workspace { get; set; }
    public string? Contact { get; set; }

    /// <summary>Maintenance window ("mar,jeu 20:00-23:00"), shown as a reminder before any operation.</summary>
    public string? MaintenanceWindow { get; set; }

    public string? Notes { get; set; }
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }

    /// <summary>Environment destroyed (successful Destroy the environment): the page stays for history, inactive.</summary>
    public DateTimeOffset? DestroyedAt { get; set; }

    public string? DestroyedBy { get; set; }

    /// <summary>PostgreSQL xmin system column: changes at each write (concurrency token of the page form).</summary>
    public uint Version { get; set; }

    public ClientDto ToDto(string? datacenterName) => new()
    {
        Code = Code, Name = Name, DatacenterId = DatacenterId, DatacenterName = datacenterName, Pool = Pool, SemaphoreProjectId = SemaphoreProjectId,
        SemaphoreEnvironmentId = SemaphoreEnvironmentId, SemaphoreEnvironmentName = SemaphoreEnvironmentName, GuacamoleGroup = GuacamoleGroup,
        UptimeFilter = UptimeFilter, AppVersion = AppVersion, Cc = Cc, Workspace = Workspace, Contact = Contact, MaintenanceWindow = MaintenanceWindow, Notes = Notes, Active = Active, CreatedAt = CreatedAt,
        CreatedBy = CreatedBy, UpdatedAt = UpdatedAt, UpdatedBy = UpdatedBy, DestroyedAt = DestroyedAt, DestroyedBy = DestroyedBy, Version = Version
    };
}

internal sealed class ClientRowConfiguration : IEntityTypeConfiguration<ClientRow>
{
    public void Configure(EntityTypeBuilder<ClientRow> builder)
    {
        builder.ToTable("clients");
        builder.HasKey(x => x.Code);
        builder.Property(x => x.Code).HasMaxLength(40);
        builder.Property(x => x.Name).HasMaxLength(200).UseCollation(WilcoDbContext.CaseInsensitive);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Pool).HasMaxLength(40);
        builder.Property(x => x.SemaphoreEnvironmentName).HasMaxLength(100);
        builder.Property(x => x.GuacamoleGroup).HasMaxLength(200);
        builder.Property(x => x.UptimeFilter).HasMaxLength(200);
        builder.Property(x => x.AppVersion).HasMaxLength(40);
        builder.Property(x => x.Workspace).HasMaxLength(90);
        builder.Property(x => x.Contact).HasMaxLength(500);
        builder.Property(x => x.MaintenanceWindow).HasMaxLength(200);
        builder.Property(x => x.Notes).HasMaxLength(2000);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
        builder.Property(x => x.DestroyedBy).HasMaxLength(200);
        // A page saved by two people at once: the second is refused instead of overwriting the first.
        builder.Property(x => x.Version).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        // A pool of a datacenter belongs to only one client.
        builder.HasIndex(x => new { x.DatacenterId, x.Pool }).IsUnique();
        // A client number belongs to only one client (addressing plan common to all the client datacenters).
        builder.HasIndex(x => x.Cc).IsUnique().HasFilter("cc IS NOT NULL");
    }
}
