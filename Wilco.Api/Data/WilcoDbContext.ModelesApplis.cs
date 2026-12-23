using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Application templates, single-use links to their files, last installations per VM.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<AppTemplateDbRow> AppTemplates => Set<AppTemplateDbRow>();
    internal DbSet<AppFileLinkDbRow> AppFileLinks => Set<AppFileLinkDbRow>();
    internal DbSet<AppInstallDbRow> AppInstalls => Set<AppInstallDbRow>();
}

/// <summary>
///     A template: rows, source, parameters (JSON), encrypted secrets (JSON name → sealed value), "Who" and "Where", revision. The
///     uploaded file is stored in the data folder, its name and hash here.
/// </summary>
internal sealed class AppTemplateDbRow
{
    public long Id { get; set; }
    public required string Key { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public int Source { get; set; }
    public string SourceCommand { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Sha256 { get; set; }
    public string? FileName { get; set; }
    public long? FileSize { get; set; }
    public string InstallCommand { get; set; } = "";
    public string ParametersJson { get; set; } = "[]";
    public string SecretsJson { get; set; } = "{}";
    public bool Everyone { get; set; }
    public string GroupsJson { get; set; } = "[]";
    public string UsersJson { get; set; } = "[]";
    public int Where { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Single-use link to the file of a template: hash of the token (never the token), linked job and VM, expiry, use.</summary>
internal sealed class AppFileLinkDbRow
{
    public required string TokenHash { get; set; }
    public long TemplateId { get; set; }
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public string JobId { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>Installation of a template on a VM ("Last installation here").</summary>
internal sealed class AppInstallDbRow
{
    public long Id { get; set; }
    public required string TemplateKey { get; set; }
    public required string DatacenterId { get; set; }
    public int VmId { get; set; }
    public string Version { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string JobId { get; set; } = "";
    public bool Success { get; set; }
}

internal sealed class AppTemplateDbRowConfiguration : IEntityTypeConfiguration<AppTemplateDbRow>
{
    public void Configure(EntityTypeBuilder<AppTemplateDbRow> builder)
    {
        builder.ToTable("app_templates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Key).HasMaxLength(40);
        builder.HasIndex(x => x.Key).IsUnique();
        builder.Property(x => x.Name).HasMaxLength(64);
        builder.Property(x => x.Description).HasMaxLength(300);
        builder.Property(x => x.Url).HasMaxLength(2000);
        builder.Property(x => x.Sha256).HasMaxLength(64);
        builder.Property(x => x.FileName).HasMaxLength(200);
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

internal sealed class AppFileLinkDbRowConfiguration : IEntityTypeConfiguration<AppFileLinkDbRow>
{
    public void Configure(EntityTypeBuilder<AppFileLinkDbRow> builder)
    {
        builder.ToTable("app_file_links");
        builder.HasKey(x => x.TokenHash);
        builder.Property(x => x.TokenHash).HasMaxLength(64);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.JobId).HasMaxLength(100);
        builder.HasIndex(x => x.ExpiresAt);
    }
}

internal sealed class AppInstallDbRowConfiguration : IEntityTypeConfiguration<AppInstallDbRow>
{
    public void Configure(EntityTypeBuilder<AppInstallDbRow> builder)
    {
        builder.ToTable("app_installs");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TemplateKey).HasMaxLength(40);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Version).HasMaxLength(64);
        builder.Property(x => x.JobId).HasMaxLength(100);
        builder.HasIndex(x => new { x.DatacenterId, x.VmId });
    }
}
