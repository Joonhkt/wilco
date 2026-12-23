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
