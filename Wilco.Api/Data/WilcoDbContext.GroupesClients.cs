using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Groups of the client directory (Entra External ID) linked to a client or a partner with a portal role
///     ; one link per group (the key). Replaces the text setting "securite.portail.annuaire.acces".
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ClientDirectoryGroupRow> ClientDirectoryGroups => Set<ClientDirectoryGroupRow>();
}

internal sealed class ClientDirectoryGroupRow
{
    /// <summary>Object identifier of the group in the client directory ("D" GUID).</summary>
    public string GroupId { get; set; } = "";

    /// <summary>Name read through Graph when linked; null: name unknown (read without Graph).</summary>
    public string? GroupName { get; set; }

    /// <summary><see cref="Entities.Models.PortalRole" />.</summary>
    public int Role { get; set; }

    /// <summary><see cref="Entities.Models.PortalScopeType" />.</summary>
    public int ScopeType { get; set; }

    /// <summary>Code of the client or partner.</summary>
    public string ScopeCode { get; set; } = "";

    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class ClientDirectoryGroupRowConfiguration : IEntityTypeConfiguration<ClientDirectoryGroupRow>
{
    public void Configure(EntityTypeBuilder<ClientDirectoryGroupRow> builder)
    {
        builder.ToTable("client_directory_groups");
        builder.HasKey(x => x.GroupId);
        builder.Property(x => x.GroupId).HasMaxLength(36);
        builder.Property(x => x.GroupName).HasMaxLength(256);
        builder.Property(x => x.ScopeCode).HasMaxLength(40);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}
