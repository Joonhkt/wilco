using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Passkey scopes kept with a scheduled job, a recurrence or an API token (nothing in production without a persisted
///     scope): the signed proof (scope, nonce, options, assertion; no secret), checked again by the connector at each execution.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<PasskeyJobScopeRow> PasskeyJobScopes => Set<PasskeyJobScopeRow>();
}

/// <summary>A job scope: its reference ("plan:12", "maintenance:4", "jeton:7"), who, where, the proof, the executions done.</summary>
internal sealed class PasskeyJobScopeRow
{
    public long Id { get; set; }
    public required string Reference { get; set; }
    public required string UserId { get; set; }
    public required string DatacenterId { get; set; }
    public required string ProofJson { get; set; }
    public int Runs { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Revoked (disarming, passkey removed, person gone, right removed): no more runs; signing it again replaces it.</summary>
    public DateTimeOffset? RevokedAt { get; set; }
}

internal sealed class PasskeyJobScopeRowConfiguration : IEntityTypeConfiguration<PasskeyJobScopeRow>
{
    public void Configure(EntityTypeBuilder<PasskeyJobScopeRow> builder)
    {
        builder.ToTable("passkey_job_scopes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.Reference).HasMaxLength(128);
        builder.Property(x => x.UserId).HasMaxLength(128);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.HasIndex(x => x.Reference).IsUnique();
    }
}
