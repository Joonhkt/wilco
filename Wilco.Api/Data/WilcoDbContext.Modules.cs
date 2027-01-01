using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>The modules of contract 3 that the core knows, the invited ones included. Their certificates are in <c>modules.json</c>.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<ModuleRow> Modules => Set<ModuleRow>();

    internal DbSet<ModulePlaceRow> ModulePlaces => Set<ModulePlaceRow>();

    internal DbSet<ModuleScopeRow> ModuleScopes => Set<ModuleScopeRow>();
}

/// <summary><see cref="Invitation" />, and the texts from <see cref="Places" /> to <see cref="Floors" />, are JSON, with the names of the contract.</summary>
internal sealed class ModuleRow
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Picked { get; init; }
    public required string Server { get; init; }
    public string? DockerPlace { get; init; }
    public string? Invitation { get; init; }
    public required string Product { get; init; }
    public required string Maker { get; init; }
    public required string Version { get; init; }
    public required string Places { get; init; }
    public required string Functions { get; init; }
    public required string Accepted { get; init; }
    public required string Refused { get; init; }

    /// <summary>Strictest kind and root ever accepted for each name.</summary>
    public required string Floors { get; init; }

    public DateTimeOffset? LastContact { get; init; }
    public string? LastError { get; init; }
}

internal sealed class ModuleRowConfiguration : IEntityTypeConfiguration<ModuleRow>
{
    public void Configure(EntityTypeBuilder<ModuleRow> builder)
    {
        builder.ToTable("modules");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(80);
        builder.Property(x => x.Picked).HasMaxLength(64);
        builder.Property(x => x.Server).HasMaxLength(80);
        builder.Property(x => x.DockerPlace).HasMaxLength(64);
        builder.Property(x => x.Product).HasMaxLength(64);
        builder.Property(x => x.Maker).HasMaxLength(80);
        builder.Property(x => x.Version).HasMaxLength(80);
        builder.Property(x => x.LastError).HasMaxLength(500);
    }
}

/// <summary>Which place of a module serves a server that wilco knows: see <see cref="LinkedModules.ModulePlaces" />.</summary>
internal sealed class ModulePlaceRow
{
    /// <summary>Product: <c>pbs</c>, <c>docker</c>…</summary>
    public required string Kind { get; init; }

    /// <summary>Identifier of the server.</summary>
    public required string Record { get; init; }

    public required string Module { get; init; }
    public required string Place { get; init; }
}

internal sealed class ModulePlaceRowConfiguration : IEntityTypeConfiguration<ModulePlaceRow>
{
    public void Configure(EntityTypeBuilder<ModulePlaceRow> builder)
    {
        builder.ToTable("module_places");
        builder.HasKey(x => new { x.Kind, x.Record });
        builder.Property(x => x.Kind).HasMaxLength(32);
        builder.Property(x => x.Record).HasMaxLength(128);
        builder.Property(x => x.Module).HasMaxLength(64);
        builder.Property(x => x.Place).HasMaxLength(64);
        builder.HasIndex(x => new { x.Module, x.Place }).IsUnique();
    }
}

/// <summary>What was signed in advance for the changes of a job through a module. Kept for the other core: it opens nothing here.</summary>
internal sealed class ModuleScopeRow
{
    public required string Scope { get; init; }
    public required string Owner { get; init; }
    public required string Module { get; init; }
    public required string Person { get; init; }
    public required string Job { get; init; }
    public required string Proof { get; init; }
    public DateTimeOffset Ends { get; init; }
    public bool Revoked { get; init; }
}

internal sealed class ModuleScopeRowConfiguration : IEntityTypeConfiguration<ModuleScopeRow>
{
    public void Configure(EntityTypeBuilder<ModuleScopeRow> builder)
    {
        builder.ToTable("module_scopes");
        builder.HasKey(x => x.Scope);
        builder.Property(x => x.Scope).HasMaxLength(64);
        builder.Property(x => x.Owner).HasMaxLength(128);
        builder.Property(x => x.Module).HasMaxLength(64);
        builder.Property(x => x.Person).HasMaxLength(128);
        builder.Property(x => x.Job).HasMaxLength(128);
    }
}
