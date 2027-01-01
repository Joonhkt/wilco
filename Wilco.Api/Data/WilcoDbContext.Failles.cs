using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Versions and vulnerabilities: last answer of OSV to each question (package, version), vulnerability records, endoflife.date branches
///     per product, state of each database (last successful reading, last failure). Kept to show the last reading, dated, when a database
///     no longer answers.
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<OsvQueryRow> OsvQueries => Set<OsvQueryRow>();
    internal DbSet<OsvVulnerabilityRow> OsvVulnerabilities => Set<OsvVulnerabilityRow>();
    internal DbSet<EndOfLifeProductRow> EndOfLifeProducts => Set<EndOfLifeProductRow>();
    internal DbSet<VulnerabilitySourceRow> VulnerabilitySources => Set<VulnerabilitySourceRow>();
    internal DbSet<GuestOsRow> GuestOs => Set<GuestOsRow>();
}

/// <summary>Last known system of a VM: label and endoflife.date branch, kept for a stopped VM or after an API restart.</summary>
internal sealed class GuestOsRow
{
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public string Label { get; set; } = "";

    /// <summary>endoflife.date product and branch ("debian", "12"), null: system without a tracked date.</summary>
    public string? EolProduct { get; set; }
    public string? EolCycle { get; set; }

    /// <summary>Unique identifier of the VM (smbios1 uuid) at the time of reading: if it changes under the same number, it is another VM.</summary>
    public string? Uuid { get; set; }
    public DateTimeOffset ReadAt { get; set; }
}

internal sealed class GuestOsRowConfiguration : IEntityTypeConfiguration<GuestOsRow>
{
    public void Configure(EntityTypeBuilder<GuestOsRow> builder)
    {
        builder.ToTable("guest_os");
        builder.HasKey(x => new { x.DatacenterId, x.VmId });
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Label).HasMaxLength(200);
        builder.Property(x => x.EolProduct).HasMaxLength(64);
        builder.Property(x => x.EolCycle).HasMaxLength(64);
        builder.Property(x => x.Uuid).HasMaxLength(64);
    }
}

/// <summary>A question asked to OSV ("écosystème|paquet|version"): the vulnerabilities returned (identifiers separated by line breaks).</summary>
internal sealed class OsvQueryRow
{
    public const int MaxKeyLength = 512;

    public required string Key { get; set; }
    public string Ids { get; set; } = "";
    public DateTimeOffset ReadAt { get; set; }
}

/// <summary>OSV record of a vulnerability: CVE, CVSS score, database rating, summary, upstream CVEs, modification date in OSV, full summary, fixing versions.</summary>
internal sealed class OsvVulnerabilityRow
{
    public required string Id { get; set; }
    public string? Cve { get; set; }
    public double? Score { get; set; }

    /// <summary>Plain-text rating of the database (<see cref="Entities.Models.VulnerabilitySeverity" />), without a score.</summary>
    public int Rating { get; set; }

    public string Summary { get; set; } = "";

    /// <summary>Upstream CVEs, separated by line breaks.</summary>
    public string Upstream { get; set; } = "";

    public string Modified { get; set; } = "";
    public DateTimeOffset ReadAt { get; set; }

    /// <summary>Full summary (expanded detail), null: record read before it was kept.</summary>
    public string? Details { get; set; }

    /// <summary>Fixing versions ("écosystème\tpaquet\tversion" per line), null: record read before they were kept (read again).</summary>
    public string? Fixed { get; set; }

    /// <summary>Publication day of the record, null: unknown or record read before.</summary>
    public DateOnly? Published { get; set; }
}

/// <summary>Branches of an endoflife.date product (raw response of /api/{produit}.json).</summary>
internal sealed class EndOfLifeProductRow
{
    public required string Product { get; set; }
    public string Json { get; set; } = "";
    public DateTimeOffset ReadAt { get; set; }
}

/// <summary>State of a database read online ("osv", "endoflife"): last successful reading, last failure and its reason.</summary>
internal sealed class VulnerabilitySourceRow
{
    public required string Source { get; set; }
    public DateTimeOffset? LastSuccess { get; set; }
    public DateTimeOffset? FailedAt { get; set; }
    public string? Error { get; set; }
}

internal sealed class OsvQueryRowConfiguration : IEntityTypeConfiguration<OsvQueryRow>
{
    public void Configure(EntityTypeBuilder<OsvQueryRow> builder)
    {
        builder.ToTable("osv_queries");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(OsvQueryRow.MaxKeyLength);
    }
}

internal sealed class OsvVulnerabilityRowConfiguration : IEntityTypeConfiguration<OsvVulnerabilityRow>
{
    public void Configure(EntityTypeBuilder<OsvVulnerabilityRow> builder)
    {
        builder.ToTable("osv_vulnerabilities");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(128);
        builder.Property(x => x.Cve).HasMaxLength(64);
        builder.Property(x => x.Summary).HasMaxLength(400);
        builder.Property(x => x.Modified).HasMaxLength(64);
    }
}

internal sealed class EndOfLifeProductRowConfiguration : IEntityTypeConfiguration<EndOfLifeProductRow>
{
    public void Configure(EntityTypeBuilder<EndOfLifeProductRow> builder)
    {
        builder.ToTable("endoflife_products");
        builder.HasKey(x => x.Product);
        builder.Property(x => x.Product).HasMaxLength(64);
    }
}

internal sealed class VulnerabilitySourceRowConfiguration : IEntityTypeConfiguration<VulnerabilitySourceRow>
{
    public void Configure(EntityTypeBuilder<VulnerabilitySourceRow> builder)
    {
        builder.ToTable("vulnerability_sources");
        builder.HasKey(x => x.Source);
        builder.Property(x => x.Source).HasMaxLength(32);
        builder.Property(x => x.Error).HasMaxLength(400);
    }
}
