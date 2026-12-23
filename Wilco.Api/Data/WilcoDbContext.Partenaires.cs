using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Partners of the Clients space: organisations that group clients, with their own servers; partner
///     of each client (at most one: the key is the client); environment and role of each server, kept in wilco only (never a Proxmox
///     tag).
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<PartnerRow> Partners => Set<PartnerRow>();
    internal DbSet<ClientPartnerRow> ClientPartners => Set<ClientPartnerRow>();
    internal DbSet<ServerClassRow> ServerClasses => Set<ServerClassRow>();
}

internal sealed class PartnerRow
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? DatacenterId { get; set; }
    public string? Pool { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

internal sealed class PartnerRowConfiguration : IEntityTypeConfiguration<PartnerRow>
{
    public void Configure(EntityTypeBuilder<PartnerRow> builder)
    {
        builder.ToTable("partners");
        builder.HasKey(x => x.Code);
        builder.Property(x => x.Code).HasMaxLength(40);
        builder.Property(x => x.Name).HasMaxLength(200);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Pool).HasMaxLength(64);
        builder.Property(x => x.CreatedBy).HasMaxLength(256);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}

/// <summary>A client at a partner: the key is the client (only one partner at a time).</summary>
internal sealed class ClientPartnerRow
{
    public string ClientCode { get; set; } = "";
    public string PartnerCode { get; set; } = "";
    public DateTimeOffset AttachedAt { get; set; }
    public string AttachedBy { get; set; } = "";
}

internal sealed class ClientPartnerRowConfiguration : IEntityTypeConfiguration<ClientPartnerRow>
{
    public void Configure(EntityTypeBuilder<ClientPartnerRow> builder)
    {
        builder.ToTable("client_partners");
        builder.HasKey(x => x.ClientCode);
        builder.Property(x => x.ClientCode).HasMaxLength(40);
        builder.Property(x => x.PartnerCode).HasMaxLength(40);
        builder.Property(x => x.AttachedBy).HasMaxLength(256);
        builder.HasIndex(x => x.PartnerCode);
        builder.HasOne<PartnerRow>().WithMany().HasForeignKey(x => x.PartnerCode).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Environment and role of a server (datacenter, VM number); null: not classified, role read from the tags.</summary>
internal sealed class ServerClassRow
{
    public string DatacenterId { get; set; } = "";
    public int VmId { get; set; }
    public int? Environment { get; set; }
    public int? Role { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

internal sealed class ServerClassRowConfiguration : IEntityTypeConfiguration<ServerClassRow>
{
    public void Configure(EntityTypeBuilder<ServerClassRow> builder)
    {
        builder.ToTable("server_classes");
        builder.HasKey(x => new { x.DatacenterId, x.VmId });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}
