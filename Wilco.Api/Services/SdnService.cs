using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface ISdnService
{
    /// <summary>Zones, VNets, subnets (pending changes included), nodes (bridges, zone states), running SDN job. Nothing is modified.</summary>
    Task<SdnPageDto> GetPageAsync(string datacenterId, CancellationToken ct);

    /// <summary>Creates (<paramref name="zone" /> null) or edits a zone: configuration only, to be applied afterwards. Armed, audited.</summary>
    Task<OperationResult> SaveZoneAsync(string datacenterId, string? zone, SdnZoneRequest request, AppUser user, CancellationToken ct);

    /// <summary>Creates (<paramref name="vnet" /> null) or edits a VNet.</summary>
    Task<OperationResult> SaveVnetAsync(string datacenterId, string? vnet, SdnVnetRequest request, AppUser user, CancellationToken ct);

    /// <summary>Creates (<paramref name="subnet" /> null) or edits a subnet of a VNet.</summary>
    Task<OperationResult> SaveSubnetAsync(string datacenterId, string vnet, string? subnet, SdnSubnetRequest request, AppUser user, CancellationToken ct);

    /// <summary>Deletes a zone, a VNet or a subnet (name typed again; zone or VNet still in use: refused).</summary>
    Task<OperationResult> DeleteAsync(string datacenterId, SdnKind kind, string name, string? vnet, SdnDeleteRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "Apply": a job (check nodes and bridges, PUT /cluster/sdn, then each node expected up to date). <paramref name="shown" />: fingerprint of
    ///     the changes shown (<see cref="SdnRules.PendingFingerprint" />), refused (409) if they are no longer these; null: not compared.
    /// </summary>
    Task<JobDto> ApplyAsync(string datacenterId, AppUser user, CancellationToken ct, string? shown = null);

    /// <summary>"Discard the changes": POST /cluster/sdn/rollback (PVE 8.4+), refused without a pending change; armed, audited.</summary>
    Task<OperationResult> RollbackAsync(string datacenterId, AppUser user, CancellationToken ct, string? shown = null);

    /// <summary>"New VNet": a job (check, zone created if requested, VNet, subnet, then applied to all nodes and each one checked).</summary>
    Task<JobDto> CreateVnetAsync(string datacenterId, SdnNewVnetRequest request, AppUser user, CancellationToken ct);

    /// <summary>Addresses of a VNet: IPAM of its zone, subnets, reserved and used addresses, first free one (read).</summary>
    Task<SdnVnetIpsDto> GetVnetIpsAsync(string datacenterId, string vnet, CancellationToken ct);

    /// <summary>Reserves an address in the VNet's IPAM (POST …/vnets/{v}/ips); armed, audited.</summary>
    Task<OperationResult> ReserveIpAsync(string datacenterId, string vnet, SdnIpRequest request, AppUser user, CancellationToken ct);

    /// <summary>Frees an address reserved by hand (DELETE …/vnets/{v}/ips); a VM address or a gateway is refused.</summary>
    Task<OperationResult> ReleaseIpAsync(string datacenterId, string vnet, SdnIpRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     SDN of a datacenter (SDN page): reads of /cluster/sdn with "pending=1" and of the nodes; configuration writes through the armed
///     client (arming veto), audited on success as on failure; "Apply" and "New VNet" as jobs, refused if a bridge is missing on
///     a node or if a node is unreachable (<see cref="SdnRules" />). Each successful write reads the datacenter's Network report again
///     in the background (VNets of "New VM…" and of "Clone"), without delaying or failing the action.
/// </summary>
internal sealed class SdnService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IJobRunner jobs,
    IAuditService audit,
    ISettingsService settings,
    ITaskTracker tracker,
    JobWaiter waiter,
    INetworkService network,
    INodeNetworkEditService nodeNetwork,
    TimeProvider time,
    ILogger<SdnService> logger) : ISdnService
{
    /// <summary>One launch at a time per datacenter: two clicks never launch two SDN jobs; a slow datacenter does not block the others.</summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _Launches = new(StringComparer.Ordinal);

    private static SemaphoreSlim Launch(DatacenterRecord datacenter) => _Launches.GetOrAdd(datacenter.Id, _ => new SemaphoreSlim(1, 1));

    private static string E(string value) => Uri.EscapeDataString(value);

    public async Task<SdnPageDto> GetPageAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await ReadPageAsync(datacenter, null, ct, fresh: false);
    }

    // ------------------------------------------------------------------ zones, VNets, subnets

    public async Task<OperationResult> SaveZoneAsync(string datacenterId, string? zone, SdnZoneRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var create = zone is null;
        var name = zone ?? request.Name;
        return await WriteAsync(datacenter, user, name, async (page, writer, token) =>
        {
            var existing = page.Zones.FirstOrDefault(z => z.Name == name);
            if (create && existing is not null)
                throw ApiException.Conflict(F(Messages.Sdn_Exists, name));
            if (!create && existing is null)
                throw ApiException.NotFound(F(Messages.Sdn_NotFound, name));
            if (SdnValidator.Zone(request, create, existing?.Type) is { } error)
                throw ApiException.Validation(error);
            if (SdnRules.ZoneOptionsError(page, request) is { } optionsError)
                throw ApiException.Validation(optionsError);
            var type = existing?.Type ?? request.Type;
            if (existing is not null && SdnRules.ZoneBridgeConflict(page, existing with { Bridge = request.Bridge?.Trim() }) is { } conflict)
                throw ApiException.Conflict(conflict);
            var form = SdnParsers.ZoneForm(request, create, type);
            var path = create ? "cluster/sdn/zones" : $"cluster/sdn/zones/{E(name)}";
            await (create ? writer.PostAsync(path, form, token) : writer.PutAsync(path, form, token));
            return Describe(create ? "POST" : "PUT", path, form);
        }, ct);
    }

    public async Task<OperationResult> SaveVnetAsync(string datacenterId, string? vnet, SdnVnetRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var create = vnet is null;
        var name = vnet ?? request.Name;
        return await WriteAsync(datacenter, user, name, async (page, writer, token) =>
        {
            var existing = page.Vnets.FirstOrDefault(v => v.Name == name);
            if (create && existing is not null)
                throw ApiException.Conflict(F(Messages.Sdn_Exists, name));
            if (!create && existing is null)
                throw ApiException.NotFound(F(Messages.Sdn_NotFound, name));
            var zone = page.Zones.FirstOrDefault(z => z.Name == request.Zone && z.Change != SdnChange.Deleted)
                       ?? throw ApiException.Validation(F(Messages.Sdn_ZoneUnknown, request.Zone));
            if (SdnValidator.Vnet(request, create, zone.Type) is { } error)
                throw ApiException.Validation(error);
            if (SdnRules.TagOwner(page, zone, request.Tag, name) is { } taken)
                throw ApiException.Conflict(F(Messages.Sdn_TagTaken, request.Tag, taken.Name, taken.Zone));
            var form = SdnParsers.VnetForm(request, create);
            var path = create ? "cluster/sdn/vnets" : $"cluster/sdn/vnets/{E(name)}";
            await (create ? writer.PostAsync(path, form, token) : writer.PutAsync(path, form, token));
            return Describe(create ? "POST" : "PUT", path, form);
        }, ct);
    }

    public async Task<OperationResult> SaveSubnetAsync(string datacenterId, string vnet, string? subnet, SdnSubnetRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var create = subnet is null;
        return await WriteAsync(datacenter, user, subnet ?? request.Cidr, async (page, writer, token) =>
        {
            var parent = page.Vnets.FirstOrDefault(v => v.Name == vnet && v.Change != SdnChange.Deleted)
                         ?? throw ApiException.NotFound(F(Messages.Sdn_NotFound, vnet));
            var simpleZone = page.Zones.FirstOrDefault(z => z.Name == parent.Zone)?.Type == "simple";
            var existing = subnet is null ? null : page.Subnets.FirstOrDefault(s => s.Vnet == vnet && s.Id == subnet)
                                                    ?? throw ApiException.NotFound(F(Messages.Sdn_NotFound, subnet));
            var checkedRequest = existing is null ? request with { Cidr = NetworkAddress.CanonicalNetwork(request.Cidr) } : request with { Cidr = existing.Cidr };
            if (SdnValidator.Subnet(checkedRequest) is { } error)
                throw ApiException.Validation(error);
            if (create && page.Subnets.Any(s => s.Vnet == vnet && NetworkAddress.CanonicalNetwork(s.Cidr) == checkedRequest.Cidr))
                throw ApiException.Conflict(F(Messages.Sdn_Exists, request.Cidr));
            if (SdnRules.SubnetRefusal(page, vnet, existing?.Id, checkedRequest) is { } refusal)
                throw ApiException.Conflict(refusal);
            var form = SdnParsers.SubnetForm(checkedRequest, existing, simpleZone);
            var path = create ? $"cluster/sdn/vnets/{E(vnet)}/subnets" : $"cluster/sdn/vnets/{E(vnet)}/subnets/{E(subnet!)}";
            await (create ? writer.PostAsync(path, form, token) : writer.PutAsync(path, form, token));
            return Describe(create ? "POST" : "PUT", path, form);
        }, ct, page => SubnetName(page, vnet, subnet));
    }

    public async Task<OperationResult> DeleteAsync(string datacenterId, SdnKind kind, string name, string? vnet, SdnDeleteRequest request, AppUser user,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await WriteAsync(datacenter, user, name, async (page, writer, token) =>
        {
            var (path, shown) = kind switch
            {
                SdnKind.Zone when page.Zones.Any(z => z.Name == name) => ($"cluster/sdn/zones/{E(name)}", name),
                SdnKind.Vnet when page.Vnets.Any(v => v.Name == name) => ($"cluster/sdn/vnets/{E(name)}", name),
                SdnKind.Subnet when vnet is not null && page.Subnets.FirstOrDefault(s => s.Vnet == vnet && s.Id == name) is { } found =>
                    ($"cluster/sdn/vnets/{E(vnet)}/subnets/{E(name)}", found.Cidr),
                _ => throw ApiException.NotFound(F(Messages.Sdn_NotFound, name))
            };
            // Irreversible action: the name typed again (the network for a subnet), checked again here (a direct call does not bypass it).
            if (!SdnRules.IsConfirmed(request.Confirm, shown))
                throw ApiException.Validation(F(Messages.Sdn_Confirm, shown));
            if (SdnRules.DeleteRefusal(page, kind, name) is { } refusal)
                throw ApiException.InvalidState(refusal);
            if (kind == SdnKind.Vnet && await CutGuestsAsync(datacenter, [name], [], token) is { Count: > 0 } used)
                throw ApiException.InvalidState(string.Join(Words.Semicolon, used));
            await writer.DeleteAsync(path, ct: token);
            return $"DELETE {path}";
        }, ct, page => kind == SdnKind.Subnet ? SubnetName(page, vnet, name) : null);
    }

    /// <summary>VMs cut off by the pending changes: VNets that go away, and nodes left without a VNet (zone limited, VNet moved to another zone).</summary>
    private Task<IReadOnlyList<string>> CutGuestsAsync(DatacenterRecord datacenter, SdnPageDto page, CancellationToken ct)
    {
        var deleted = page.Zones.Where(z => z.Change == SdnChange.Deleted).Select(z => z.Name).ToHashSet(StringComparer.Ordinal);
        var limited = page.Zones.Where(z => z.Nodes.Count > 0).ToDictionary(z => z.Name, z => z, StringComparer.Ordinal);
        return CutGuestsAsync(datacenter, [.. page.Vnets.Where(v => v.Change == SdnChange.Deleted || deleted.Contains(v.Zone)).Select(v => v.Name)],
            page.Vnets.Where(v => limited.TryGetValue(v.Zone, out var zone) && (zone.Change == SdnChange.Changed || v.Change == SdnChange.Changed))
                .Select(v => (v.Name, limited[v.Zone].Nodes)).ToList(), ct);
    }

    /// <summary>
    ///     Refusals naming the VMs and containers ("103 web") with a card plugged into a removed VNet, or into a VNet that their node no longer
    ///     has; the ones whose cards could not be read are named too. Configurations read a few at a time, none when nothing goes away.
    /// </summary>
    private async Task<IReadOnlyList<string>> CutGuestsAsync(DatacenterRecord datacenter, IReadOnlyList<string> removed,
        IReadOnlyList<(string Vnet, IReadOnlyList<string> Nodes)> limited, CancellationToken ct)
    {
        if (removed.Count == 0 && limited.Count == 0)
            return [];
        var guests = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => removed.Count > 0 || limited.Any(l => !l.Nodes.Contains(g.Node, StringComparer.Ordinal)));
        var (read, unread) = await GuestCards.ReadAsync(clients.CreateReader(datacenter), guests, settings.GetInteger(OperationsSettings.BulkParallelism), ct);
        IReadOnlyList<string> On(string vnet, Func<GuestSummary, bool> concerned) =>
            [.. read.Where(r => concerned(r.Guest) && NetworkAlignmentRules.CardsOn(r.Config, vnet).Count > 0).Select(r => GuestCards.Name(r.Guest))];
        var reasons = removed.Select(v => SdnRules.VnetGuestsRefusal(v, On(v, _ => true)))
            .Concat(limited.Select(l => SdnRules.VnetGuestsRefusal(l.Vnet, On(l.Vnet, g => !l.Nodes.Contains(g.Node, StringComparer.Ordinal)))))
            .Append(GuestCards.Refusal(unread));
        return [.. reasons.OfType<string>()];
    }

    /// <summary>
    ///     Write of the SDN configuration: page read again, refused during an SDN job; the write through the armed client, audited on success as
    ///     on failure. Nothing is applied: the page banner counts the change.
    /// </summary>
    private async Task<OperationResult> WriteAsync(DatacenterRecord datacenter, AppUser user, string name,
        Func<SdnPageDto, ProxmoxClient, CancellationToken, Task<string>> write, CancellationToken ct, Func<SdnPageDto, string?>? shownName = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = name, Datacenter = datacenter };
        try
        {
            var page = await ReadPageAsync(datacenter, null, ct);
            // Subnet: the log names it by its network (10.0.102.0/24), as at its creation, not by the Proxmox identifier.
            if (shownName?.Invoke(page) is { } shown)
                context = context with { EntityName = shown };
            if (page.Error is { } error)
                throw ApiException.InvalidState(error);
            if (page.AuditMissing)
                throw ApiException.Conflict(Messages.Sdn_AuditMissing);
            if (page.RunningJobTitle is { } running)
                throw ApiException.Conflict(F(Messages.Sdn_Busy, running), JobRules.PagePath(page.RunningJobId!));
            var details = await write(page, clients.CreateWriter(datacenter, user), ct);
            await audit.LogAsync(user, AuditActions.Sdn, AuditEntityTypes.Datacenter, datacenter.Id, context with { Details = details, Duration = stopwatch.Elapsed });
            logger.LogInformation("SDN de {Datacenter} : {Details} par {User}", datacenter.Name, details, user.Email);
            network.RefreshDatacenterInBackground(datacenter);
            return new OperationResult();
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.Sdn, AuditEntityTypes.Datacenter, datacenter.Id,
                context with { Success = false, Duration = stopwatch.Elapsed, Details = ex.Message });
            throw;
        }
    }

    private static string? SubnetName(SdnPageDto page, string? vnet, string? id) =>
        page.Subnets.FirstOrDefault(s => s.Vnet == vnet && s.Id == id)?.Cidr;

    private static string Describe(string method, string path, IEnumerable<KeyValuePair<string, string?>> form) =>
        $"{method} {path} {string.Join(' ', form.Select(kv => $"{kv.Key}={kv.Value}"))}".TrimEnd();

    // ------------------------------------------------------------------ jobs

    public async Task<JobDto> ApplyAsync(string datacenterId, AppUser user, CancellationToken ct, string? shown = null)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsureArmedAsync(datacenter, user, Messages.Sdn_Apply, ct);
        await Launch(datacenter).WaitAsync(ct);
        try
        {
            var page = await ReadPageAsync(datacenter, null, ct);
            if (SdnRules.ApplyRefusals(page) is { Count: > 0 } reasons)
                throw await RefuseAsync(datacenter, user, Messages.Sdn_Apply, reasons);
            if (await CutGuestsAsync(datacenter, page, ct) is { Count: > 0 } cut)
                throw await RefuseAsync(datacenter, user, Messages.Sdn_Apply, cut);
            var pending = SdnRules.PendingFingerprint(page);
            if (!string.IsNullOrWhiteSpace(shown) && shown != pending)
                throw await RefuseAsync(datacenter, user, Messages.Sdn_Apply, [Messages.Sdn_Changed]);
            var phases = new List<JobPhase> { JobPhase.Of(Messages.Sdn_Phase_Check, [Guarded(CheckStep(datacenter, user, pending))]) };
            phases.AddRange(ApplyPhases(datacenter, user, now => SdnRules.PendingFingerprint(now) == pending ? null : Messages.Sdn_Changed));
            return await jobs.StartPhasesAsync(ToolIds.Sdn, F(Messages.Sdn_Apply_Title, datacenter.Name), datacenter, user, phases, AppLinks.Sdn(datacenter.Id));
        }
        finally
        {
            Launch(datacenter).Release();
        }
    }

    public async Task<OperationResult> RollbackAsync(string datacenterId, AppUser user, CancellationToken ct, string? shown = null)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await WriteAsync(datacenter, user, Messages.Sdn_Rollback, async (page, writer, token) =>
        {
            if (SdnRules.RollbackRefusal(page) is { } refusal)
                throw ApiException.InvalidState(refusal);
            // Saved by somebody else since the window was shown: never thrown away unseen.
            if (!string.IsNullOrWhiteSpace(shown) && shown != SdnRules.PendingFingerprint(page))
                throw ApiException.Conflict(Messages.Sdn_Changed);
            // The pending configuration goes back to the one in place; the nodes are not touched (nothing is applied).
            await writer.PostAsync("cluster/sdn/rollback", null, token);
            return $"POST cluster/sdn/rollback ({SdnRules.PendingCount(page)})";
        }, ct);
    }

    public async Task<JobDto> CreateVnetAsync(string datacenterId, SdnNewVnetRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var vnet = request.Vnet.Trim();
        await EnsureArmedAsync(datacenter, user, vnet, ct);
        await Launch(datacenter).WaitAsync(ct);
        try
        {
            var page = await ReadPageAsync(datacenter, null, ct);
            if (page.Error is { } unread)
                throw ApiException.InvalidState(unread);
            if (SdnRules.NewVnetRefusals(page, request) is { Count: > 0 } reasons)
                throw await RefuseAsync(datacenter, user, vnet, reasons);
            var zone = SdnRules.TargetZone(page, request)!;
            var phases = new List<JobPhase>
            {
                JobPhase.Of(Messages.Sdn_Phase_Check, [Guarded(VnetCheckStep(datacenter, user, request))]),
                JobPhase.Of(Messages.Sdn_Phase_Create, CreateSteps(datacenter, user, request, zone))
            };
            phases.AddRange(ApplyPhases(datacenter, user, now => SdnRules.OthersPendingRefusal(now, request)));
            return await jobs.StartPhasesAsync(ToolIds.Sdn, F(Messages.Sdn_NewVnet_Title, vnet, datacenter.Name), datacenter, user, phases,
                AppLinks.Sdn(datacenter.Id));
        }
        finally
        {
            Launch(datacenter).Release();
        }
    }

    /// <summary>Arming checked before any read (veto read again, as for a write): refusal audited.</summary>
    private async Task EnsureArmedAsync(DatacenterRecord datacenter, AppUser user, string name, CancellationToken ct)
    {
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.Sdn, null), ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.Sdn, AuditEntityTypes.Datacenter, datacenter.Id,
                new AuditContext { EntityName = name, Datacenter = datacenter, Success = false, Details = ex.Message });
            throw;
        }
    }

    /// <summary>Refusal before the launch: audited, then the error.</summary>
    private async Task<ApiException> RefuseAsync(DatacenterRecord datacenter, AppUser user, string name, IReadOnlyList<string> reasons)
    {
        var refusal = F(Messages.Sdn_Refused, string.Join(Words.Semicolon, reasons.Select(r => r.TrimEnd('.'))));
        await audit.LogAsync(user, AuditActions.Sdn, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = name, Datacenter = datacenter, Success = false, Details = refusal });
        return ApiException.InvalidState(refusal);
    }

    private static JobStep Guarded(JobStep step) => step with { Guard = true };

    /// <summary>
    ///     "Apply" then the check of each node (one step per node, in parallel); <paramref name="unexpected" />: reason to stop when the pending
    ///     changes are not the ones of the job.
    /// </summary>
    private IEnumerable<JobPhase> ApplyPhases(DatacenterRecord datacenter, AppUser user, Func<SdnPageDto, string?> unexpected) =>
    [
        JobPhase.Of(Messages.Sdn_Phase_Apply, [Guarded(ApplyStep(datacenter, user, unexpected))]),
        new(Messages.Sdn_Phase_Control, async ct =>
        {
            inventory.Invalidate(datacenter.Id);
            var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
            return nodes.Select(n => NodeStep(datacenter, n)).ToList();
        }, Parallelism: (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)))
    ];

    /// <summary>Everything read again at job start: a node gone or a bridge removed since the click stops everything, audited.</summary>
    private JobStep CheckStep(DatacenterRecord datacenter, AppUser user, string pending) => new(Messages.Sdn_Phase_Check, async (context, ct) =>
    {
        var page = await ReadPageAsync(datacenter, context.JobId, ct);
        if (SdnRules.ApplyRefusals(page) is { Count: > 0 } reasons)
            throw await RefuseAsync(datacenter, user, Messages.Sdn_Apply, reasons);
        if (SdnRules.PendingFingerprint(page) != pending)
            throw await RefuseAsync(datacenter, user, Messages.Sdn_Apply, [Messages.Sdn_Changed]);
        if (await CutGuestsAsync(datacenter, page, ct) is { Count: > 0 } cut)
            throw await RefuseAsync(datacenter, user, Messages.Sdn_Apply, cut);
        await context.ReportAsync(F(Messages.Sdn_Checked, page.Nodes.Count));
        return null;
    });

    /// <summary>Everything read again at job start: a node gone, a bridge removed, a number or a network taken since the click stops everything, audited.</summary>
    private JobStep VnetCheckStep(DatacenterRecord datacenter, AppUser user, SdnNewVnetRequest request) => new(Messages.Sdn_Phase_Check, async (context, ct) =>
    {
        var page = await ReadPageAsync(datacenter, context.JobId, ct);
        if (SdnRules.NewVnetRefusals(page, request) is { Count: > 0 } reasons)
            throw await RefuseAsync(datacenter, user, request.Vnet.Trim(), reasons);
        await context.ReportAsync(F(Messages.Sdn_Checked, page.Nodes.Count));
        return null;
    });

    /// <summary>Zone created if requested, then the VNet (unless it already exists) and its subnet: each through the armed client, audited.</summary>
    private IReadOnlyList<JobStep> CreateSteps(DatacenterRecord datacenter, AppUser user, SdnNewVnetRequest request, SdnZoneDto zone)
    {
        var steps = new List<JobStep>();
        var dhcp = !string.IsNullOrWhiteSpace(request.DhcpStart) && SdnRules.DhcpPossible(zone);
        if (request.NewZone is not null && !request.ExistingVnet)
        {
            var form = SdnParsers.ZoneForm(new SdnZoneRequest { Name = zone.Name, Type = zone.Type, Bridge = zone.Bridge, Peers = zone.Peers, Dhcp = dhcp }, true, zone.Type);
            var label = zone.Bridge is { } bridge ? F(Messages.Sdn_Step_Zone, zone.Name, bridge) : F(Messages.Sdn_Step_ZoneType, zone.Name, zone.Type);
            steps.Add(Guarded(new JobStep(label, (_, ct) =>
                JobWriteAsync(datacenter, user, zone.Name, Describe("POST", "cluster/sdn/zones", form), w => w.PostAsync("cluster/sdn/zones", form, ct)))));
        }

        var name = request.Vnet.Trim();
        if (!request.ExistingVnet)
        {
            var alias = TextRules.NullIfBlank(request.Alias);
            var vnet = SdnParsers.VnetForm(new SdnVnetRequest { Name = name, Zone = zone.Name, Tag = zone.Type == "simple" ? null : request.Tag, Alias = alias }, true);
            var vnetLabel = zone.Type is "vlan" or "qinq" ? F(Messages.Sdn_Step_Vnet, name, request.Tag) : F(Messages.Sdn_Step_VnetIn, name, zone.Name);
            steps.Add(Guarded(new JobStep(vnetLabel, (_, ct) =>
                JobWriteAsync(datacenter, user, name, Describe("POST", "cluster/sdn/vnets", vnet), w => w.PostAsync("cluster/sdn/vnets", vnet, ct)))));
        }

        var subnet = new SdnSubnetRequest
        {
            Cidr = NetworkAddress.CanonicalNetwork(request.Cidr), Gateway = TextRules.NullIfBlank(request.Gateway),
            DhcpStart = dhcp ? request.DhcpStart?.Trim() : null, DhcpEnd = dhcp ? request.DhcpEnd?.Trim() : null
        };
        var subnetForm = SdnParsers.SubnetForm(subnet, null, simpleZone: zone.Type == "simple");
        var path = $"cluster/sdn/vnets/{E(name)}/subnets";
        steps.Add(Guarded(new JobStep(F(Messages.Sdn_Step_Subnet, subnet.Cidr, name), (_, ct) =>
            JobWriteAsync(datacenter, user, subnet.Cidr, Describe("POST", path, subnetForm), w => w.PostAsync(path, subnetForm, ct)))));
        return steps;
    }

    /// <summary>
    ///     PUT /cluster/sdn: the Proxmox "reloadnetworkall" task, awaited by the job. Networks of the nodes read once more just before: a change
    ///     saved on a node since the check, or in the SDN itself, would leave with it.
    /// </summary>
    private JobStep ApplyStep(DatacenterRecord datacenter, AppUser user, Func<SdnPageDto, string?> unexpected) => new(Messages.Sdn_Step_Apply, async (context, ct) =>
    {
        var page = await ReadPageAsync(datacenter, context.JobId, ct);
        IReadOnlyList<string> reasons = page.Error is { } error ? [error] : [.. SdnRules.UnreachableNodes(page.Nodes), .. SdnRules.NodeNetworkRefusals(page)];
        if (page.Error is null && unexpected(page) is { } other)
            reasons = [.. reasons, other];
        if (reasons.Count > 0)
            throw await RefuseAsync(datacenter, user, Messages.Sdn_Apply, reasons);
        return await JobWriteAsync(datacenter, user, Messages.Sdn_Apply, "PUT cluster/sdn", w => w.PutAsync("cluster/sdn", null, ct));
    });

    /// <summary>One node: all its zones applied ("available"), read again until the "sdn.application.attente" delay; a zone in error fails at once.</summary>
    private JobStep NodeStep(DatacenterRecord datacenter, string node) => new(F(Messages.Sdn_Step_Node, node), async (context, ct) =>
    {
        var seconds = Math.Max(1, settings.GetInteger(SdnSettings.ApplyCheckSeconds));
        await waiter.WaitAsync(context, TimeSpan.FromSeconds(seconds), F(Messages.Sdn_Node_Timeout, node, seconds), async token =>
        {
            var zones = SdnParsers.NodeZones(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{E(node)}/sdn/zones", ct: token));
            if (zones.Where(z => z.Status == "error").Select(z => z.Zone).ToList() is { Count: > 0 } errors)
                throw ApiException.InvalidState(F(Messages.Sdn_Node_Error, node, ObjectList.Block(errors)));
            var waiting = zones.Where(z => !SdnRules.IsApplied(z.Status)).Select(z => z.Zone).ToList();
            return waiting.Count == 0
                ? (true, F(Messages.Sdn_Node_Done, node, zones.Count))
                : (false, F(Messages.Sdn_Node_Waiting, node, ObjectList.Block(waiting)));
        }, ct);
        // Node up to date (VNet bridges in place): Network report read again, the rereads of the nodes are grouped.
        network.RefreshDatacenterInBackground(datacenter);
        return null;
    });

    /// <summary>Write of a job through the armed client, audited on success as on failure; returns the UPID of a task (awaited by the job).</summary>
    private async Task<string?> JobWriteAsync(DatacenterRecord datacenter, AppUser user, string name, string details, Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = name, Datacenter = datacenter, Details = details };
        try
        {
            var upid = await write(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, AuditActions.Sdn, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            logger.LogInformation("SDN de {Datacenter} : {Details} par {User}", datacenter.Name, details, user.Email);
            network.RefreshDatacenterInBackground(datacenter);
            // Task followed (task banner), awaited by the job.
            if (upid is not null)
                await tracker.TrackAsync(datacenter, upid, F(Messages.Sdn_Apply_Title, datacenter.Name), user);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.Sdn, AuditEntityTypes.Datacenter, datacenter.Id,
                context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    // ------------------------------------------------------------------ lecture

    /// <summary>Page read again (node inventory invalidated); an unreadable SDN gives a page in error; <paramref name="ignoreJob" />: the job reading.</summary>
    /// <summary>SDN page; <paramref name="fresh" />: nodes read again without cache (before a write or in the job), never for a plain read.</summary>
    /// <remarks><paramref name="onlyVnet" />: subnets of this VNet only (addresses of a VNet), the page is then not complete.</remarks>
    private async Task<SdnPageDto> ReadPageAsync(DatacenterRecord datacenter, string? ignoreJob, CancellationToken ct, bool fresh = true, string? onlyVnet = null)
    {
        var active = jobs.GetRecent().Where(j => j.DatacenterId == datacenter.Id && !j.IsFinished && j.Id != ignoreJob).ToList();
        var running = active.FirstOrDefault(j => j.Tool == ToolIds.Sdn);
        var page = new SdnPageDto
        {
            Datacenter = datacenter.ToRef(), CheckedAt = time.GetUtcNow(), RunningJobId = running?.Id, RunningJobTitle = running?.Title,
            NetworkJobTitle = active.FirstOrDefault(j => j.Tool is ToolIds.NetworkAlign or ToolIds.Maintenance)?.Title
        };
        var reader = clients.CreateReader(datacenter);
        var pending = new Dictionary<string, string?> { ["pending"] = "1" };
        try
        {
            if (fresh)
                inventory.Invalidate(datacenter.Id);
            var nodesTask = inventory.GetNodesAsync(datacenter, ct);
            var zonesTask = reader.GetAsync<JsonElement>("cluster/sdn/zones", pending, ct);
            var vnetsTask = reader.GetAsync<JsonElement>("cluster/sdn/vnets", pending, ct);
            var vnets = SdnParsers.Vnets(await vnetsTask);
            // Subnets read a few VNets at a time (bulk actions setting), never all at once.
            using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)));
            var subnets = await Task.WhenAll(vnets.Where(v => onlyVnet is null || v.Name == onlyVnet).Select(async v =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    return SdnParsers.Subnets(v.Name, await reader.GetAsync<JsonElement>($"cluster/sdn/vnets/{E(v.Name)}/subnets", pending, ct));
                }
                catch (ApiException) when (v.Change == SdnChange.Deleted)
                {
                    // VNet pending deletion: Proxmox refuses the "pending" read of its subnets; they are read again as applied,
                    // marked deleted (they go away with it), so that the pending counter counts them.
                    try
                    {
                        return SdnParsers.Subnets(v.Name, await reader.GetAsync<JsonElement>($"cluster/sdn/vnets/{E(v.Name)}/subnets", null, ct), SdnChange.Deleted);
                    }
                    catch (ApiException)
                    {
                        return [];
                    }
                }
                finally
                {
                    gate.Release();
                }
            }));
            var guarded = nodeNetwork.GuardedNodes(datacenter.Id);
            var nodes = await BoundedReads.WhenAllAsync([.. (await nodesTask).OrderBy(n => n.Name, StringComparer.Ordinal)],
                settings.GetInteger(OperationsSettings.BulkParallelism), async n => await ReadNodeAsync(reader, n, ct) with { NetworkGuarded = guarded.Contains(n.Name) }, ct);
            var zones = SdnParsers.Zones(await zonesTask);
            var withFree = WithFreeIps(subnets.SelectMany(s => s).ToList(), datacenter);
            // Nothing read: without SDN.Audit, Proxmox returns empty lists without error; the page says so rather than "0 VNet". Without SDN.Allocate:
            // "New VNet" and the menus are greyed out, with a banner.
            var privileges = await SdnPrivilegesAsync(reader, datacenter, logger, ct);
            var ipams = await IdsAsync(reader, "cluster/sdn/ipams", "ipam", ct);
            var dnsServers = await IdsAsync(reader, "cluster/sdn/dns", "dns", ct);
            var auditMissing = zones.Count == 0 && vnets.Count == 0 && SdnRules.AuditMissing(privileges);
            return page with
            {
                Zones = zones, Vnets = vnets, Subnets = withFree, Nodes = nodes, AuditMissing = auditMissing, Ipams = ipams, DnsServers = dnsServers,
                AllocateMissing = !auditMissing && SdnRules.AllocateMissing(privileges)
            };
        }
        catch (ApiException ex)
        {
            logger.LogInformation("SDN de {Datacenter} illisible : {Message}", datacenter.Name, ex.Message);
            return page with { Error = ex.Message };
        }
    }

    /// <summary>Declared IPAMs or DNS servers; unreadable: empty list (the options of a zone are then not checked here).</summary>
    private async Task<IReadOnlyList<string>> IdsAsync(ProxmoxClient reader, string path, string key, CancellationToken ct)
    {
        try
        {
            return SdnParsers.Ids(await reader.GetAsync<JsonElement>(path, ct: ct), key);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("{Path} illisible : {Message}", path, ex.Message);
            return [];
        }
    }

    // ------------------------------------------------------------------ addresses of a VNet (IPAM)

    public async Task<SdnVnetIpsDto> GetVnetIpsAsync(string datacenterId, string vnet, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Subnets of this VNet only: the whole page read those of all VNets to keep only one.
        var page = await ReadPageAsync(datacenter, null, ct, fresh: false, onlyVnet: vnet);
        if (page.Error is { } error)
            throw ApiException.InvalidState(error);
        return await ReadIpsAsync(datacenter, page, vnet, ct);
    }

    public async Task<OperationResult> ReserveIpAsync(string datacenterId, string vnet, SdnIpRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var ip = request.Ip.Trim();
        return await WriteAsync(datacenter, user, vnet, async (page, writer, token) =>
        {
            var ips = await ReadIpsAsync(datacenter, page, vnet, token);
            if (ips.Error is { } unreadable)
                throw ApiException.InvalidState(unreadable);
            if (SdnIpamRules.ReserveError(request, ips.Subnets, ips.Ips) is { } refusal)
                throw ApiException.Validation(refusal);
            List<KeyValuePair<string, string?>> form = [new("zone", ips.Zone), new("ip", ip)];
            if (!string.IsNullOrWhiteSpace(request.Mac))
                form.Add(new("mac", request.Mac.Trim().ToUpperInvariant()));
            await writer.PostAsync($"cluster/sdn/vnets/{E(vnet)}/ips", form, token);
            return $"{F(Messages.Sdn_IpReserved, ip, vnet)} : {Describe("POST", $"cluster/sdn/vnets/{vnet}/ips", form)}";
        }, ct);
    }

    public async Task<OperationResult> ReleaseIpAsync(string datacenterId, string vnet, SdnIpRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var ip = request.Ip.Trim();
        return await WriteAsync(datacenter, user, vnet, async (page, writer, token) =>
        {
            var ips = await ReadIpsAsync(datacenter, page, vnet, token);
            if (ips.Error is { } unreadable)
                throw ApiException.InvalidState(unreadable);
            if (SdnIpamRules.ReleaseError(request, ips.Subnets, ips.Ips, ips.Unlisted) is { } refusal)
                throw ApiException.InvalidState(refusal);
            // Zone without DHCP: Proxmox does not list its addresses; the typed address is sent as is (Proxmox refuses one it does not have).
            var entry = ips.Ips.FirstOrDefault(i => NetworkAddress.Bare(i.Ip) == ip);
            var query = new Dictionary<string, string?> { ["zone"] = ips.Zone, ["ip"] = ip };
            if ((entry?.Mac ?? TextRules.NullIfBlank(request.Mac)?.ToUpperInvariant()) is { Length: > 0 } mac)
                query["mac"] = mac;
            await writer.DeleteAsync($"cluster/sdn/vnets/{E(vnet)}/ips", query, token);
            return $"{F(Messages.Sdn_IpReleased, ip, vnet)} : DELETE cluster/sdn/vnets/{vnet}/ips zone={ips.Zone} ip={ip}";
        }, ct);
    }

    /// <summary>
    ///     Addresses of a VNet: the IPAM of its zone ("pve" by default) read by GET cluster/sdn/ipams/{ipam}/status; an external IPAM (netbox,
    ///     phpipam) or an unreadable one is reported, the list stays empty.
    /// </summary>
    private async Task<SdnVnetIpsDto> ReadIpsAsync(DatacenterRecord datacenter, SdnPageDto page, string vnet, CancellationToken ct)
    {
        var found = page.Vnets.FirstOrDefault(v => v.Name == vnet) ?? throw ApiException.NotFound(F(Messages.Sdn_NotFound, vnet));
        var zone = page.Zones.FirstOrDefault(z => z.Name == found.Zone);
        var ipam = zone?.Ipam ?? "pve";
        var subnets = page.Subnets.Where(s => s.Vnet == vnet && s.Change != SdnChange.Deleted).ToList();
        var dto = new SdnVnetIpsDto { Vnet = vnet, Zone = found.Zone, Ipam = ipam, Subnets = subnets, Unlisted = zone is { Dhcp: false } };
        var reader = clients.CreateReader(datacenter);
        try
        {
            if (ipam != "pve" && SdnParsers.IpamType(await reader.GetAsync<JsonElement>($"cluster/sdn/ipams/{E(ipam)}", ct: ct)) is { } type && type != "pve")
                return dto with { Error = F(Messages.Sdn_IpamNotPve, ipam) };
            var status = await reader.GetAsync<JsonElement>($"cluster/sdn/ipams/{E(ipam)}/status", ct: ct);
            var ips = SdnParsers.IpamStatus(status, vnet, [.. subnets.Select(s => s.Cidr)]);
            return dto with { Ips = ips, FirstFree = SdnIpamRules.FirstFree(subnets, ips) };
        }
        catch (ApiException ex)
        {
            logger.LogInformation("IPAM {Ipam} de {Vnet} illisible : {Message}", ipam, vnet, ex.Message);
            return dto with { Error = F(Messages.Sdn_IpamUnreadable, ex.Message) };
        }
    }

    /// <summary>Free IPs of each subnet, from the last read of the Network report; unknown if it is not reliable.</summary>
    private List<SdnSubnetDto> WithFreeIps(List<SdnSubnetDto> subnets, DatacenterRecord datacenter)
    {
        var taken = network.LatestFacts(datacenter.Id) is { } facts ? NewVmRules.UsedIps(facts) : null;
        if (taken is null)
            return subnets;
        var percent = settings.GetInteger(SdnSettings.FreeIpsWarningPercent);
        return [.. subnets.Select(s => SdnSubnetRules.Free(s.Cidr, s.Gateway, s.DhcpRanges, taken) is var (free, total)
            ? s with { FreeIps = free, TotalIps = total, FreeLow = SdnSubnetRules.IsLow(free, total, (int)percent) }
            : s)];
    }

    /// <summary>
    ///     Token privileges on the SDN zones (GET /access/permissions?path=/sdn/zones), null if they cannot be read: the SDN page and
    ///     Health ("SDN.Audit right missing") compare them with <see cref="SdnRules.AuditPrivilege" />.
    /// </summary>
    internal static async Task<IReadOnlySet<string>?> SdnPrivilegesAsync(ProxmoxClient reader, DatacenterRecord datacenter, ILogger logger, CancellationToken ct)
    {
        try
        {
            return await TokenPrivileges.ReadAsync(reader, SdnRules.AuditPath, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Droits SDN du jeton de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return null;
        }
    }

    /// <summary>One node: its bridges and the state of its zones; offline or unreadable, stated as is.</summary>
    private static async Task<SdnNodeDto> ReadNodeAsync(ProxmoxClient reader, NodeSummary node, CancellationToken ct)
    {
        if (!node.Online)
            return new SdnNodeDto { Name = node.Name };
        try
        {
            var network = reader.GetEnvelopeAsync($"nodes/{E(node.Name)}/network", ct);
            var zones = reader.GetAsync<JsonElement>($"nodes/{E(node.Name)}/sdn/zones", ct: ct);
            await Task.WhenAll(network, zones);
            var envelope = await network;
            var data = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var read) ? read : default;
            return SdnParsers.Node(node.Name, SdnParsers.Bridges(data), SdnParsers.NodeZones(await zones)) with
            {
                NetworkPending = NetworkAlignmentService.HasPendingChanges(envelope), Networks = SdnParsers.Networks(data)
            };
        }
        catch (ApiException ex)
        {
            return new SdnNodeDto { Name = node.Name, Online = true, Error = ex.Message };
        }
    }
}
