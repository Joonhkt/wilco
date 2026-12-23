using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     "client-&lt;nom&gt;" group of the client directory kept by wilco for each client, and the client's local account that is
///     a member of it (one account per client); one row per client. The link to the client goes through the object identifier of the group.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ClientDirectoryAccountRow> ClientDirectoryAccounts => Set<ClientDirectoryAccountRow>();
}

internal sealed class ClientDirectoryAccountRow
{
    /// <summary>Client code (the key).</summary>
    public string ClientCode { get; set; } = "";

    /// <summary>Object identifier of the group in the client directory ("D" GUID): it alone opens the client in the portal.</summary>
    public string GroupId { get; set; } = "";

    /// <summary>Name set by wilco ("client-acme"); displayed only, never read for access.</summary>
    public string GroupName { get; set; } = "";

    /// <summary>Object identifier of the client's local account; null: no account.</summary>
    public string? AccountId { get; set; }

    /// <summary>Sign-in address of the account (one-time code by e-mail); null: no account.</summary>
    public string? Email { get; set; }

    /// <summary><see cref="Entities.Models.PortalRole" /> given by the group.</summary>
    public int Role { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class ClientDirectoryAccountRowConfiguration : IEntityTypeConfiguration<ClientDirectoryAccountRow>
{
    public void Configure(EntityTypeBuilder<ClientDirectoryAccountRow> builder)
    {
        builder.ToTable("client_directory_accounts");
        builder.HasKey(x => x.ClientCode);
        builder.Property(x => x.ClientCode).HasMaxLength(40);
        builder.Property(x => x.GroupId).HasMaxLength(36);
        builder.HasIndex(x => x.GroupId).IsUnique();
        builder.Property(x => x.GroupName).HasMaxLength(256);
        builder.Property(x => x.AccountId).HasMaxLength(36);
        builder.Property(x => x.Email).HasMaxLength(254);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}
