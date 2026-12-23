using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>Client datacenter as seen by the import from Semaphore.</summary>
/// <param name="Datacenter">Datacenter.</param>
/// <param name="Pools">Its pools (Proxmox list and pools carried by its VMs) and their VM count, templates excluded (<see cref="ClientImportRules.PoolCounts" />).</param>
/// <param name="Excluded">Pools excluded in addition to "labo" (configured Lab pool on this datacenter).</param>
public sealed record ClientImportDatacenter(DatacenterRef Datacenter, IReadOnlyDictionary<string, int> Pools, IReadOnlyCollection<string> Excluded);

/// <summary>
///     Pure core of importing clients into the registry: pools of a datacenter (Proxmox list and pools carried by the VMs), import from
///     Semaphore environments (one row per environment, outcome and reason in plain words), help for an empty preview, summary of skipped rows.
/// </summary>
public static class ClientImportRules
{
    /// <summary>Variable of a Semaphore environment that carries the client pool.</summary>
    public const string PoolVariable = "pool";

    /// <summary>Variable of a Semaphore environment that names the client's datacenter (when there are several client datacenters).</summary>
    public const string DatacenterVariable = "datacenter";

    /// <summary>
    ///     Pools of a datacenter and their VM count (templates excluded): those of the Proxmox list, plus those carried by the VMs (a token
    ///     without Pool.Audit reads an empty list, but each VM still tells its pool).
    /// </summary>
    public static Dictionary<string, int> PoolCounts(IEnumerable<string> pools, IEnumerable<GuestSummary> guests)
    {
        var counts = pools.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal).ToDictionary(p => p, _ => 0, StringComparer.Ordinal);
        foreach (var guest in guests.Where(g => !string.IsNullOrWhiteSpace(g.Pool)))
            counts[guest.Pool!] = counts.GetValueOrDefault(guest.Pool!) + (guest.IsTemplate ? 0 : 1);
        return counts;
    }

    /// <summary>
    ///     Preview of the import from Semaphore: one row per environment (except those starting with "."), by name. Code = <c>client_code</c>,
    ///     otherwise the name of the environment (in lowercase); company name = <c>client_name</c>, otherwise the name; pool = <c>pool</c>,
    ///     otherwise the code, written as on Proxmox (same name, otherwise the only one that differs just by case); datacenter = the one named by
    ///     <c>datacenter</c> among the client datacenters, without the variable the only client datacenter, otherwise the only one that has this
    ///     pool; version = <c>app_version</c>.
    ///     Outcome, in this order: already in the registry (environment already attached), code invalid or reserved, pool invalid, datacenter
    ///     unknown (named outside the client datacenters, or impossible to deduce), lab, already in the registry (same code, or same pool of the
    ///     same datacenter), duplicate (code or pool of a previous row), pool missing from the datacenter (the record is created anyway, to be
    ///     completed), new.
    /// </summary>
    /// <param name="environments">Environments of the default Semaphore project.</param>
    /// <param name="datacenters">Client datacenters.</param>
    /// <param name="known">Registry records.</param>
    /// <param name="versionVariable">Version variable (setting); empty: the default one.</param>
    public static IReadOnlyList<ClientImportItemDto> SemaphorePreview(IEnumerable<SemaphoreEnvironmentDto> environments,
        IReadOnlyList<ClientImportDatacenter> datacenters, IReadOnlyCollection<ClientDto> known, string? versionVariable = null)
    {
        if (datacenters.Count == 0)
            return [];
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var pools = new HashSet<(string Datacenter, string Pool)>();
        var items = new List<ClientImportItemDto>();
        foreach (var environment in environments.Where(e => !e.Name.TrimStart().StartsWith('.'))
                     .OrderBy(e => e.Name.Trim(), StringComparer.CurrentCultureIgnoreCase).ThenBy(e => e.Id))
        {
            var json = environment.ExtraVarsJson;
            var name = environment.Name.Trim();
            var code = (Text(json, ClientRules.CodeVariable) ?? name).ToLowerInvariant();
            var wanted = Text(json, PoolVariable) ?? code;
            var named = Text(json, DatacenterVariable);
            var site = Pick(datacenters, named, wanted);
            var pool = site is null ? wanted : ResolvePool(site.Pools, wanted) ?? wanted;
            var dc = site?.Datacenter.Id ?? "";
            var (status, reason) =
                known.Any(k => k.SemaphoreEnvironmentId == environment.Id) ? (ClientImportStatus.Known, Messages.ClientImport_Reason_Known)
                : CodeProblem(code) is { } problem ? problem
                : ClientValidator.Pool(pool) is not null ? (ClientImportStatus.Invalid, Messages.ClientImport_Reason_InvalidPool)
                : site is null ? (ClientImportStatus.Invalid, Messages.ClientImport_Reason_UnknownDatacenter)
                : ClientRules.IsExcludedPool(pool, site.Excluded) ? (ClientImportStatus.Excluded, Messages.ClientImport_Reason_Excluded)
                : known.Any(k => k.Code == code || (k.DatacenterId == dc && string.Equals(k.Pool, pool, StringComparison.Ordinal)))
                    ? (ClientImportStatus.Known, Messages.ClientImport_Reason_Known)
                : codes.Contains(code) || pools.Contains((dc, pool)) ? (ClientImportStatus.Invalid, Messages.ClientImport_Reason_Duplicate)
                : site.Pools.ContainsKey(pool) ? (ClientImportStatus.New, Messages.ClientImport_Reason_New)
                : (ClientImportStatus.PoolMissing, Messages.ClientImport_Reason_PoolMissing);
            if (status is ClientImportStatus.New or ClientImportStatus.PoolMissing)
            {
                codes.Add(code);
                pools.Add((dc, pool));
            }

            items.Add(new ClientImportItemDto
            {
                Pool = pool, Code = code, Name = ClientRules.NameOf(Text(json, ClientEnvironmentSync.NameVariable) ?? name, code),
                VmCount = site?.Pools.GetValueOrDefault(pool) ?? 0, Status = status, Reason = reason, DatacenterId = dc,
                DatacenterName = site?.Datacenter.Name ?? named, SemaphoreEnvironmentId = environment.Id, SemaphoreEnvironmentName = name,
                AppVersion = ClientRules.VersionOf(json, versionVariable)
            });
        }

        return items;
    }

    /// <summary>Unusable code: "reserved code" (segment of the Clients area addresses) or "invalid code"; null if it is valid.</summary>
    public static (ClientImportStatus Status, string Reason)? CodeProblem(string code) =>
        ClientValidator.IsCode(code) ? null
        : ClientValidator.ReservedCodes.Contains(code) ? (ClientImportStatus.Invalid, Messages.ClientImport_Reason_ReservedCode)
        : (ClientImportStatus.Invalid, Messages.ClientImport_Reason_InvalidCode);

    /// <summary>Help for a preview of a datacenter's pools: no pool read (Pool.Audit right of the token?), or no client pool with VMs.</summary>
    public static ClientImportHint PoolsHint(IReadOnlyCollection<ClientImportItemDto> items) =>
        items.Count == 0 ? ClientImportHint.NoPools
        : items.Where(i => i.Status != ClientImportStatus.Excluded).All(i => i.VmCount == 0) ? ClientImportHint.NoVms
        : ClientImportHint.None;

    /// <summary>
    ///     Help for a preview from Semaphore: no client datacenter, project read without any client environment, or no pool read on the
    ///     datacenters (Pool.Audit right of the token? each row then says "pool missing from the datacenter"). Semaphore not configured or
    ///     unreadable is reported separately (<see cref="ClientImportPreviewDto.SemaphoreError" />).
    /// </summary>
    public static ClientImportHint SemaphoreHint(int datacenterCount, bool environmentsRead, bool poolsRead, IReadOnlyCollection<ClientImportItemDto> items) =>
        datacenterCount == 0 ? ClientImportHint.NoClientDatacenter
        : items.Count == 0 ? environmentsRead ? ClientImportHint.NoEnvironments : ClientImportHint.None
        : poolsRead ? ClientImportHint.None : ClientImportHint.NoPools;

    /// <summary>Skipped rows in plain words ("acme (already in the registry), labo (lab: excluded)"), only the first <paramref name="max" />.</summary>
    public static string SkippedText(IReadOnlyList<ClientImportSkippedDto> skipped, int max)
    {
        var shown = string.Join(", ", skipped.Take(Math.Max(1, max)).Select(s => $"{s.Name} ({s.Reason})"));
        return skipped.Count > max ? string.Format(CultureInfo.CurrentCulture, Messages.ClientImport_Skipped_More, shown, skipped.Count - max) : shown;
    }

    /// <summary>
    ///     Pool as written on Proxmox (pools are case-sensitive): the same name, otherwise the only one that differs just by case; null
    ///     if none (or several) match.
    /// </summary>
    public static string? ResolvePool(IReadOnlyDictionary<string, int> pools, string wanted) =>
        pools.ContainsKey(wanted) ? wanted
        : pools.Keys.Where(p => string.Equals(p, wanted, StringComparison.OrdinalIgnoreCase)).ToList() is [var single] ? single
        : null;

    /// <summary>
    ///     Datacenter of the environment: the one it names among the client datacenters (case-insensitive); without the variable,
    ///     the only client datacenter, otherwise the only one that has this pool. Null: named outside the client datacenters, or impossible to
    ///     deduce.
    /// </summary>
    private static ClientImportDatacenter? Pick(IReadOnlyList<ClientImportDatacenter> datacenters, string? name, string pool) =>
        name is not null ? datacenters.FirstOrDefault(d => string.Equals(d.Datacenter.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))
        : datacenters.Count == 1 ? datacenters[0]
        : datacenters.Where(d => ResolvePool(d.Pools, pool) is not null).ToList() is [var single] ? single
        : null;

    private static string? Text(string json, string variable) => ClientRules.Variable(json, variable)?.Trim() is { Length: > 0 } value ? value : null;
}
