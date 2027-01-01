using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Arming requests of the API tokens: request, answer, duration of the grant.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<TokenArmingRequestRow> TokenArmingRequests => Set<TokenArmingRequestRow>();
}

/// <summary>
///     Arming request of a production datacenter by an API token: targeted actions and VMs (scope of the grant), origin IP,
///     deadline, then the answer (grant until <see cref="GrantedUntil" />, refusal, or deadline passed without an answer).
/// </summary>
internal sealed class TokenArmingRequestRow
{
    public long Id { get; set; }
    public long TokenId { get; set; }
    public required string TokenName { get; set; }
    public required string OwnerId { get; set; }
    public required string OwnerLogin { get; set; }
    public string? OwnerName { get; set; }
    public required string DatacenterId { get; set; }
    public required string DatacenterName { get; set; }

    /// <summary>
    ///     Target: a datacenter (older rows read it that way), a PBS server (<see cref="DatacenterId" /> is then
    ///     the server, armed as on screen) or a client (<see cref="DatacenterId" /> is its datacenter, <see cref="TargetId" /> its code).
    /// </summary>
    public TokenArmingTarget TargetKind { get; set; }

    public string? TargetId { get; set; }

    /// <summary>Name of the PBS server or client, read on demand.</summary>
    public string? TargetName { get; set; }

    /// <summary>Requested actions, separated by commas ("start,migrate").</summary>
    public required string Gestures { get; set; }

    /// <summary>Numbers of the targeted VMs, separated by commas.</summary>
    public required string VmIds { get; set; }

    /// <summary>Names of the VMs read on demand, in the order of <see cref="VmIds" />.</summary>
    public required string VmNames { get; set; }

    public string? TargetNode { get; set; }

    /// <summary>Exact command, or exact call of an MCP tool: the grant covers it alone, once. None for a request made through the API.</summary>
    public string? Content { get; set; }

    /// <summary>Moment when the grant given to an MCP tool was used: it covers nothing anymore.</summary>
    public DateTimeOffset? UsedAt { get; set; }

    /// <summary>Duration of the grant, in minutes (as requested, brought down to the maximum of Settings).</summary>
    public int Minutes { get; set; }

    public string? IpAddress { get; set; }
    public string? OperationNumber { get; set; }
    public TokenArmingState State { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }
    public DateTimeOffset? GrantedUntil { get; set; }
}

internal sealed class TokenArmingRequestRowConfiguration : IEntityTypeConfiguration<TokenArmingRequestRow>
{
    public void Configure(EntityTypeBuilder<TokenArmingRequestRow> builder)
    {
        builder.ToTable("token_arming_requests");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.TokenName).HasMaxLength(64);
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.OwnerLogin).HasMaxLength(256);
        builder.Property(x => x.OwnerName).HasMaxLength(256);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.DatacenterName).HasMaxLength(200);
        builder.Property(x => x.Gestures).HasMaxLength(400);
        builder.Property(x => x.VmIds).HasMaxLength(1100);
        builder.Property(x => x.VmNames).HasMaxLength(6500);
        builder.Property(x => x.TargetNode).HasMaxLength(63);
        builder.Property(x => x.IpAddress).HasMaxLength(64);
        builder.Property(x => x.OperationNumber).HasMaxLength(Entities.Services.OperationNumber.MaxLength);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.DecidedBy).HasMaxLength(256);
        builder.Property(x => x.TargetKind).HasConversion<string>().HasMaxLength(16).HasDefaultValue(TokenArmingTarget.Datacenter).HasSentinel((TokenArmingTarget)(-1));
        builder.Property(x => x.TargetId).HasMaxLength(64);
        builder.Property(x => x.TargetName).HasMaxLength(200);
        // Arming veto: running grants of a token on a datacenter; deadlines of the pending requests.
        builder.HasIndex(x => new { x.TokenId, x.DatacenterId, x.State });
        builder.HasIndex(x => new { x.State, x.ExpiresAt });
    }
}
