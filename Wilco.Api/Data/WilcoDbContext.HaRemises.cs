using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     VM taken out of HA by wilco, not put back yet: the options are written BEFORE the removal, erased after
///     a successful put-back; a remaining row is put back on resume (job, API startup) or through the Health item "Put back under HA".
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<HaPutBackRow> HaPutBacks => Set<HaPutBackRow>();
}

/// <summary>A pending put-back under HA: VM, options read (JSON of <c>HaResourceOptions</c>), origin (repair, maintenance), who and when.</summary>
internal sealed class HaPutBackRow
{
    public long Id { get; set; }
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public required string OptionsJson { get; set; }
    public required string Origin { get; set; }
    public required string UserEmail { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class HaPutBackRowConfiguration : IEntityTypeConfiguration<HaPutBackRow>
{
    public void Configure(EntityTypeBuilder<HaPutBackRow> builder)
    {
        builder.ToTable("ha_put_backs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Origin).HasMaxLength(16);
        builder.Property(x => x.UserEmail).HasMaxLength(256);
        builder.HasIndex(x => new { x.DatacenterId, x.VmId }).IsUnique();
    }
}
