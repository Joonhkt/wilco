using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>HTTPS certificate of the interface as the interface sent it (a single row): survives an API restart.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<WebCertificateRow> WebCertificates => Set<WebCertificateRow>();
}

internal sealed class WebCertificateRow
{
    /// <summary>Always 1.</summary>
    public int Id { get; set; } = 1;

    public bool SelfSigned { get; set; }
    public required string Subject { get; set; }
    public required string Issuer { get; set; }
    public DateTimeOffset NotAfter { get; set; }
    public required string Fingerprint { get; set; }
    public DateTimeOffset ReportedAt { get; set; }
}

internal sealed class WebCertificateRowConfiguration : IEntityTypeConfiguration<WebCertificateRow>
{
    public void Configure(EntityTypeBuilder<WebCertificateRow> builder)
    {
        builder.ToTable("web_certificate");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Subject).HasMaxLength(500);
        builder.Property(x => x.Issuer).HasMaxLength(500);
        builder.Property(x => x.Fingerprint).HasMaxLength(200);
    }
}
