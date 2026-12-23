using Entities.Models;
using Entities.Validation;

namespace Entities.Services;

/// <summary>Machines of the same environment (null: no environment), in the order of the page.</summary>
public sealed record MachineGroup<T>(ServerEnvironment? Environment, IReadOnlyList<T> Items);

/// <summary>A client to attach to a partner, and the one it leaves (null: no partner).</summary>
public sealed record PartnerMove(string Client, string? From);

/// <summary>Row of the "Sort machines" dialog: the machine, and the environment and role chosen (editable).</summary>
public sealed class ServerRangeRow
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Hint { get; init; } = "";
    public ServerEnvironment? Environment { get; set; }
    public ServerRole? Role { get; set; }
}

/// <summary>
///     Capacity of a server pushed to the portal: disk used and total (QEMU agent), max CPU and max RAM in % over 24 h and over
///     30 days (rrddata "day" and "month", MAX consolidation).
/// </summary>
/// <remarks>Detail curves: max CPU and RAM per half hour over 24 h, per day over 30 days (time of the highest reading of each period).</remarks>
public sealed record ServerCapacity(long? DiskUsed, long? DiskTotal, double? CpuMax24h, double? RamMax24h, double? CpuMax30d, double? RamMax30d,
    IReadOnlyList<UsagePoint>? Day = null, IReadOnlyList<UsagePoint>? Month = null);

/// <summary>Highest reading of a period: time, max CPU and max RAM in % (0..100, one decimal).</summary>
public sealed record UsagePoint(DateTimeOffset Time, double? Cpu, double? Ram);

/// <summary>
///     Pure core of partners and environments: a client belongs to a single partner, machines sorted by
///     environment (Production first), list to sort, default role read from the tags, capacity of a server.
/// </summary>
public static class ClientPartnerRules
{
    /// <summary>Order of the blocks on the page: Production, Test, Staging, then machines without an environment.</summary>
    public static IReadOnlyList<ServerEnvironment> Environments { get; } = [ServerEnvironment.Production, ServerEnvironment.Test, ServerEnvironment.Staging];

    public static IReadOnlyList<ServerRole> Roles { get; } = [ServerRole.Application, ServerRole.Database, ServerRole.Firewall];

    /// <summary>Code of a partner: same format as a client code, refused with its own message ("Partner code").</summary>
    public static string? Validate(PartnerUpsertRequest request) =>
        (ClientValidator.Code(request.Code) is { } code ? code == Resources.Messages.Clients_Validation_Code ? Resources.Messages.Partners_Validation_Code : code : null)
        ?? ClientValidator.Name(request.Name)
        ?? (string.IsNullOrEmpty(request.Pool) ? null : ClientValidator.Pool(request.Pool))
        ?? (string.IsNullOrEmpty(request.Pool) != string.IsNullOrEmpty(request.DatacenterId) ? Resources.Messages.Partners_Validation_Pool : null);

