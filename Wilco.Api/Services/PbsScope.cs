using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     PBS scope of the person: "all", servers and datastores that are members of their groups, and datastores written to by the
///     "pbs" storages of their whole datacenters (<see cref="PbsReach" />). The links are only read for a person who has the function
///     on a whole datacenter; an unreadable datacenter gives nothing more (its last list read is not reused).
/// </summary>
public interface IPbsScope
{
    /// <summary>Scope of <paramref name="function" /> (<see cref="Entities.Constants.Capabilities.Pbs" /> or PbsOperate) for the current request.</summary>
    Task<PbsReach> ReachAsync(string function, CancellationToken ct);

    /// <summary>
    ///     "pbs" storages of the person's whole datacenters that write to this namespace, when it is only through them that they act there: another
    ///     datacenter may write to it too. Null: the namespace, its datastore or its server is given to them, whoever writes to it.
    /// </summary>
    Task<IReadOnlyList<PbsWriterDto>?> OnlyThroughAsync(DatacenterRecord server, string store, string? ns, CancellationToken ct);
}

internal sealed class PbsScope(IAccessContext access, IPbsServerRepository servers, IPbsWriterService writers, ILogger<PbsScope> logger) : IPbsScope
{
    public async Task<PbsReach> ReachAsync(string function, CancellationToken ct)
    {
        var scope = access.Scope(function);
        if (scope.IsEverything)
            return PbsReach.Everything;
        var grants = access.Current?.Grants ?? [];
        if (scope.WholeDatacenters.Count == 0)
            return PbsReach.Of(grants, function, []);
        return PbsReach.Of(grants, function, await LinksAsync(scope.WholeDatacenters, ct));
    }

    public async Task<IReadOnlyList<PbsWriterDto>?> OnlyThroughAsync(DatacenterRecord server, string store, string? ns, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(server);
        var scope = access.Scope(Capabilities.PbsOperate);
        if (scope.IsEverything || PbsReach.Of(access.Current?.Grants ?? [], Capabilities.PbsOperate, []).CoversNamespace(server.Id, store, ns))
            return null;
        var name = PbsContentRules.Namespace(ns);
        return
        [
            .. (await writers.GetWritersAsync(false, ct)).For(server)
                .Where(w => scope.WholeDatacenters.Contains(w.DatacenterId) && w.Datastore == store && w.Namespace == name)
        ];
    }

    private async Task<IReadOnlyList<PbsLink>> LinksAsync(IReadOnlyCollection<string> datacenterIds, CancellationToken ct)
    {
        try
        {
            var set = await writers.GetWritersAsync(false, ct);
            var all = await servers.GetAllAsync(ct);
            return
            [
                .. set.Writers.Where(w => datacenterIds.Contains(w.Dto.DatacenterId, StringComparer.Ordinal))
                    .SelectMany(w => all.Where(s => PbsWriterMatcher.Matches(s, w.Dto.Server, w.Port, w.Fingerprint))
                        .Select(s => new PbsLink(w.Dto.DatacenterId, s.Id, w.Dto.Datastore, w.Dto.Namespace)))
                    .Distinct()
            ];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Stockages PBS des datacenters illisibles, périmètre PBS sans lien de datacenter : {Message}", ex.Message);
            return [];
        }
    }
}
