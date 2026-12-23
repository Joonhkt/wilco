using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Object groups (Permissions › Objects): inventory objects and other groups, given with a role ("group"
///     scope) or to an API/MCP key. The default groups of the datacenters are not saved: they are computed.
/// </summary>
public sealed partial class WilcoDbContext
{
    /// <summary>Lock of the object group writes (pg_advisory_xact_lock): two edits never close a loop together.</summary>
    internal const long ObjectGroupsLock = 0x5743_4F42_4A47_5250;

    internal DbSet<ObjectGroupRow> ObjectGroups => Set<ObjectGroupRow>();
    internal DbSet<ObjectGroupMemberRow> ObjectGroupMembers => Set<ObjectGroupMemberRow>();
}

internal sealed class ObjectGroupRow
{
    /// <summary>"N" GUID; never "dc:…" (default groups).</summary>
    public required string Id { get; set; }

    public required string Name { get; set; }
    public string Description { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>An object of a group: its nature, its identifier (that of the scope) and its label when added.</summary>
internal sealed class ObjectGroupMemberRow
{
    public required string GroupId { get; set; }
    public ObjectMemberType Type { get; set; }
    public required string MemberId { get; set; }
    public string? Label { get; set; }
}

internal sealed class ObjectGroupRowConfiguration : IEntityTypeConfiguration<ObjectGroupRow>
{
    public void Configure(EntityTypeBuilder<ObjectGroupRow> builder)
    {
        builder.ToTable("object_groups");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(36);
        builder.Property(x => x.Name).HasMaxLength(60);
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.CreatedBy).HasMaxLength(256);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
        builder.HasIndex(x => x.Name).IsUnique();
    }
}

internal sealed class ObjectGroupMemberRowConfiguration : IEntityTypeConfiguration<ObjectGroupMemberRow>
{
    public void Configure(EntityTypeBuilder<ObjectGroupMemberRow> builder)
    {
        builder.ToTable("object_group_members");
        builder.HasKey(x => new { x.GroupId, x.Type, x.MemberId });
        builder.Property(x => x.GroupId).HasMaxLength(36);
        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(24);
        builder.Property(x => x.MemberId).HasMaxLength(200);
        builder.Property(x => x.Label).HasMaxLength(200);
        builder.HasOne<ObjectGroupRow>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
        // "Where is it used?" and removal of a group from its parents.
        builder.HasIndex(x => new { x.Type, x.MemberId });
    }
}
