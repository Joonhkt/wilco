using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

public sealed partial class WilcoDbContext
{
    internal DbSet<SettingRow> AppSettings => Set<SettingRow>();
}

/// <summary>Value saved in the Settings page (key of the <c>Entities.Settings</c> catalogue); absent = default value.</summary>
internal sealed class SettingRow
{
    public required string Key { get; set; }
    public required string Value { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class SettingRowConfiguration : IEntityTypeConfiguration<SettingRow>
{
    public void Configure(EntityTypeBuilder<SettingRow> builder)
    {
        builder.ToTable("app_settings");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(100);
        builder.Property(x => x.Value).HasMaxLength(2000);
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}
