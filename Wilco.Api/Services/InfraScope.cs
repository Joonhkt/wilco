using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Caller's scope on the infrastructure, for what the route alone does not say: tasks (the targeted VM is in the UPID), jobs,
///     bulk actions (the VMs are in the body). Outside a request (background processing): no filter.
/// </summary>
public interface IInfraScope
{
    /// <summary>Caller's functions on a VM (buttons of the page).</summary>
    IReadOnlyList<string> FunctionsOnGuest(string datacenterId, int vmId, string? pool);

    /// <summary>
    ///     Bulk actions: targets where the caller has the function, and a refusal for each of the others (VM unknown to them, or missing
    ///     function), in the requested order.
    /// </summary>
    Task<(IReadOnlyList<GuestTarget> Allowed, IReadOnlyList<BulkPowerItemResult> Refused)> SplitAsync(string function, IReadOnlyList<GuestTarget> targets,
        CancellationToken ct);

    /// <summary>
    ///     Visible tasks: those of a datacenter read in full, and, on a pool or a VM, those of its VMs; the tasks of a PBS server
    ///     with read access to the PBS; and always those the caller started themselves.
    /// </summary>
    Task<IReadOnlyList<TaskDto>> FilterTasksAsync(IReadOnlyList<TaskDto> tasks, CancellationToken ct);

    /// <summary>
    ///     Mask for the raw Proxmox texts of a datacenter: <see cref="GuestMask.For" />; nothing for whoever reads it in full,
    ///     outside a request or for a PBS.
    /// </summary>
    Task<GuestMask> TextMaskAsync(string datacenterId, CancellationToken ct);

    /// <summary>Raw task texts of a partially seen datacenter, masked (<see cref="NodeMemberRules.TaskText" />); their own are kept.</summary>
    Task<IReadOnlyList<TaskDto>> ScrubAsync(IReadOnlyList<TaskDto> tasks, CancellationToken ct);

    /// <summary>A task (log, stop): the function on the VM it targets, or on the whole datacenter (node task).</summary>
    Task EnsureTaskAsync(string function, DatacenterRecord endpoint, string upid, CancellationToken ct);

    /// <summary>Was the task or job started by the caller (the person viewed, in "view as")?</summary>
    bool IsCallers(string? requestedById);

    /// <summary>Is a job visible: datacenter read in full, or job started by the caller?</summary>
    bool SeesJob(string datacenterId, string? requestedById);

    /// <summary>Scope of the caller's job history, null: everything.</summary>
    JobScope? JobScope();

    /// <summary>Interrupt a job: the function on its whole datacenter, or job started by the caller.</summary>
    void EnsureJob(string function, JobDto job);

    /// <summary>The function on the whole datacenter, without the exception for whoever started the job (a reserved choice is re-checked for whoever
    /// answers).</summary>
    void EnsureFunction(string function, DatacenterRecord datacenter);
}

