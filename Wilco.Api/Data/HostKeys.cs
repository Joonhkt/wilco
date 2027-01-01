using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>
///     SSH fingerprints kept at the first contact that nobody has compared yet: one row per server in the settings table, the same as in the
///     other core, which shares the database. No row, or a row for another fingerprint: confirmed (so are those kept before this rule).
/// </summary>
internal static class HostKeys
{
    /// <summary>Rows of the nodes and of the PBS, all deleted with the maintenance key.</summary>
    public const string Nodes = "systeme.ssh.a-confirmer.";

    /// <summary>Rows of the Docker hosts.</summary>
    public const string Dockers = "systeme.docker.a-confirmer.";

    /// <summary>Row of a node, or of the only "node" of a PBS.</summary>
    public static string Node(string endpointId, string node) => Nodes + TextRules.Sha256Hex($"{endpointId}/{node}");

    /// <summary>Row of a Docker host.</summary>
    public static string Docker(string datacenterId, int vmId) => Dockers + TextRules.Sha256Hex(FormattableString.Invariant($"{datacenterId}/{vmId}"));

    /// <summary>All that waits, to be compared with the fingerprints kept: row, fingerprint.</summary>
    public static Task<Dictionary<string, string>> AllWaitingAsync(this WilcoDbContext db, string rows, CancellationToken ct) =>
        db.AppSettings.AsNoTracking().Where(s => s.Key.StartsWith(rows)).ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, ct);

    /// <summary>This fingerprint still waits for a person.</summary>
    public static Task<bool> IsWaitingAsync(this WilcoDbContext db, string key, string fingerprint, CancellationToken ct) =>
        db.AppSettings.AnyAsync(s => s.Key == key && s.Value == fingerprint, ct);

    /// <summary>A person compared this fingerprint; false if it was not waiting.</summary>
    public static async Task<bool> ConfirmAsync(this WilcoDbContext db, string key, string fingerprint, CancellationToken ct) =>
        await db.AppSettings.Where(s => s.Key == key && s.Value == fingerprint).ExecuteDeleteAsync(ct) > 0;

    /// <summary>
    ///     Docker hosts written by a file since <paramref name="before" />: a person compares again the fingerprint of a host added, or whose fingerprint or
    ///     address is no longer the same. The others stay as they were.
    /// </summary>
    public static async Task AskForChangedDockersAsync(this WilcoDbContext db, IReadOnlyCollection<DockerHostRow> before, TimeProvider time, CancellationToken ct)
    {
        foreach (var host in await db.DockerHosts.AsNoTracking().Where(h => h.HostKey != null).ToListAsync(ct))
            if (!before.Any(b => (b.DatacenterId, b.VmId, b.HostKey, b.Address, b.Port) == (host.DatacenterId, host.VmId, host.HostKey, host.Address, host.Port)))
                await db.UpsertAsync(Docker(host.DatacenterId, host.VmId), host.HostKey!, time, "", ct);
    }

    /// <summary>Forgets what waited for a server that is forgotten.</summary>
    public static Task ForgetAsync(this WilcoDbContext db, string key, CancellationToken ct) =>
        db.AppSettings.Where(s => s.Key == key).ExecuteDeleteAsync(ct);
}
