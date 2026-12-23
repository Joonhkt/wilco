using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Roles of the Permissions page: built-in roles (created at startup if missing) and custom roles.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<RoleRow> Roles => Set<RoleRow>();
}

/// <summary>
///     Role: name, description and ticked functions (identifiers of the catalogue, without the implied functions). A built-in role has as its
///     identifier that of its original profile ("AdminInfra", "SupportClient"…): the assignments (<c>role_assignments.profile</c>) and
///     the lab quotas refer to it unchanged.
/// </summary>
internal sealed class RoleRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public List<string> Functions { get; set; } = [];
    public bool BuiltIn { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

internal sealed class RoleRowConfiguration : IEntityTypeConfiguration<RoleRow>
{
    public void Configure(EntityTypeBuilder<RoleRow> builder)
    {
        builder.ToTable("roles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(40);
        builder.Property(x => x.Name).HasMaxLength(60).UseCollation(WilcoDbContext.CaseInsensitive);
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
        builder.HasIndex(x => x.Name).IsUnique();
    }
}
