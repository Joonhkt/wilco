using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Lab: access to the templates ("template → who") and extension requests sent to the administrators.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<LaboTemplateAccessRow> LaboTemplateAccess => Set<LaboTemplateAccessRow>();
    internal DbSet<LaboExtensionRequestRow> LaboExtensionRequests => Set<LaboExtensionRequestRow>();
}

/// <summary>
///     Access row to a lab template: a person (sign-in identifier, "user:…" for a local account), a group of the Permissions
///     page, or everyone. A template with at least one row is retained for the lab (<see cref="LaboTemplateRow" />).
/// </summary>
internal sealed class LaboTemplateAccessRow
{
    public long Id { get; set; }
    public int TemplateVmId { get; set; }
    public LaboPrincipalType PrincipalType { get; set; }

    /// <summary>Empty for "everyone".</summary>
    public string PrincipalId { get; set; } = "";

    /// <summary>Name displayed at the time it was added (the person or group may change name or disappear afterwards).</summary>
    public string Label { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>
///     Extension request sent to the administrators, once the self-service extensions are used up. Kept after the deletion of
///     the environment (history): neither a foreign key nor a cascading delete.
/// </summary>
internal sealed class LaboExtensionRequestRow
{
    public long Id { get; set; }
    public required string EnvironmentId { get; set; }
    public string EnvironmentName { get; set; } = "";
    public string OwnerId { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public string RequesterId { get; set; } = "";
    public string RequesterName { get; set; } = "";

    /// <summary>E-mail of the requester, to answer them (approval or refusal).</summary>
    public string? RequesterEmail { get; set; }

    public string Reason { get; set; } = "";
    public LaboExtensionState State { get; set; }
    public string? Response { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }

    /// <summary>Odoo ticket created with the request: number and link.</summary>
    public string? TicketReference { get; set; }

    public string? TicketUrl { get; set; }
}

internal sealed class LaboTemplateAccessRowConfiguration : IEntityTypeConfiguration<LaboTemplateAccessRow>
{
    public void Configure(EntityTypeBuilder<LaboTemplateAccessRow> builder)
    {
        builder.ToTable("labo_template_access");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.PrincipalType).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.PrincipalId).HasMaxLength(100);
        builder.Property(x => x.Label).HasMaxLength(200);
        builder.Property(x => x.CreatedBy).HasMaxLength(200);
        // A single row per template and per recipient (two clicks on "Add" make only one).
        builder.HasIndex(x => new { x.TemplateVmId, x.PrincipalType, x.PrincipalId }).IsUnique();
    }
}

internal sealed class LaboExtensionRequestRowConfiguration : IEntityTypeConfiguration<LaboExtensionRequestRow>
{
    public void Configure(EntityTypeBuilder<LaboExtensionRequestRow> builder)
    {
        builder.ToTable("labo_extension_requests");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.EnvironmentId).HasMaxLength(40);
        builder.Property(x => x.EnvironmentName).HasMaxLength(40);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.OwnerName).HasMaxLength(200);
        builder.Property(x => x.RequesterId).HasMaxLength(100);
        builder.Property(x => x.RequesterName).HasMaxLength(200);
        builder.Property(x => x.RequesterEmail).HasMaxLength(200);
        builder.Property(x => x.Reason).HasMaxLength(1000);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Response).HasMaxLength(1000);
        builder.Property(x => x.DecidedBy).HasMaxLength(200);
        builder.Property(x => x.TicketReference).HasMaxLength(100);
        builder.Property(x => x.TicketUrl).HasMaxLength(1000);
        // A single pending request per environment, guaranteed by the database (two simultaneous clicks make only one).
        builder.HasIndex(x => x.EnvironmentId).IsUnique().HasFilter("state = 'Pending'");
        builder.HasIndex(x => new { x.State, x.CreatedAt });
    }
}
