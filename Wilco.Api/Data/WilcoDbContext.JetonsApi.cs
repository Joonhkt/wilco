using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Personal API tokens ("My account"): hash only, never the token.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ApiTokenRow> ApiTokens => Set<ApiTokenRow>();
}

/// <summary>
///     API token of a person: SHA-256 hash (unique), beginning of the token to recognise it, identity and roles of the person at
///     creation (an account of the Permissions page keeps none: its rights are read again from the database at each call).
/// </summary>
internal sealed class ApiTokenRow
{
    public long Id { get; set; }
    public required string OwnerId { get; set; }

    /// <summary>Username or address of the person ("preferred_username" claim of the token).</summary>
    public required string OwnerLogin { get; set; }

    /// <summary>Displayed name of the person, if known.</summary>
    public string? OwnerName { get; set; }

    public required string Name { get; set; }
    public required string Hash { get; set; }
    public required string Hint { get; set; }

    /// <summary>Roles carried by the token, separated by commas.</summary>
    public string Roles { get; set; } = "";

    /// <summary>Entra ID groups of the person at creation, separated by commas.</summary>
    public string Groups { get; set; } = "";

    /// <summary>Rights of the token (<see cref="Entities.Services.ApiTokenScopes" />); null: older token, all the person's rights.</summary>
    public string? Scope { get; set; }

    /// <summary>Allowed addresses (normalised IP addresses or CIDR networks); null: all.</summary>
    public string? AllowedIps { get; set; }

    /// <summary>
    ///     Object groups the key is narrowed to (identifiers separated by commas,
    ///     <see cref="Entities.Services.ObjectGroupRules.KeyGroups" />); null: everywhere the person has rights.
    /// </summary>
    public string? Perimeter { get; set; }

    /// <summary>Calls of the last 24 hours, by hour (<see cref="Entities.Services.ApiTokenCalls" />), written at most once a minute.</summary>
    public string? Calls { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>Key that replaced this one at its renewal: what this one started goes on under it. Null: never renewed.</summary>
    public long? RenewedAs { get; set; }
}

internal sealed class ApiTokenRowConfiguration : IEntityTypeConfiguration<ApiTokenRow>
{
    public void Configure(EntityTypeBuilder<ApiTokenRow> builder)
    {
        builder.ToTable("api_tokens");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.OwnerLogin).HasMaxLength(256);
        builder.Property(x => x.OwnerName).HasMaxLength(256);
        builder.Property(x => x.Name).HasMaxLength(64);
        builder.Property(x => x.Hash).HasMaxLength(64);
        builder.Property(x => x.Hint).HasMaxLength(16);
        builder.Property(x => x.Scope).HasMaxLength(2000);
        builder.Property(x => x.AllowedIps).HasMaxLength(Entities.Services.ApiTokenIps.MaxLength);
        builder.Property(x => x.Calls).HasMaxLength(512);
        builder.Property(x => x.Perimeter).HasMaxLength(2000);
        builder.HasIndex(x => x.Hash).IsUnique();
        builder.HasIndex(x => x.OwnerId);
    }
}
