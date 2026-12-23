using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Links between services: seen in the VMs, in Docker and by the firewalls; forgotten beyond the delay of Settings.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<GuestLinkRow> GuestLinks => Set<GuestLinkRow>();
}

/// <summary>
///     A link seen: client and server (address, or "internet"; container, empty for the VM), port, source and firewall that saw it; base and
///     port before NAT at the last pass; first and last time.
/// </summary>
internal sealed class GuestLinkRow
{
    public long Id { get; set; }
    public required string FromAddress { get; set; }
    public string FromContainer { get; set; } = "";
    public required string ToAddress { get; set; }
    public string ToContainer { get; set; } = "";
    public int Port { get; set; }
    public LinkSource Source { get; set; }
    public string SourceName { get; set; } = "";
    public string? Database { get; set; }
    public int? NatPort { get; set; }
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
}

internal sealed class GuestLinkRowConfiguration : IEntityTypeConfiguration<GuestLinkRow>
{
    public void Configure(EntityTypeBuilder<GuestLinkRow> builder)
    {
        builder.ToTable("guest_links");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.FromAddress).HasMaxLength(64);
        builder.Property(x => x.FromContainer).HasMaxLength(128);
        builder.Property(x => x.ToAddress).HasMaxLength(64);
        builder.Property(x => x.ToContainer).HasMaxLength(128);
        builder.Property(x => x.SourceName).HasMaxLength(128);
        builder.Property(x => x.Database).HasMaxLength(128);
        builder.HasIndex(x => new { x.FromAddress, x.FromContainer, x.ToAddress, x.ToContainer, x.Port, x.Source, x.SourceName }).IsUnique();
        builder.HasIndex(x => x.LastSeen);
    }
}

/// <summary>Links between services kept in the database.</summary>
public interface IGuestLinkRepository
{
    /// <summary>Notes the links seen now (first time kept, base and NAT updated); forgets those not seen again for <paramref name="keep" />.</summary>
    Task RecordAsync(IReadOnlyCollection<LinkObservation> seen, DateTimeOffset now, TimeSpan keep, CancellationToken ct);

    /// <summary>Links seen since <paramref name="since" />.</summary>
    Task<IReadOnlyList<(LinkObservation Link, DateTimeOffset LastSeen)>> GetAsync(DateTimeOffset since, CancellationToken ct);
}

internal sealed class GuestLinkRepository(IDbContextFactory<WilcoDbContext> contexts) : IGuestLinkRepository
{
    // The nodes are read in parallel: a same link may be seen from both sides at the same time (unique index).
    private static readonly SemaphoreSlim _Writing = new(1, 1);

    public async Task RecordAsync(IReadOnlyCollection<LinkObservation> seen, DateTimeOffset now, TimeSpan keep, CancellationToken ct)
    {
        await _Writing.WaitAsync(ct);
        try
        {
            await WriteAsync(seen, now, keep, ct);
        }
        finally
        {
            _Writing.Release();
        }
    }

    private async Task WriteAsync(IReadOnlyCollection<LinkObservation> seen, DateTimeOffset now, TimeSpan keep, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Forgotten first: an expired link seen again now is recreated, never updated after its deletion.
        var before = now - keep;
        await db.GuestLinks.Where(r => r.LastSeen < before).ExecuteDeleteAsync(ct);
        if (seen.Count == 0)
            return;
        var addresses = seen.SelectMany(l => new[] { l.FromAddress, l.ToAddress }).Distinct().ToList();
        var rows = (await db.GuestLinks.Where(r => addresses.Contains(r.FromAddress) && addresses.Contains(r.ToAddress)).ToListAsync(ct))
            .ToDictionary(Key);
        foreach (var link in seen.Distinct())
        {
            var key = (link.FromAddress, link.FromContainer, link.ToAddress, link.ToContainer, link.Port, link.Source, link.SourceName);
            if (!rows.TryGetValue(key, out var row))
            {
                row = new GuestLinkRow
                {
                    FromAddress = link.FromAddress, FromContainer = link.FromContainer, ToAddress = link.ToAddress, ToContainer = link.ToContainer,
                    Port = link.Port, Source = link.Source, SourceName = link.SourceName, FirstSeen = now
                };
                db.GuestLinks.Add(row);
                rows[key] = row;
            }

            row.LastSeen = now;
            row.Database = link.Database ?? row.Database;
            row.NatPort = link.NatPort;
        }

        await db.SaveChangesAsync(ct);
    }

    private static (string, string, string, string, int, LinkSource, string) Key(GuestLinkRow r) =>
        (r.FromAddress, r.FromContainer, r.ToAddress, r.ToContainer, r.Port, r.Source, r.SourceName);

    public async Task<IReadOnlyList<(LinkObservation Link, DateTimeOffset LastSeen)>> GetAsync(DateTimeOffset since, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.GuestLinks.AsNoTracking().Where(r => r.LastSeen >= since).ToListAsync(ct);
        return
        [
            .. rows.Select(r => (new LinkObservation(r.FromAddress, r.FromContainer, r.ToAddress, r.ToContainer, r.Port, r.Source, r.SourceName, r.Database,
                r.NatPort), r.LastSeen))
        ];
    }
}
