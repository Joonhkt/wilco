using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>
///     Operation numbers (docs/numeros.md): wilco counters, one row per month ("2026-10") and one per kind of access point
///     ("endpoint:Pve", number given when a datacenter is added, never reused).
/// </summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<OperationCounterRow> OperationCounters => Set<OperationCounterRow>();
}

/// <summary>Counter: last value given (0: none).</summary>
internal sealed class OperationCounterRow
{
    public required string Key { get; set; }
    public int Value { get; set; }
}

internal sealed class OperationCounterRowConfiguration : IEntityTypeConfiguration<OperationCounterRow>
{
    public void Configure(EntityTypeBuilder<OperationCounterRow> builder)
    {
        builder.ToTable("operation_counters");
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(OperationCounterStore.KeyMaxLength);
    }
}

/// <summary>Atomic increment of a counter (PostgreSQL): the row is created at the first value, locked for the duration of the transaction.</summary>
internal static class OperationCounterStore
{
    public const int KeyMaxLength = 32;

    /// <summary>Counter of the number of the datacenters (or of the PBS servers).</summary>
    public static string EndpointKey(Entities.Models.EndpointKind kind) => "endpoint:" + kind;

    /// <summary>
    ///     Next value of counter <paramref name="key" />: a single "INSERT … ON CONFLICT DO UPDATE … RETURNING" statement, atomic; the
    ///     row stays locked until the end of the current transaction (two simultaneous operations never receive the same number).
    /// </summary>
    public static async Task<int> NextAsync(DbContext db, string key, CancellationToken ct)
    {
        var values = await db.Database.SqlQuery<int>(
                $"""INSERT INTO operation_counters (key, value) VALUES ({key}, 1) ON CONFLICT (key) DO UPDATE SET value = operation_counters.value + 1 RETURNING value AS "Value" """)
            .ToListAsync(ct);
        return values[0];
    }

    /// <summary>
    ///     The counters of the access points reach the numbers already in the table: rows imported from a file keep their number without going
    ///     through <see cref="NextAsync" />. A counter never goes back: the number of a deleted datacenter stays taken.
    /// </summary>
    public static Task CatchUpEndpointsAsync(DbContext db, CancellationToken ct) => db.Database.ExecuteSqlAsync(
        $"""
         INSERT INTO operation_counters (key, value) SELECT 'endpoint:' || kind, MAX(number) FROM endpoints GROUP BY kind ORDER BY kind
         ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value WHERE operation_counters.value < EXCLUDED.value
         """, ct);
}