internal sealed class InfraScope(IAccessContext access, IInventoryService inventory, IDatacenterRepository datacenters, GuestCreationCache creations,
    IProxmoxClientFactory clients, IAuditRepository audit, ISettingsService settings, TimeProvider time) : IInfraScope
{
    public IReadOnlyList<string> FunctionsOnGuest(string datacenterId, int vmId, string? pool) =>
        access.Current is { } current ? AccessRules.FunctionsOnGuest(current.Grants, datacenterId, vmId, pool) : [];

    public async Task<(IReadOnlyList<GuestTarget> Allowed, IReadOnlyList<BulkPowerItemResult> Refused)> SplitAsync(string function,
        IReadOnlyList<GuestTarget> targets, CancellationToken ct)
    {
        var scope = access.Scope(function);
        if (scope.IsEverything)
            return (targets, []);

        var read = access.Scope(Capabilities.Infrastructure);
        var label = FunctionCatalog.Find(function)?.Label ?? function;
        var allowed = new List<GuestTarget>();
        var refused = new List<BulkPowerItemResult>();
        foreach (var target in targets.DistinctBy(t => (t.DatacenterId, t.VmId)))
        {
            ErrorDetail? error;
            string? name = null;
            if (!scope.TouchesDatacenter(target.DatacenterId) && !read.TouchesDatacenter(target.DatacenterId))
                error = Error(ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, target.DatacenterId)));
            else
            {
                try
                {
                    var guest = await inventory.FindGuestAsync(target.DatacenterId, target.VmId, ct);
                    var seen = scope.CoversGuest(target.DatacenterId, target.VmId, guest.Guest.Pool)
                               || read.CoversGuest(target.DatacenterId, target.VmId, guest.Guest.Pool);
                    // An invisible VM is refused like a missing VM: without its name (otherwise an oracle of its existence).
                    name = seen ? guest.Guest.Name : null;
                    error = scope.CoversGuest(target.DatacenterId, target.VmId, guest.Guest.Pool)
                        ? null
                        : seen
                            ? Error(ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied, label,
                                F(Messages.Roles_Scope_Guest, guest.DisplayName))))
                            : Error(ApiException.NotFound(F(Messages.Error_Guest_NotFound, target.VmId,
                                guest.Datacenter.Name)));
                }
                catch (ApiException ex)
                {
                    error = Error(ex);
                }
            }

            if (error is null)
                allowed.Add(target);
            else
                refused.Add(new BulkPowerItemResult { DatacenterId = target.DatacenterId, VmId = target.VmId, Name = name, Success = false, Error = error });
        }

        return (allowed, refused);
    }

    public async Task<IReadOnlyList<TaskDto>> FilterTasksAsync(IReadOnlyList<TaskDto> tasks, CancellationToken ct)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        var pbs = access.Scope(Capabilities.Pbs);
        if (read.IsEverything && pbs.IsEverything)
            return tasks;

        var pve = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, StringComparer.Ordinal);
        // VM pools, read only for partially seen datacenters (pool or VM).
        var pools = new Dictionary<string, IReadOnlyDictionary<int, string?>>(StringComparer.Ordinal);
        foreach (var id in tasks.Select(t => t.DatacenterId).Distinct(StringComparer.Ordinal)
                     .Where(id => pve.ContainsKey(id) && !read.CoversDatacenter(id) && read.TouchesDatacenter(id)))
        {
            pools[id] = (await inventory.GetGuestsAsync(pve[id], ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Pool);
        }

        // Reused ID: a task from before the current VM was born targeted another VM, outside their scope.
        var margin = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds));
        var births = new Dictionary<(string, int), GuestCreation?>();
        foreach (var group in tasks.Where(t => pools.ContainsKey(t.DatacenterId) && !IsMine(t.RequestedById))
                     .Select(t => (t.DatacenterId, VmId: int.TryParse(t.TargetId, CultureInfo.InvariantCulture, out var v) ? v : 0))
                     .Where(k => k.VmId > 0 && pools[k.DatacenterId].ContainsKey(k.VmId)).Distinct().GroupBy(k => k.DatacenterId))
        {
            IReadOnlyDictionary<int, DateTimeOffset>? all = null;
            foreach (var (dc, vmId) in group)
            {
                if (creations.Known(dc, vmId) is not { } known)
                {
                    all ??= await ReadCreationsAsync(pve[dc], ct);
                    known = new GuestCreation(all.TryGetValue(vmId, out var at) ? at : null, null);
                    creations.Fill(dc, vmId, known.Exact, time.GetUtcNow());
                }

                births[(dc, vmId)] = known;
            }
        }

        var shown = tasks.Where(t =>
        {
            // The person who started the task follows it (lab profile: the VM is not in their infrastructure scope).
            if (IsMine(t.RequestedById))
                return true;
            // Not a known datacenter: a backup server, or a datacenter removed since, whose tasks nobody else sees.
            if (!pve.ContainsKey(t.DatacenterId))
                return t.EndpointKind == EndpointKind.Pbs && pbs.IsEverything;
            if (read.CoversDatacenter(t.DatacenterId))
                return true;
            return pools.TryGetValue(t.DatacenterId, out var guests) && int.TryParse(t.TargetId, CultureInfo.InvariantCulture, out var vmId)
                                                                    && guests.TryGetValue(vmId, out var pool)
                                                                    && read.CoversGuest(t.DatacenterId, vmId, pool)
                                                                    && (IsOwnBirth(t, births.GetValueOrDefault((t.DatacenterId, vmId)), margin)
                                                                        || GuestCreationRules.Ownership(t.StartedAt, births.GetValueOrDefault((t.DatacenterId, vmId)), margin)
                                                                        != BackupOwnership.Earlier);
        }).ToList();
        return await ScrubAsync(shown, ct);
    }

    /// <summary>
    ///     The task that gave birth to the current VM (creation not failed, started within the margin before the birth recorded
    ///     in the audit log, to the millisecond when the UPID is to the second) is its own, not that of an earlier VM.
    /// </summary>
    private static bool IsOwnBirth(TaskDto task, GuestCreation? birth, TimeSpan margin) =>
        birth?.Exact is { } exact && GuestCreationRules.CreationTaskTypes.Contains(task.Type, StringComparer.Ordinal)
                                  && task.State != TaskState.Error && task.StartedAt <= exact && task.StartedAt >= exact - margin;

    public async Task<GuestMask> TextMaskAsync(string datacenterId, CancellationToken ct)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        if (access.Current is null || read.CoversDatacenter(datacenterId)
            || (await datacenters.GetAllAsync(ct)).FirstOrDefault(d => d.Id == datacenterId) is not { } datacenter)
            return GuestMask.None;
        var guests = await inventory.GetGuestsAsync(datacenter, ct);
        // Allow list of names. Any name from the history (deleted by wilco in the audit log, or read once: deleted outside wilco,
        // renamed, ID reused) that is not that of a VM they see today becomes "another VM".
        var deleted = (await audit.GetDeletedGuestsAsync(datacenter.Id, (int)Math.Max(1, settings.GetInteger(FaillesSettings.CreatorsEntries)), ct))
            .Select(d => (d.VmId, d.Name));
        return GuestMask.For(read, datacenter.Id, await inventory.GetNodesAsync(datacenter, ct), guests,
            pastNames: [.. deleted, .. inventory.PastGuestNames(datacenter.Id)]);
    }

    public async Task<IReadOnlyList<TaskDto>> ScrubAsync(IReadOnlyList<TaskDto> tasks, CancellationToken ct)
    {
        var masks = new Dictionary<string, GuestMask>(StringComparer.Ordinal);
        foreach (var id in tasks.Where(t => !IsMine(t.RequestedById)).Select(t => t.DatacenterId).Distinct(StringComparer.Ordinal))
            masks[id] = await TextMaskAsync(id, ct);
        return [.. tasks.Select(t => !IsMine(t.RequestedById) && masks.TryGetValue(t.DatacenterId, out var mask) ? NodeMemberRules.TaskText(t, mask) : t)];
    }

    /// <summary>Births of the datacenter's IDs (cluster tasks, audit log); unreadable: none, the tasks remain shown.</summary>
    private async Task<IReadOnlyDictionary<int, DateTimeOffset>> ReadCreationsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return await GuestCreationReader.ReadAllAsync(clients.CreateReader(datacenter), datacenter.Id, audit, settings, ct);
        }
        catch (ApiException)
        {
            return new Dictionary<int, DateTimeOffset>();
        }
    }

    public async Task EnsureTaskAsync(string function, DatacenterRecord endpoint, string upid, CancellationToken ct)
    {
        var label = FunctionCatalog.Find(function)?.Label ?? function;
        if (endpoint.Kind == EndpointKind.Pbs)
        {
            var pbsFunction = function == Capabilities.TasksStop ? Capabilities.PbsOperate : Capabilities.Pbs;
            if (access.Scope(pbsFunction).IsEverything)
                return;
            throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied,
                FunctionCatalog.Find(pbsFunction)?.Label ?? pbsFunction, Messages.Roles_Scope_Everything));
        }

        var scope = access.Scope(function);
        if (scope.CoversDatacenter(endpoint.Id))
            return;
        var read = access.Scope(Capabilities.Infrastructure);
        if (!scope.TouchesDatacenter(endpoint.Id) && !read.TouchesDatacenter(endpoint.Id))
            throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, endpoint.Id));

        if (Upid.TryParse(upid, out var parsed) && int.TryParse(parsed.Id, CultureInfo.InvariantCulture, out var vmId) && vmId > 0)
        {
            var guest = (await inventory.GetGuestsAsync(endpoint, ct)).FirstOrDefault(g => g.VmId == vmId);
            if (guest is not null && scope.CoversGuest(endpoint.Id, vmId, guest.Pool))
                return;
        }
        // Task of their node without a VM (package list, stopall), listed on the node page: its log can be read (masked).
        else if (function == Capabilities.Infrastructure && Upid.TryParse(upid, out var task) && scope.CoversNode(endpoint.Id, task.Node))
            return;

        throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied, label,
            F(Messages.Roles_Scope_Datacenter, endpoint.Name)));
    }

    public bool IsCallers(string? requestedById) => IsMine(requestedById);

    public bool SeesJob(string datacenterId, string? requestedById) =>
        access.Scope(Capabilities.Infrastructure).CoversDatacenter(datacenterId) || IsMine(requestedById);

    public JobScope? JobScope()
    {
        var read = access.Scope(Capabilities.Infrastructure);
        return read.IsEverything ? null : new JobScope { DatacenterIds = read.WholeDatacenters, RequestedById = access.Current?.PrincipalId };
    }

    public void EnsureJob(string function, JobDto job)
    {
        if (access.Scope(function).CoversDatacenter(job.DatacenterId) || IsMine(job.RequestedById))
            return;
        throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied,
            FunctionCatalog.Find(function)?.Label ?? function, F(Messages.Roles_Scope_Datacenter, job.DatacenterName)));
    }

    public void EnsureFunction(string function, DatacenterRecord datacenter)
    {
        if (access.Scope(function).CoversDatacenter(datacenter.Id))
            return;
        throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied,
            FunctionCatalog.Find(function)?.Label ?? function, F(Messages.Roles_Scope_Datacenter, datacenter.Name)));
    }

    private bool IsMine(string? requestedById) =>
        requestedById is not null && access.Current is { } current && string.Equals(current.PrincipalId, requestedById, StringComparison.Ordinal);

    private static ErrorDetail Error(ApiException ex) =>
        new() { Code = ex.Code, Message = ex.Message, TechnicalDetails = ex.TechnicalDetails, Context = ex.Context };
}

/// <summary>Tasks of a node linked to their job (API and MCP): the link only to a job the caller reads.</summary>
internal static class InfraScopeTasks
{
    public static async Task<IReadOnlyList<TaskDto>> LinkReadableTasksAsync(this IJobRunner jobs, IReadOnlyList<TaskDto> tasks, IInfraScope scope, string datacenterId,
        CancellationToken ct)
    {
        var linked = await jobs.LinkTasksAsync(tasks, ct);
        if (scope.SeesJob(datacenterId, null))
            return linked;
        var readable = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in linked.Select(t => t.JobId).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if ((jobs.Get(id) ?? await jobs.GetAsync(id, ct)) is { } job && scope.SeesJob(job.DatacenterId, job.RequestedById))
                readable.Add(id);
        }

        // End status, target and description without a node, address or VM outside their scope (API and MCP get_node_tasks).
        return await scope.ScrubAsync(NodeMemberRules.JobLinks(linked, readable.Contains), ct);
    }
}
