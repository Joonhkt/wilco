using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Brand: brand files, set at the first launch or in Settings › Brand (the logo, for now).</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<BrandAssetRow> BrandAssets => Set<BrandAssetRow>();
}

/// <summary>A brand file ("logo"): checked content (<c>BrandRules.CheckLogo</c>), type, date and author of the last upload.</summary>
internal sealed class BrandAssetRow
{
    public required string Id { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Content { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class BrandAssetRowConfiguration : IEntityTypeConfiguration<BrandAssetRow>
{
    public void Configure(EntityTypeBuilder<BrandAssetRow> builder)
    {
        builder.ToTable("brand_assets");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(32);
        builder.Property(x => x.ContentType).HasMaxLength(64);
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}
