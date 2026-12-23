using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Passkey scopes revoked by the core for a remote connector: kept until their signed end, sent again at each
///     reconnection; a restart of the core loses none.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<PasskeyRemoteRevocationRow> PasskeyRemoteRevocations => Set<PasskeyRemoteRevocationRow>();
}

/// <summary>A revoked scope: the targeted connector, the identifier of the scope (SHA-256 of its bytes), its signed end.</summary>
internal sealed class PasskeyRemoteRevocationRow
{
    public long Id { get; set; }
    public required string ConnectorId { get; set; }
    public required string ScopeId { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class PasskeyRemoteRevocationRowConfiguration : IEntityTypeConfiguration<PasskeyRemoteRevocationRow>
{
    public void Configure(EntityTypeBuilder<PasskeyRemoteRevocationRow> builder)
    {
        builder.ToTable("passkey_remote_revocations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.ConnectorId).HasMaxLength(64);
        builder.Property(x => x.ScopeId).HasMaxLength(64);
        builder.HasIndex(x => new { x.ConnectorId, x.ScopeId }).IsUnique();
    }
}
