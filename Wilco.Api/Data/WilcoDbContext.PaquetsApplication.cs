using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Application packages: registered by an admin (address, checksum, record) and installations done at the clients'.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<AppPackageRow> AppPackages => Set<AppPackageRow>();
    internal DbSet<ClientAppInstallRow> ClientAppInstalls => Set<ClientAppInstallRow>();
}

/// <summary>A package: download address, expected SHA-256 checksum, record read (JSON), withdrawn when the checksum has changed.</summary>
internal sealed class AppPackageRow
{
    public long Id { get; set; }
    public required string Url { get; set; }
    public required string Sha256 { get; set; }
    public required string Name { get; set; }
    public required string Version { get; set; }

    /// <summary>Record read at registration (<see cref="Entities.Models.AppPackageManifest" /> in JSON).</summary>
    public required string Manifest { get; set; }

    public bool Withdrawn { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
    public string AddedBy { get; set; } = "";
    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>An installation at a client's: machine, package, version and checksum served, generated secrets (encrypted), outcome.</summary>
internal sealed class ClientAppInstallRow
{
    public long Id { get; set; }
    public required string ClientCode { get; set; }
    public required string Machine { get; set; }
    public long PackageId { get; set; }
    public required string Package { get; set; }
    public required string Version { get; set; }
    public required string Sha256 { get; set; }

    /// <summary>Generated secrets (JSON name → value), encrypted with the wilco key; null if there are none.</summary>
    public string? Secrets { get; set; }

    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string By { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

internal sealed class AppPackageRowConfiguration : IEntityTypeConfiguration<AppPackageRow>
{
    public void Configure(EntityTypeBuilder<AppPackageRow> builder)
    {
        builder.ToTable("app_packages");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Url).HasMaxLength(1000);
        builder.Property(x => x.Sha256).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(200);
        builder.Property(x => x.Version).HasMaxLength(100);
        builder.Property(x => x.AddedBy).HasMaxLength(256);
        builder.HasIndex(x => x.Url).IsUnique();
    }
}

internal sealed class ClientAppInstallRowConfiguration : IEntityTypeConfiguration<ClientAppInstallRow>
{
    public void Configure(EntityTypeBuilder<ClientAppInstallRow> builder)
    {
        builder.ToTable("client_app_installs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ClientCode).HasMaxLength(40);
        builder.Property(x => x.Machine).HasMaxLength(64);
        builder.Property(x => x.Package).HasMaxLength(200);
        builder.Property(x => x.Version).HasMaxLength(100);
        builder.Property(x => x.Sha256).HasMaxLength(64);
        builder.Property(x => x.Message).HasMaxLength(2000);
        builder.Property(x => x.By).HasMaxLength(256);
        builder.HasIndex(x => x.ClientCode);
    }
}
