using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Last sign-out of each person: the interface reads it back after a restart, the sessions opened before stay closed.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<SignOutRow> SignOuts => Set<SignOutRow>();
}

/// <summary>Last sign-out of a person (sign-in identifier, configuration accounts included).</summary>
internal sealed class SignOutRow
{
    public required string PrincipalId { get; set; }

    /// <summary>Unix milliseconds on the clock of the interface, compared with the sign-in time kept in the cookie.</summary>
    public long AtMilliseconds { get; set; }
}

internal sealed class SignOutRowConfiguration : IEntityTypeConfiguration<SignOutRow>
{
    public void Configure(EntityTypeBuilder<SignOutRow> builder)
    {
        builder.ToTable("sign_outs");
        builder.HasKey(x => x.PrincipalId);
        builder.Property(x => x.PrincipalId).HasMaxLength(256);
    }
}
