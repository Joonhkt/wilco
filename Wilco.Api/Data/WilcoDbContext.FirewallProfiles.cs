using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Firewall profiles (Tools › Firewall profiles) and the targets that received them.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<FirewallProfileRow> FirewallProfiles => Set<FirewallProfileRow>();
    internal DbSet<FirewallProfileApplicationRow> FirewallProfileApplications => Set<FirewallProfileApplicationRow>();
}

/// <summary>
///     A profile: its stable key (marker <c>[wilco-profil:clé]</c> of the applied rules, merge key of the export), its name, its policies
///     (null: "Do not change"), its rules and variables in JSON, its version (+1 at each change). Shipped templates carry
///     <see cref="BuiltinKey" />; once deleted, they only come back through "Restore templates".
/// </summary>
internal sealed class FirewallProfileRow
{
    public required string Key { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public string? BuiltinKey { get; set; }
    public int Version { get; set; } = 1;
    public string? PolicyIn { get; set; }
    public string? PolicyOut { get; set; }
    public bool EnableFirewall { get; set; }
    public string RulesJson { get; set; } = "[]";
    public string VariablesJson { get; set; } = "[]";
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>
///     A profile applied to a target (VM, node, datacenter): applied version and answers given, for the automatic update when the
///     profile changes. The truth stays in Proxmox (marked rules); a row is only written after a successful application.
/// </summary>
internal sealed class FirewallProfileApplicationRow
{
    /// <summary>"identifiant de la cible|clé du profil".</summary>
    public required string Id { get; set; }

    public required string TargetId { get; set; }

    /// <summary>Name of <see cref="Entities.Models.FirewallTargetKind" />.</summary>
    public required string TargetKind { get; set; }

    public required string DatacenterId { get; set; }
    public int? VmId { get; set; }
    public string? Node { get; set; }
    public required string ProfileKey { get; set; }
    public int AppliedVersion { get; set; }
    public string ValuesJson { get; set; } = "{}";
    public DateTimeOffset AppliedAt { get; set; }
    public string AppliedBy { get; set; } = "";
}

internal sealed class FirewallProfileRowConfiguration : IEntityTypeConfiguration<FirewallProfileRow>
{
    public void Configure(EntityTypeBuilder<FirewallProfileRow> builder)
    {
        builder.ToTable("firewall_profiles");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(40);
        builder.Property(x => x.Name).HasMaxLength(64);
        builder.Property(x => x.Description).HasMaxLength(256);
        builder.Property(x => x.BuiltinKey).HasMaxLength(40);
        builder.Property(x => x.PolicyIn).HasMaxLength(8);
        builder.Property(x => x.PolicyOut).HasMaxLength(8);
        builder.Property(x => x.RulesJson).HasMaxLength(64000);
        builder.Property(x => x.VariablesJson).HasMaxLength(8000);
        builder.Property(x => x.UpdatedBy).HasMaxLength(256);
    }
}

internal sealed class FirewallProfileApplicationRowConfiguration : IEntityTypeConfiguration<FirewallProfileApplicationRow>
{
    public void Configure(EntityTypeBuilder<FirewallProfileApplicationRow> builder)
    {
        builder.ToTable("firewall_profile_applications");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(200);
        builder.Property(x => x.TargetId).HasMaxLength(160);
        builder.Property(x => x.TargetKind).HasMaxLength(16);
        builder.Property(x => x.DatacenterId).HasMaxLength(64);
        builder.Property(x => x.Node).HasMaxLength(64);
        builder.Property(x => x.ProfileKey).HasMaxLength(40);
        builder.Property(x => x.ValuesJson).HasMaxLength(4000);
        builder.Property(x => x.AppliedBy).HasMaxLength(256);
        builder.HasIndex(x => x.ProfileKey);
    }
}
