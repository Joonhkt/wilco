using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Sign-in through OpenID Connect and through the directory: providers and directory configured in Settings › Security (secrets
///     encrypted), and people who came through them, with their groups (Permissions page).
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<SignInProviderRow> SignInProviders => Set<SignInProviderRow>();
    internal DbSet<DirectoryRow> Directories => Set<DirectoryRow>();
    internal DbSet<ExternalPersonRow> ExternalPeople => Set<ExternalPersonRow>();
}

/// <summary>OpenID Connect provider; <see cref="Secret" /> encrypted ("ENC:"), never returned.</summary>
internal sealed class SignInProviderRow
{
    public required string Id { get; set; }
    public SignInProviderKind Kind { get; set; }
    public string ButtonName { get; set; } = "";
    public string? Tenant { get; set; }
    public string? Issuer { get; set; }
    public string ClientId { get; set; } = "";
    public string? Secret { get; set; }

    /// <summary>Entra ID: expiry date of the secret, entered by hand (Graph is not called); null: unknown.</summary>
    public DateOnly? SecretExpiresOn { get; set; }

    public string Scopes { get; set; } = "";
    public string GroupsClaim { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool? LastTestOk { get; set; }
    public DateTimeOffset? LastTestAt { get; set; }
    public bool GraphGranted { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }

    /// <summary>Callback path registered at the provider: the English one for a new one, the old one for those registered by an older version.</summary>
    public string ReturnPath { get; set; } = SignInRules.ReturnPath;

    /// <summary>Never a secret in a log.</summary>
    public override string ToString() => $"{nameof(SignInProviderRow)} {{ Id = {Id}, Kind = {Kind}, ClientId = {ClientId} }}";
}

/// <summary>Active Directory: a single row (Id = 1); <see cref="Password" /> encrypted, never returned.</summary>
internal sealed class DirectoryRow
{
    public int Id { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    public string Server { get; set; } = "";
    public string? BackupServer { get; set; }
    public string BindUser { get; set; } = "";
    public string? Password { get; set; }
    public string BaseDn { get; set; } = "";
    public DirectoryLoginField LoginWith { get; set; }
    public string? UserFilter { get; set; }

    /// <summary>Authorities added by "Trust" (PEM), on top of those of the system.</summary>
    public string? TrustedCertificates { get; set; }

    public bool? LastTestOk { get; set; }
    public DateTimeOffset? LastTestAt { get; set; }
    public int? PeopleCount { get; set; }
    public int? GroupCount { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }

    /// <summary>Never a password in a log.</summary>
    public override string ToString() => $"{nameof(DirectoryRow)} {{ Server = {Server}, BindUser = {BindUser} }}";
}

/// <summary>
///     Person who came through an OpenID provider or the directory: listed in Permissions from their first sign-in, with their groups (keys and
///     names, in the same order), read at each sign-in. Their rights: those given to their identifier and to their linked groups.
/// </summary>
internal sealed class ExternalPersonRow
{
    public required string Id { get; set; }
    public required string Source { get; set; }
    public string Login { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Email { get; set; }
    public List<string> GroupKeys { get; set; } = [];
    public List<string> GroupNames { get; set; } = [];

    /// <summary>Entra application roles of their last token (Entra mode): read by the Proxmox identity wish, which does not have the token.</summary>
    public List<string> AppRoles { get; set; } = [];

    public DateTimeOffset FirstLoginAt { get; set; }
    public DateTimeOffset LastLoginAt { get; set; }
}

internal sealed class SignInProviderRowConfiguration : IEntityTypeConfiguration<SignInProviderRow>
{
    public void Configure(EntityTypeBuilder<SignInProviderRow> builder)
    {
        builder.ToTable("signin_providers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(40);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.ButtonName).HasMaxLength(40);
        builder.Property(x => x.Tenant).HasMaxLength(100);
        builder.Property(x => x.Issuer).HasMaxLength(300);
        builder.Property(x => x.ClientId).HasMaxLength(200);
        builder.Property(x => x.Secret).HasMaxLength(2000);
        builder.Property(x => x.Scopes).HasMaxLength(300);
        builder.Property(x => x.GroupsClaim).HasMaxLength(100);
        builder.Property(x => x.ReturnPath).HasMaxLength(40);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

internal sealed class DirectoryRowConfiguration : IEntityTypeConfiguration<DirectoryRow>
{
    public void Configure(EntityTypeBuilder<DirectoryRow> builder)
    {
        builder.ToTable("signin_directory");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Server).HasMaxLength(300);
        builder.Property(x => x.BackupServer).HasMaxLength(300);
        builder.Property(x => x.BindUser).HasMaxLength(200);
        builder.Property(x => x.Password).HasMaxLength(2000);
        builder.Property(x => x.BaseDn).HasMaxLength(300);
        builder.Property(x => x.LoginWith).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.UserFilter).HasMaxLength(500);
        builder.Property(x => x.TrustedCertificates).HasMaxLength(Entities.Services.CaCertificatePem.MaxLength);
        builder.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

internal sealed class ExternalPersonRowConfiguration : IEntityTypeConfiguration<ExternalPersonRow>
{
    public void Configure(EntityTypeBuilder<ExternalPersonRow> builder)
    {
        builder.ToTable("external_people");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(300);
        builder.Property(x => x.Source).HasMaxLength(40);
        builder.Property(x => x.Login).HasMaxLength(200);
        builder.Property(x => x.DisplayName).HasMaxLength(200);
        builder.Property(x => x.Email).HasMaxLength(200);
        builder.HasIndex(x => x.Source);
    }
}
