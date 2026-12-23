using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Lab: personal SSH keys, placed with the team keys into the person's Linux VMs.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<LaboSshKeyRow> LaboSshKeys => Set<LaboSshKeyRow>();
}

/// <summary>A person's public SSH key: OpenSSH line, fingerprint (unique for them), date added.</summary>
internal sealed class LaboSshKeyRow
{
    public long Id { get; set; }
    public required string OwnerId { get; set; }
    public required string Name { get; set; }
    public required string Line { get; set; }
    public required string Fingerprint { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

internal sealed class LaboSshKeyRowConfiguration : IEntityTypeConfiguration<LaboSshKeyRow>
{
    public void Configure(EntityTypeBuilder<LaboSshKeyRow> builder)
    {
        builder.ToTable("labo_ssh_keys");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Name).HasMaxLength(128);
        builder.Property(x => x.Line).HasMaxLength(4096);
        builder.Property(x => x.Fingerprint).HasMaxLength(128);
        builder.HasIndex(x => new { x.OwnerId, x.Fingerprint }).IsUnique();
    }
}
