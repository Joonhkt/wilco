using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Cloud-init: team SSH keys (Settings), offered in the Cloud-init window of the VM page.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<CloudInitKeyRow> CloudInitKeys => Set<CloudInitKeyRow>();
}

/// <summary>Public SSH key of the team: OpenSSH line, fingerprint (unique), ticked by default or not, who added it and when.</summary>
internal sealed class CloudInitKeyRow
{
    public long Id { get; set; }
    public required string Name { get; set; }
    public required string Line { get; set; }
    public required string Fingerprint { get; set; }
    public bool Default { get; set; }
    public string AddedBy { get; set; } = "";
    public DateTimeOffset AddedAt { get; set; }
}

internal sealed class CloudInitKeyRowConfiguration : IEntityTypeConfiguration<CloudInitKeyRow>
{
    public void Configure(EntityTypeBuilder<CloudInitKeyRow> builder)
    {
        builder.ToTable("cloud_init_keys");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(128);
        builder.Property(x => x.Line).HasMaxLength(4096);
        builder.Property(x => x.Fingerprint).HasMaxLength(128);
        builder.Property(x => x.AddedBy).HasMaxLength(256);
        builder.HasIndex(x => x.Fingerprint).IsUnique();
    }
}