    /// <summary>
    ///     Deletion of a partner refused (the message) as long as a client is attached to it (how many) or a directory group is
    ///     linked to it; null: can be deleted.
    /// </summary>
    public static string? DeleteBlock(string name, int clients, int groups) =>
        clients == 1 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Resources.Messages.Partners_Error_HasClient, name)
        : clients > 1 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Resources.Messages.Partners_Error_HasClients, name, clients)
        : groups > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Resources.Messages.Partners_Error_HasGroups, name)
        : null;

    /// <summary>Destructive action: the partner's CODE retyped (shared rule <see cref="ConfirmNameRules" />, the same as on screen).</summary>
    public static bool DeleteConfirmed(string code, string? typed) => ConfirmNameRules.Matches(typed, code);

    /// <summary>
    ///     Clients to attach to <paramref name="partner" />: each one once, without those already there; a client of another partner leaves
    ///     it (only one partner at a time).
    /// </summary>
    public static IReadOnlyList<PartnerMove> Attach(IReadOnlyDictionary<string, string> current, string partner, IEnumerable<string> clients) =>
    [
        .. clients.Distinct(StringComparer.Ordinal)
            .Where(c => !string.Equals(current.GetValueOrDefault(c), partner, StringComparison.Ordinal))
            .Select(c => new PartnerMove(c, current.GetValueOrDefault(c)))
    ];

    /// <summary>
    ///     Blocks of the Machines section: one per environment present (Production, Test, Staging), then "no environment". No machine
    ///     sorted: a single block without an environment (today's grid).
    /// </summary>
    public static IReadOnlyList<MachineGroup<T>> Groups<T>(IReadOnlyList<T> items, Func<T, ServerEnvironment?> environment)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(environment);
        var groups = new List<MachineGroup<T>>();
        foreach (var env in Environments)
        {
            var inside = items.Where(i => environment(i) == env).ToList();
            if (inside.Count > 0)
                groups.Add(new MachineGroup<T>(env, inside));
        }

        var unranged = items.Where(i => environment(i) is null).ToList();
        if (unranged.Count > 0)
            groups.Add(new MachineGroup<T>(null, unranged));
        return groups;
    }

    /// <summary>
    ///     Block headers shown (with their "Change the environment" pencil) as soon as one machine is sorted, even in a single block;
    ///     none sorted: today's grid, the "Sort" alert is enough.
    /// </summary>
    public static bool ShowHeaders<T>(IReadOnlyList<MachineGroup<T>> groups) => groups.Count > 1 || groups.Any(g => g.Environment is not null);

    /// <summary>Machines to sort ("Sort" alert): those without an environment.</summary>
    public static IReadOnlyList<T> ToRange<T>(IEnumerable<T> items, Func<T, ServerEnvironment?> environment) =>
        [.. items.Where(i => environment(i) is null)];

    /// <summary>
    ///     Fresh rows of the "Sort" dialog: the machine of the pencil first (<paramref name="first" />), then those without an environment
    ///     (the alert), then the others, by name.
    /// </summary>
    public static List<ServerRangeRow> RangeRows(IEnumerable<ServerRangeRow> machines, int? first = null) =>
    [
        .. machines.OrderBy(r => r.VmId == first ? 0 : 1).ThenBy(r => r.Environment is null ? 0 : 1).ThenBy(r => r.Name, StringComparer.Ordinal)
    ];

    /// <summary>"All in Production": only machines without an environment get it, an environment already chosen (Test…) is never overwritten.</summary>
    public static void ProductionForUnset(IEnumerable<ServerRangeRow> rows)
    {
        foreach (var row in rows.Where(r => r.Environment is null))
            row.Environment = ServerEnvironment.Production;
    }

    /// <summary>What "Sort" saves: one row per machine, with the choice as it is on screen.</summary>
    public static ServerClassesRequest RangeRequest(IEnumerable<ServerRangeRow> rows) =>
        new() { Items = [.. rows.Select(r => new ServerClassItem { VmId = r.VmId, Environment = r.Environment, Role = r.Role })] };

    /// <summary>Readable environment (detail of the "Machines arranged" audit).</summary>
    public static string EnvironmentLabel(ServerEnvironment? environment) => environment switch
    {
        ServerEnvironment.Production => Resources.Messages.ServerEnvironment_Production,
        ServerEnvironment.Test => Resources.Messages.ServerEnvironment_Test,
        ServerEnvironment.Staging => Resources.Messages.ServerEnvironment_Staging,
        _ => "-"
    };

    /// <summary>Readable role (detail of the "Machines arranged" audit).</summary>
    public static string RoleLabel(ServerRole? role) => role switch
    {
        ServerRole.Application => Resources.Messages.ServerRole_Application,
        ServerRole.Database => Resources.Messages.ServerRole_Database,
        ServerRole.Firewall => Resources.Messages.ServerRole_Firewall,
        _ => "-"
    };

    /// <summary>
    ///     Readable placement of a machine (detail of the "Machines arranged" audit): "Production/Application", or only the part chosen
    ///     ("Production"), never "Production/-", which the client's history shortened to "Production/".
    /// </summary>
    public static string ClassLabel(ServerEnvironment? environment, ServerRole? role) => (environment, role) switch
    {
        (_, null) => EnvironmentLabel(environment),
        (null, _) => RoleLabel(role),
        _ => $"{EnvironmentLabel(environment)}/{RoleLabel(role)}"
    };

    /// <summary>Role read from the tags ("Application", "MariaDB", "PostgreSQL") when none is saved.</summary>
    public static ServerRole? DefaultRole(string? tagRole) => tagRole switch
    {
        ClientRules.ApplicationRole => ServerRole.Application,
        ClientOperatorRules.DatabaseRole or ClientOperatorRules.PostgresRole => ServerRole.Database,
        _ => null
    };

    public static ServerRole? Role(ServerRole? stored, string? tagRole) => stored ?? DefaultRole(tagRole);

    /// <summary>
    ///     Clients of a partner: its links to a record still in the registry, by code (a removed record does not leave behind a link
    ///     counted in the list and when blocking the deletion, yet absent from the page).
    /// </summary>
    public static IReadOnlyList<string> Members(string partner, IEnumerable<(string Client, string Partner)> links, IReadOnlySet<string> registry) =>
    [
        .. links.Where(l => string.Equals(l.Partner, partner, StringComparison.Ordinal) && registry.Contains(l.Client)).Select(l => l.Client)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
    ];

    /// <summary>
    ///     Servers of a partner (its clients' and its own) counted once each, by datacenter and VM number: two clients on the same
    ///     pool, or the partner's pool being the same as a client's, no longer double the count.
    /// </summary>
    public static (int Total, IReadOnlyDictionary<ServerEnvironment, int> ByEnvironment) Totals(
        IEnumerable<(string DatacenterId, int VmId, ServerEnvironment? Environment)> servers)
    {
        var unique = servers.DistinctBy(s => (s.DatacenterId, s.VmId)).ToList();
        return (unique.Count, Count(unique.Select(s => s.Environment)));
    }

    /// <summary>Count of servers per environment (without an environment: not counted).</summary>
    public static IReadOnlyDictionary<ServerEnvironment, int> Count(IEnumerable<ServerEnvironment?> environments)
    {
        var all = environments.ToList();
        return Environments.ToDictionary(e => e, e => all.Count(x => x == e));
    }

    /// <summary>
    ///     Capacity of a server: disks from the agent (sum, nothing without a reading), CPU and RAM maxima in % (0..100, one decimal) for the last
    ///     24 h from <paramref name="day" /> and for the last 30 days from <paramref name="month" />; RAM without a known capacity: null.
    /// </summary>
    public static ServerCapacity Capacity(IReadOnlyList<RrdPoint> day, IReadOnlyList<RrdPoint> month, long memTotal, DateTimeOffset now,
        IEnumerable<ClientDiskDto> disks)
    {
        var (cpu24, ram24) = UsagePeak.OfGuest(day, memTotal, now.AddHours(-24));
        var (cpu30, ram30) = UsagePeak.OfGuest(month, memTotal, now.AddDays(-30));
        var held = disks.Where(d => d.TotalBytes > 0).ToList();
        return new ServerCapacity(held.Count == 0 ? null : held.Sum(d => d.UsedBytes), held.Count == 0 ? null : held.Sum(d => d.TotalBytes),
            Percent(cpu24), Percent(ram24), Percent(cpu30), Percent(ram30),
            Series(day, memTotal, now.AddHours(-24), TimeSpan.FromMinutes(30)), Series(month, memTotal, now.AddDays(-30), TimeSpan.FromDays(1)));
    }

    /// <summary>
    ///     Bounded curve: one point per period of <paramref name="step" /> since <paramref name="since" /> (at most duration / step), the max CPU and
    ///     max RAM of the period, at the time of the highest reading; period without a readable reading: absent (never 0%).
    /// </summary>
    public static IReadOnlyList<UsagePoint> Series(IEnumerable<RrdPoint> points, long memTotal, DateTimeOffset since, TimeSpan step)
    {
        ArgumentNullException.ThrowIfNull(points);
        double? Ram(RrdPoint p) => memTotal > 0 && p.MemUsed is { } m && !double.IsNaN(m) ? m / memTotal : null;
        double? Cpu(RrdPoint p) => p.Cpu is { } c && !double.IsNaN(c) ? c : null;
        return
        [
            .. points.Where(p => p.Time >= since && (Cpu(p) is not null || Ram(p) is not null))
                .GroupBy(p => (long)((p.Time - since) / step))
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var peak = g.OrderByDescending(p => Math.Max(Cpu(p) ?? 0, Ram(p) ?? 0)).ThenBy(p => p.Time).First();
                    return new UsagePoint(peak.Time, Percent(g.Max(Cpu)), Percent(g.Max(Ram)));
                })
        ];
    }

    private static double? Percent(double? fraction) => fraction is { } f ? Math.Round(Math.Clamp(f, 0, 1) * 100, 1) : null;
}
