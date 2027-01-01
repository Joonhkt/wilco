using System.Collections.Frozen;
using Entities.Models;
using Wilco.Api.Data;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     Is a place a test or a production? The strictest of what was accepted for it and of the server of wilco behind it; when nobody knows which server that
///     is, any production counts. A yes to a test place never takes away an arming that wilco asks for without the module. For everybody: people, API keys,
///     schedules, the page of the module and its removal.
/// </summary>
internal sealed class PlaceClasses(ModuleLinks links, ModulePlaces places, IDatacenterRepository datacenters, IPbsServerRepository backups)
{
    // Products whose writes wilco arms without a module too.
    private static readonly FrozenSet<string> _ArmedWithout = FrozenSet.Create(StringComparer.Ordinal, "pve", "pbs", "docker", "haproxy", "traefik");

    /// <summary>A place that no linked module declares is a production.</summary>
    public async Task<Protection> OfAsync(string place, CancellationToken ct) => await DeclaredAsync(place, ct) is { } view
        ? await StrictestAsync(place, view.Module.Declared.Product, view.Protections[place], ct)
        : Protection.Production;

    /// <summary>For an order: a production as soon as one of its places is one, and always when it is about the module itself.</summary>
    public async Task<Protection> OfAsync(Question question, CancellationToken ct)
    {
        if (ModuleContract.IsOfModule(question.Target.Function.Name))
            return Protection.Production;
        foreach (var place in PlacesOf(question))
            if (await OfAsync(place, ct) == Protection.Production)
                return Protection.Production;
        return Protection.Test;
    }

    /// <summary>A module as the pages show it and as its removal is judged.</summary>
    public async Task<ModuleView> OfAsync(ModuleView view, CancellationToken ct)
    {
        var classes = new Dictionary<string, Protection>(StringComparer.Ordinal);
        foreach (var (place, said) in view.Protections)
            classes[place] = await StrictestAsync(place, view.Module.Declared.Product, said, ct);
        return view with { Protections = classes };
    }

    /// <summary>
    ///     Whose arming counts for an order: one group for each server that it writes on, and somebody armed for all the groups may give it
    ///     (<see cref="Entities.Services.ProductionArmingRules" />). An empty group, a server that is gone, is never armed.
    /// </summary>
    public async Task<IReadOnlyList<IReadOnlyList<DatacenterRecord>>> ToArmAsync(Question question, CancellationToken ct)
    {
        if (ModuleContract.IsOfModule(question.Target.Function.Name))
            return [await AnyAsync(ct)];
        var groups = new List<IReadOnlyList<DatacenterRecord>>();
        foreach (var place in PlacesOf(question))
            groups.AddRange((await BehindAsync(place, "", ct)).Select(b => b.Servers));
        return groups;
    }

    /// <summary>
    ///     Of which one is armed when nobody knows the server, and for what is done to a module itself. A backup server counts where no datacenter is a
    ///     production.
    /// </summary>
    public async Task<IReadOnlyList<DatacenterRecord>> AnyAsync(CancellationToken ct)
    {
        var all = await datacenters.GetAllAsync(ct);
        return all.Any(d => d.Protection == DatacenterProtection.Production) ? all : [.. all, .. await backups.GetAllAsync(ct)];
    }

    /// <summary>Without one, nothing can be armed.</summary>
    public async Task<bool> HasDatacenterAsync(CancellationToken ct) => (await datacenters.GetAllAsync(ct)).Count > 0;

    // A synchronisation is asked of the server that receives, and makes its account on the one that it copies.
    private static IEnumerable<string> PlacesOf(Question question)
    {
        yield return question.Target.Place;
        if (question.Target.Function.Name == "sync.pair" && question.Arguments.TryGetValue("source", out var source))
            yield return ModuleJson.TextOf(source) ?? "";
    }

    private async Task<ModuleView?> DeclaredAsync(string place, CancellationToken ct) =>
        (await links.Hub.AllAsync(ct)).FirstOrDefault(v => v.Module.IsLinked && v.Protections.ContainsKey(place));

    private async Task<Protection> StrictestAsync(string place, string product, Protection said, CancellationToken ct) =>
        said == Protection.Test && !(await BehindAsync(place, product, ct)).Any(b => _ArmedWithout.Contains(b.Kind) && IsProduction(b.Servers, b.IsKnown))
            ? Protection.Test
            : Protection.Production;

    // A server that is known and gone is a production.
    private static bool IsProduction(IReadOnlyList<DatacenterRecord> servers, bool isKnown) =>
        (isKnown && servers.Count == 0) || servers.Any(s => s.Protection == DatacenterProtection.Production);

    /// <summary>
    ///     Of which servers somebody is armed to link this record to a place of this class: the record itself, and any production too when only the place is one.
    /// </summary>
    public async Task<IReadOnlyList<IReadOnlyList<DatacenterRecord>>> ToLinkAsync(string kind, string record, Protection place, CancellationToken ct)
    {
        var (_, servers) = await ServersAsync(kind, record, ct);
        return place == Protection.Production && servers.All(s => s.Protection != DatacenterProtection.Production) ? [servers, await AnyAsync(ct)] : [servers];
    }

    // A Docker host is a VM: "datacenter/number".
    private async Task<(bool IsKnown, IReadOnlyList<DatacenterRecord> Servers)> ServersAsync(string kind, string record, CancellationToken ct)
    {
        if (kind is not ("pbs" or "pve" or "docker"))
            return (false, await AnyAsync(ct));
        var found = kind == "pbs" ? await backups.GetAsync(record, ct) : await datacenters.GetAsync(record.Split('/')[0], ct);
        return (true, found is null ? [] : [found]);
    }

    // The known one of each record that it serves; without a record, or for a product that has no server, any of them.
    private async Task<IReadOnlyList<(string Kind, bool IsKnown, IReadOnlyList<DatacenterRecord> Servers)>> BehindAsync(string place, string product, CancellationToken ct)
    {
        var behind = new List<(string, bool, IReadOnlyList<DatacenterRecord>)>();
        foreach (var row in await places.BehindAsync(place, ct))
        {
            var (isKnown, servers) = await ServersAsync(row.Kind, row.Record, ct);
            behind.Add((row.Kind, isKnown, servers));
        }

        if (behind.Count == 0)
            behind.Add((product, false, await AnyAsync(ct)));
        return behind;
    }
}
