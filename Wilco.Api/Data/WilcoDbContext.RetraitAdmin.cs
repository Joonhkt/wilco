using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Removals of an admin role pending another admin, and personal links sent by mail.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<AdminRevocationRow> AdminRevocations => Set<AdminRevocationRow>();
    internal DbSet<AdminRevocationLinkRow> AdminRevocationLinks => Set<AdminRevocationLinkRow>();
}

/// <summary>
///     Removal request: the targeted assignment (copied for display and audit), who requests it, the deadline, then the decision. Also
///     any action that takes admin away from someone (<see cref="Gesture" />): its target (account, group or role in Principal*/Profile),
///     the action to replay on confirmation (<see cref="Payload" />, JSON) and who loses admin.
/// </summary>
internal sealed class AdminRevocationRow
{
    public required string Id { get; set; }
    public long AssignmentId { get; set; }
    public AdminGesture Gesture { get; set; }
    public string? Payload { get; set; }
    public string? LoserNames { get; set; }

    /// <summary>Who receives admin if the action is confirmed.</summary>
    public string? GainerNames { get; set; }
    public PrincipalType PrincipalType { get; set; }
    public required string PrincipalId { get; set; }
    public required string PrincipalName { get; set; }
    public required string Profile { get; set; }
    public ScopeType ScopeType { get; set; }
    public string? ScopeId { get; set; }
    public string? ScopeLabel { get; set; }
    public required string RequestedById { get; set; }
    public required string RequestedByName { get; set; }

    /// <summary>Requested from a break-glass session.</summary>
    public bool FromBreakGlass { get; set; }

    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public AdminRevocationStatus Status { get; set; }
    public string? DecidedById { get; set; }
    public string? DecidedByName { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

/// <summary>Personal link of an admin for a request: only the hash of the token is kept; single use.</summary>
internal sealed class AdminRevocationLinkRow
{
    public long Id { get; set; }
    public required string RequestId { get; set; }
    public required string AdminId { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

internal sealed class AdminRevocationRowConfiguration : IEntityTypeConfiguration<AdminRevocationRow>
{
    public void Configure(EntityTypeBuilder<AdminRevocationRow> builder)
    {
        builder.ToTable("admin_revocations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(32);
        builder.Property(x => x.Gesture).HasConversion<string>().HasMaxLength(24);
        builder.Property(x => x.LoserNames).HasMaxLength(1000);
        builder.Property(x => x.GainerNames).HasMaxLength(1000);
        builder.Property(x => x.PrincipalType).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.PrincipalId).HasMaxLength(200);
        builder.Property(x => x.PrincipalName).HasMaxLength(256);
        builder.Property(x => x.Profile).HasMaxLength(64);
        builder.Property(x => x.ScopeType).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.ScopeId).HasMaxLength(200);
        builder.Property(x => x.ScopeLabel).HasMaxLength(256);
        builder.Property(x => x.RequestedById).HasMaxLength(200);
        builder.Property(x => x.RequestedByName).HasMaxLength(256);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.DecidedById).HasMaxLength(200);
        builder.Property(x => x.DecidedByName).HasMaxLength(256);
        builder.HasIndex(x => new { x.Status, x.ExpiresAt });
        builder.HasIndex(x => x.AssignmentId);
    }
}

internal sealed class AdminRevocationLinkRowConfiguration : IEntityTypeConfiguration<AdminRevocationLinkRow>
{
    public void Configure(EntityTypeBuilder<AdminRevocationLinkRow> builder)
    {
        builder.ToTable("admin_revocation_links");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.RequestId).HasMaxLength(32);
        builder.Property(x => x.AdminId).HasMaxLength(200);
        builder.Property(x => x.TokenHash).HasMaxLength(64);
        builder.HasIndex(x => x.TokenHash).IsUnique();
        builder.HasIndex(x => x.RequestId);
    }
}
