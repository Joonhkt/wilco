using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Themes added by an administrator, and the theme chosen by each person in My account.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ThemeRow> Themes => Set<ThemeRow>();

    internal DbSet<UserThemeRow> UserThemes => Set<UserThemeRow>();
}

/// <summary>Added theme: its .zip as uploaded (download, re-reading of the files) and its already checked manifest.</summary>
internal sealed class ThemeRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Manifest { get; set; }
    public required byte[] Archive { get; set; }

    /// <summary>Hash of the .zip: changes at each replacement (file addresses, interface cache).</summary>
    public required string Version { get; set; }

    public DateTimeOffset ImportedAt { get; set; }
    public required string ImportedBy { get; set; }
}

/// <summary>Theme chosen by a person (sign-in identifier).</summary>
internal sealed class UserThemeRow
{
    public required string OwnerId { get; set; }
    public required string ThemeId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class ThemeRowConfiguration : IEntityTypeConfiguration<ThemeRow>
{
    public void Configure(EntityTypeBuilder<ThemeRow> builder)
    {
        builder.ToTable("themes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(40);
        builder.Property(x => x.Name).HasMaxLength(40);
        builder.Property(x => x.Version).HasMaxLength(64);
        builder.Property(x => x.ImportedBy).HasMaxLength(256);
    }
}

internal sealed class UserThemeRowConfiguration : IEntityTypeConfiguration<UserThemeRow>
{
    public void Configure(EntityTypeBuilder<UserThemeRow> builder)
    {
        builder.ToTable("user_themes");
        builder.HasKey(x => x.OwnerId);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.ThemeId).HasMaxLength(40);
        builder.HasIndex(x => x.ThemeId);
    }
}
