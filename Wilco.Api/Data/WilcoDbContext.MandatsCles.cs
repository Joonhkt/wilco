using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Mandates of the API/MCP keys: actions × object group × N days.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ApiTokenMandateRow> ApiTokenMandates => Set<ApiTokenMandateRow>();
}

/// <summary>
///     Mandate of a key: what it can do on its own on an object group until <see cref="EndsAt" />, given with the code by the person who
///     owns the key. Removed (<see cref="RevokedAt" />) or lapsed (<see cref="Fall" />): never valid again, kept for history.
/// </summary>
internal sealed class ApiTokenMandateRow
{
    public long Id { get; set; }
    public long TokenId { get; set; }

    /// <summary>Actions separated by commas ("start,stop").</summary>
    public required string Gestures { get; set; }

    public required string GroupId { get; set; }

    /// <summary>Name of the group at the time of the mandate (the group may be renamed or deleted).</summary>
    public required string GroupName { get; set; }

    /// <summary>Person who gave it (identifier) and their address.</summary>
    public required string GiverId { get; set; }

    public required string GiverLogin { get; set; }

    /// <summary>What was used to compute the rights of the person who gave it (JSON of <c>AccessInputs</c>): read again at each use.</summary>
    public string? GiverAccessJson { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>Who removed it, or why it lapsed (the system).</summary>
    public string? RevokedBy { get; set; }

    /// <summary>Given knowing that it touches a production (code typed, or none asked for by the settings). False for a mandate given before this column.</summary>
    public bool Signed { get; set; }

    public ApiTokenMandateFall? Fall { get; set; }

    /// <summary>Missing action (or "arming") of a lapsed mandate.</summary>
    public string? FallWhat { get; set; }

    public int Uses { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }

    /// <summary>"ends in N days" reminder sent (only once).</summary>
    public DateTimeOffset? RemindedAt { get; set; }
}

internal sealed class ApiTokenMandateRowConfiguration : IEntityTypeConfiguration<ApiTokenMandateRow>
{
    public void Configure(EntityTypeBuilder<ApiTokenMandateRow> builder)
    {
        builder.ToTable("api_token_mandates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Gestures).HasMaxLength(2000);
        builder.Property(x => x.GroupId).HasMaxLength(100);
        builder.Property(x => x.GroupName).HasMaxLength(256);
        builder.Property(x => x.GiverId).HasMaxLength(100);
        builder.Property(x => x.GiverLogin).HasMaxLength(256);
        builder.Property(x => x.RevokedBy).HasMaxLength(256);
        builder.Property(x => x.GiverAccessJson).HasMaxLength(8000);
        builder.Property(x => x.FallWhat).HasMaxLength(64);
        builder.Property(x => x.Fall).HasConversion<int?>();
        builder.HasIndex(x => x.TokenId);
    }
}
