using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Language chosen by each person in My account: interface, then the mails and notifications they receive.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<UserLanguageRow> UserLanguages => Set<UserLanguageRow>();
}

/// <summary>Choice of a person (sign-in identifier); their address, in lowercase, finds the language of a mail recipient.</summary>
internal sealed class UserLanguageRow
{
    public required string OwnerId { get; set; }
    public string? Email { get; set; }
    public required string Language { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class UserLanguageRowConfiguration : IEntityTypeConfiguration<UserLanguageRow>
{
    public void Configure(EntityTypeBuilder<UserLanguageRow> builder)
    {
        builder.ToTable("user_languages");
        builder.HasKey(x => x.OwnerId);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Email).HasMaxLength(256);
        builder.Property(x => x.Language).HasMaxLength(8);
        builder.HasIndex(x => x.Email);
    }
}
