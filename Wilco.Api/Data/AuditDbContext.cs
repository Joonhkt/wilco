using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Audit with the <see cref="DatabaseAccounts.AuditRole" /> account: appending to and reading the log and the task outcomes,
///     counter of operation numbers. Never migrated: the schema remains that of <see cref="WilcoDbContext" /> (same configurations).
/// </summary>
public sealed class AuditDbContext(DbContextOptions<AuditDbContext> options) : DbContext(options)
{
    internal DbSet<AuditEntryRow> AuditLog => Set<AuditEntryRow>();

    internal DbSet<AuditTaskOutcomeRow> AuditTaskOutcomes => Set<AuditTaskOutcomeRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new AuditEntryRowConfiguration());
        modelBuilder.ApplyConfiguration(new AuditTaskOutcomeRowConfiguration());
    }

    /// <summary>Same setup as <see cref="WilcoDbContext" /> (Npgsql, snake_case), without a history table: this context migrates nothing.</summary>
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
}

/// <summary>Audit log: appends into the table, reads through the view that joins the task outcome (append-only audit).</summary>
internal sealed class AuditEntryRowConfiguration : IEntityTypeConfiguration<AuditEntryRow>
{
    public void Configure(EntityTypeBuilder<AuditEntryRow> e)
    {
        e.ToTable("audit_log");
        e.ToView(WilcoDbContext.AuditLogView);
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).UseIdentityAlwaysColumn();
        e.HasIndex(x => x.Timestamp);
        e.HasIndex(x => x.Upid).HasFilter("upid IS NOT NULL");
        e.HasIndex(x => new { x.DatacenterId, x.Timestamp });
        // "Its life" of a VM: its entries by (datacenter, number).
        e.HasIndex(x => new { x.DatacenterId, x.EntityId });
        // "Whole chain of an action" filter (exact correlation ID).
        e.HasIndex(x => x.CorrelationId).HasFilter("correlation_id IS NOT NULL");
        // Operation number (search "26A-42" or full number).
        e.Property(x => x.OperationNumber).HasMaxLength(Entities.Services.OperationNumber.MaxLength);
        e.HasIndex(x => x.OperationNumber).HasFilter("operation_number IS NOT NULL");
        e.Property(x => x.Origin).HasMaxLength(8);
        // Short form ("26A-42", part after the dot), computed by PostgreSQL: searching by short form goes through its index.
        e.Property(x => x.OperationShort).HasMaxLength(Entities.Services.OperationNumber.MaxLength)
            .HasComputedColumnSql("split_part(operation_number, '.', 2)", stored: true);
        e.HasIndex(x => x.OperationShort).HasFilter("operation_short IS NOT NULL");
    }
}
