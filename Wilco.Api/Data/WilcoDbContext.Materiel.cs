using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Management card of the nodes (iDRAC, iLO, Redfish): hardware read, firmware updated, powered-off host started.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<NodeManagementCardRow> NodeManagementCards => Set<NodeManagementCardRow>();
}

/// <summary>
///     Management card of a node of a datacenter (the node may not be in the cluster yet: entered at the Access step of "Add a
///     node"); password encrypted at rest, never returned; deleted with the datacenter.
/// </summary>
internal sealed class NodeManagementCardRow
{
    public required string DatacenterId { get; set; }
    public required string Node { get; set; }
    public ManagementCardKind Kind { get; set; }
    public required string Address { get; set; }
    public required string Username { get; set; }

    /// <summary>Password encrypted with the master key ("ENC:…").</summary>
    public required string Password { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";

    /// <summary>SHA-256 fingerprint of the IPMI certificate retained at the first contact; null: not read yet, or address changed.</summary>
    public string? CertificateFingerprint { get; set; }

    public DateTimeOffset? CertificatePinnedAt { get; set; }

    /// <summary>Other fingerprint presented by the IPMI and refused ("IPMI certificate changed" health item); null: nothing refused.</summary>
    public string? PresentedFingerprint { get; set; }

    public DateTimeOffset? PresentedAt { get; set; }

    /// <summary>Never the password, not even in a log.</summary>
    public override string ToString() => $"{nameof(NodeManagementCardRow)} {{ DatacenterId = {DatacenterId}, Node = {Node}, Kind = {Kind}, Address = {Address}, Username = {Username} }}";
}

internal sealed class NodeManagementCardRowConfiguration : IEntityTypeConfiguration<NodeManagementCardRow>
{
    public void Configure(EntityTypeBuilder<NodeManagementCardRow> builder)
    {
        builder.ToTable("node_management_cards");
        builder.HasKey(x => new { x.DatacenterId, x.Node });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(64);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Address).HasMaxLength(200);
        builder.Property(x => x.Username).HasMaxLength(64);
        builder.Property(x => x.Password).HasMaxLength(1024);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
        builder.Property(x => x.CertificateFingerprint).HasMaxLength(95);
        builder.Property(x => x.PresentedFingerprint).HasMaxLength(95);
        builder.HasOne<EndpointRow>().WithMany().HasForeignKey(x => x.DatacenterId).OnDelete(DeleteBehavior.Cascade);
    }
}
