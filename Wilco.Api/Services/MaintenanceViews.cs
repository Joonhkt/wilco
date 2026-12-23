using System.Collections.Concurrent;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     What a member node sees of its maintenance after launch: the mask of the VMs they do not see, for the job, its
///     log, its output, the pushed progress and the emails sent to them. Job of another tool: its out-of-scope nodes masked.
///     Seen by someone who reads the whole datacenter: <see cref="GuestMask.None" /> (nothing changes). Null: VM names are unreadable, nothing is shown to them rather than one name too many.
/// </summary>
public interface IMaintenanceViews
{
    /// <summary>Mask for the caller of the request (their current rights).</summary>
    Task<GuestMask?> CallerMaskAsync(JobDto job, CancellationToken ct);

    /// <summary>
    ///     Mask for the person who launched the job, outside a request: pushed progress, emails. Maintenance: their rights kept at launch;
    ///     another tool: their rights read again from the database at send time (after a restart too); unreadable: null (nothing pushed).
    /// </summary>
    Task<GuestMask?> OwnerMaskAsync(JobDto job, CancellationToken ct);

    /// <summary>
    ///     Mask for their own actions (bell, returned errors, jobs of another tool): only the nodes out of their scope and
    ///     their addresses, the VMs <paramref name="mine" /> counted among theirs; nothing without rights or on the whole datacenter, null if unreadable.
    /// </summary>
    Task<GuestMask?> OwnTextMaskAsync(string datacenterId, IReadOnlyList<AccessGrant>? grants, IReadOnlySet<int>? mine, CancellationToken ct,
        IReadOnlyCollection<string>? askedNodes = null);
}

internal sealed class MaintenanceViews(IAccessContext access, IServiceProvider services, ILogger<MaintenanceViews> logger) : IMaintenanceViews
{
    /// <summary>Beyond that many people: the memory of seen rights is emptied (bounded).</summary>
    private const int MaxSeen = 5000;

    /// <summary>
    ///     Rights of each person seen at their last reading of a job: fallback for a role carried only by the sign-in token (nothing in the
    ///     database).
    /// </summary>
    private readonly ConcurrentDictionary<string, IReadOnlyList<AccessGrant>> _Seen = new(StringComparer.Ordinal);

    public Task<GuestMask?> CallerMaskAsync(JobDto job, CancellationToken ct)
    {
        Remember();
        return MaskAsync(job, access.Current?.Grants, ct);
    }

    public async Task<GuestMask?> OwnerMaskAsync(JobDto job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Tool == ToolIds.Maintenance)
            return await MaskAsync(job, MaintenanceResume.Deserialize(job.ResumeData)?.Viewer, ct);
        if (job.RequestedById is not { } owner)
            return GuestMask.None;
        Remember();
        IReadOnlyList<AccessGrant> grants;
        try
        {
            // Their rights read again from the database at send time (groups, assignments): valid after a restart, with no page open. None in the database
            // (role carried by the sign-in token): those of their last session seen.
            grants = (await services.GetRequiredService<IAccessResolver>().PreviewAsync(owner, ct)).Grants;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Job {JobId} : droits de la personne illisibles, rien ne lui est poussé", job.Id);
            return null;
        }

