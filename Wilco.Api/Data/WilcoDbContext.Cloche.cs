using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Header bell: what each person has read (on all their devices) and the families they have muted.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<BellReadRow> BellReads => Set<BellReadRow>();
    internal DbSet<BellPreferenceRow> BellPreferences => Set<BellPreferenceRow>();
}

/// <summary>A line read by a person (sign-in identifier): its stable key and when.</summary>
internal sealed class BellReadRow
{
    public required string OwnerId { get; set; }
    public required string Key { get; set; }
    public BellFamily Family { get; set; }
    public DateTimeOffset ReadAt { get; set; }
}

/// <summary>Families muted by a person in My account ("Nodes,Vulnerabilities"); without a row: all followed.</summary>
internal sealed class BellPreferenceRow
{
    public required string OwnerId { get; set; }
    public string Muted { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class BellReadRowConfiguration : IEntityTypeConfiguration<BellReadRow>
{
    public void Configure(EntityTypeBuilder<BellReadRow> builder)
    {
        builder.ToTable("bell_reads");
        builder.HasKey(x => new { x.OwnerId, x.Key });
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Key).HasMaxLength(400);
        builder.Property(x => x.Family).HasConversion<string>().HasMaxLength(20);
    }
}

internal sealed class BellPreferenceRowConfiguration : IEntityTypeConfiguration<BellPreferenceRow>
{
    public void Configure(EntityTypeBuilder<BellPreferenceRow> builder)
    {
        builder.ToTable("bell_preferences");
        builder.HasKey(x => x.OwnerId);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Muted).HasMaxLength(200);
    }
}