        if (grants.Count == 0 && _Seen.TryGetValue(owner, out var seen))
            grants = seen;
        return await MaskAsync(job, grants, ct);
    }

    public async Task<GuestMask?> OwnTextMaskAsync(string datacenterId, IReadOnlyList<AccessGrant>? grants, IReadOnlySet<int>? mine, CancellationToken ct,
        IReadOnlyCollection<string>? askedNodes = null)
    {
        if (grants is null)
            return GuestMask.None;
        var read = AccessScope.Of(grants, Capabilities.Infrastructure);
        if (read.CoversDatacenter(datacenterId))
            return GuestMask.None;
        // Task of a PBS (or removed datacenter): no Proxmox node to mask.
        var known = (await services.GetRequiredService<IDatacenterRepository>().GetAllAsync(ct)).Any(d => d.Id == datacenterId);
        return known ? await ReadMaskAsync(datacenterId, read, mine, true, ct, askedNodes) : GuestMask.None;
    }

    private void Remember()
    {
        if (access.Current is not { PrincipalId: { Length: > 0 } id } current)
            return;
        if (_Seen.Count >= MaxSeen)
            _Seen.Clear();
        _Seen[id] = current.Grants;
    }

    private async Task<GuestMask?> MaskAsync(JobDto job, IReadOnlyList<AccessGrant>? grants, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (grants is null)
            return GuestMask.None;
        var read = AccessScope.Of(grants, Capabilities.Infrastructure);
        if (read.CoversDatacenter(job.DatacenterId))
            return GuestMask.None;
        // Job without its own datacenter (re-read of a report): nodes of each datacenter out of their scope masked.
        if (job.DatacenterId == JobRules.AllDatacentersId)
            return await AllDatacentersMaskAsync(read, ct);
        // A job of another tool is only read in part by whoever launched it; its VMs are the ones they chose, only the nodes out
        // of their scope and their addresses are masked (raw Proxmox messages). The maintenance of their node: also the VMs of others.
        var own = job.Tool != ToolIds.Maintenance;
        var mask = await ReadMaskAsync(job.DatacenterId, read, own ? job.Steps.Select(s => s.Guest?.VmId).OfType<int>().ToHashSet() : null, own, ct);
        if (mask is null)
            logger.LogWarning("Job {JobId} : inventaire du datacenter illisible, rien n'est montré à une personne qui le voit en partie", job.Id);
        return mask;
    }

    private async Task<GuestMask> AllDatacentersMaskAsync(AccessScope read, CancellationToken ct)
    {
        var inventory = services.GetRequiredService<IInventoryService>();
        var terms = new List<string>();
        foreach (var record in await services.GetRequiredService<IDatacenterRepository>().GetAllAsync(ct))
        {
            if (read.CoversDatacenter(record.Id))
                continue;
            try
            {
                var datacenter = await inventory.GetDatacenterAsync(record.Id, ct);
                var hosts = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => read.CoversGuest(record.Id, g.VmId, g.Pool))
                    .Select(g => g.Node).ToHashSet(StringComparer.Ordinal);
                terms.AddRange((await inventory.GetNodesAsync(datacenter, ct)).Where(n => !read.CoversNode(record.Id, n.Name) && !hosts.Contains(n.Name))
                    .SelectMany(n => new[] { n.Name, n.Ip ?? "" }));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Datacenter unreachable: its entry address masked, the job stays readable (the only possible trace of its nodes: the connection error).
                logger.LogWarning(ex, "Datacenter {DatacenterId} : inventaire illisible pour un masque de job sans datacenter", record.Id);
                if (Uri.TryCreate(record.ApiUrl, UriKind.Absolute, out var url))
                    terms.Add(url.Host);
            }
        }

        return GuestMask.Of([], terms);
    }

    private async Task<GuestMask?> ReadMaskAsync(string datacenterId, AccessScope read, IReadOnlySet<int>? mine, bool nodesOnly, CancellationToken ct,
        IReadOnlyCollection<string>? askedNodes = null)
    {
        try
        {
            // Inventory per service (singleton, read again from cache): requested on use, it itself depends on the services that push the jobs.
            var inventory = services.GetRequiredService<IInventoryService>();
            var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
            // The nodes outside their groups and their addresses too (raw Proxmox messages of the steps).
            return GuestMask.For(read, datacenter.Id, await inventory.GetNodesAsync(datacenter, ct), await inventory.GetGuestsAsync(datacenter, ct), mine, nodesOnly,
                askedNodes, inventory.PastGuestNames(datacenter.Id));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Datacenter {DatacenterId} : inventaire illisible pour un masque", datacenterId);
            return null;
        }
    }
}
