using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Coffre;
using System.Collections.Concurrent;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface INodeHardwareService
{
    /// <summary>
    ///     Registered card (without password) and hardware read by it: power, model, firmwares compared to the catalog (Redfish;
    ///     IPMI only gives the power), VMs running on the node.
    /// </summary>
    Task<NodeHardwareDto> GetAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>Nodes of the datacenter that have a registered management card (read-only, without reaching the cards).</summary>
    Task<IReadOnlySet<string>> NodesWithCardAsync(string datacenterId, CancellationToken ct);

    /// <summary>Saves the management card of the node (password encrypted; empty: kept), audited; returns the hardware read again.</summary>
    Task<NodeHardwareDto> SaveCardAsync(string datacenterId, string node, ManagementCardRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "Test": reads the entered card (Redfish: power and model; IPMI: power) without saving anything; empty
    ///     password: that of the registered card. Audited, failure included.
    /// </summary>
    Task<ManagementCardTestDto> TestCardAsync(string datacenterId, string node, ManagementCardRequest request, AppUser user, CancellationToken ct);

    /// <summary>Removes the management card of the node, audited.</summary>
    Task DeleteCardAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Starts the powered-off host through its card (Redfish Reset "On", IPMI power up): datacenter arming, audit (refusals included);
    ///     returns the hardware read again.
    /// </summary>
    Task<NodeHardwareDto> PowerOnAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>Why <see cref="PowerOnAsync" /> would refuse this node whatever its card says: in maintenance, or being removed; null otherwise.</summary>
    string? StartRefusal(string datacenterId, string node);

    /// <summary>
    ///     Cleanly shuts down the powered-on host through its card (Redfish Reset "GracefulShutdown", IPMI soft: ACPI shutdown); refused if VMs
    ///     are running on it. Arming, audit (refusals included); returns the hardware read again.
    /// </summary>
    Task<NodeHardwareDto> PowerOffAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Cold-restarts a frozen node (powered on according to its card, silent for Proxmox): IPMI "power cycle", Redfish "PowerCycle" (otherwise
    ///     "ForceRestart"). Refused if it still answers the API or holds visible running VMs. Arming, NodePowerCycle audit (refusals included).
    ///     <paramref name="frozenByLinks" />: node that the reading of the corosync links has just said isolated and frozen ("Set up" of the lost
    ///     quorum); "online" in the inventory is not a reason to refuse there, running VMs are.
    /// </summary>
    Task<NodeHardwareDto> PowerCycleAsync(string datacenterId, string node, AppUser user, CancellationToken ct, bool frozenByLinks = false);

    /// <summary>
    ///     Latest entries of the card event log, the most recent first (number: Settings): SEL in IPMI, LogServices
    ///     in Redfish (SEL, otherwise IML or IEL). Read-only, without arming or audit.
    /// </summary>
    Task<IReadOnlyList<HardwareEventDto>> EventsAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>
    ///     Updates the chosen firmwares (all those to update by default). Empty node: a job (one firmware at a time, SimpleUpdate,
    ///     task followed, then restart of the host if an update is waiting for it). Running VMs: refusal, unless "Empty then update"
    ///     (<see cref="FirmwareUpdateRequest.Drain" />) which launches the node Maintenance with the firmwares instead of the packages. Arming,
    ///     audit.
    /// </summary>
    Task<JobDto> UpdateFirmwareAsync(string datacenterId, string node, FirmwareUpdateRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Hardware of a host, outside Proxmox, through its management card (iDRAC, iLO, Redfish; IPMI alone for an old server): card registered
///     per node (password encrypted, never returned or written to a log), Redfish reading (system, firmware inventory) compared to the
///     catalog of Settings or power read through IPMI, start and clean shutdown of the host, firmware update (alone, or
///     with the node first emptied by Maintenance). Every action goes through <see cref="IRedfishClient.PostAsync" /> or
///     <see cref="IIpmiClient.ControlAsync" /> (arming veto) and is audited, success and failure.
/// </summary>
internal sealed class NodeHardwareService(
    IDbContextFactory<WilcoDbContext> contexts,
    IEncryptionService encryption,
    ICoffreSecrets coffre,
    Microsoft.Extensions.Options.IOptions<Wilco.Api.Configuration.WilcoOptions> options,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IRedfishClient redfish,
    IIpmiClient ipmi,
    NodeFirmwareSteps firmware,
    IMaintenanceService maintenance,
    MaintenanceRegistry maintenances,
    IJobRunner jobs,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<NodeHardwareService> logger,
    IAccessContext access,
    EndpointUrlRules urls) : INodeHardwareService
{
    /// <summary>Entered address of the card: never the loopback, a link-local or metadata (its password would go there).</summary>
    private Task EnsureCardAddressAllowedAsync(ManagementCardRequest request, CancellationToken ct) =>
        urls.EnsureHostAllowedAsync(request.Kind == ManagementCardKind.Ipmi
            ? NodeHardwareRules.IpmiEndpointOf(request.Address)?.Host
            : NodeHardwareRules.RootOf(request.Address)?.Host, ct);

    /// <summary>
    ///     Running VMs named in a refusal: only those the person sees, the others counted ("2 other VMs"); member node of an
    ///     object group: never the name of a VM outside their rights.
    /// </summary>
    private string RunningNames(IReadOnlyList<GuestSummary> running)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        var seen = running.Where(g => scope.CoversGuest(g.DatacenterId, g.VmId, g.Pool)).Select(g => g.Name).Take(5).ToList();
        var hidden = running.Count(g => !scope.CoversGuest(g.DatacenterId, g.VmId, g.Pool));
        return ObjectList.Block(hidden > 0 ? [.. seen, GuestMask.Others(hidden)] : seen);
    }

    /// <summary>
    ///     Shutdown of a host through its card without the whole datacenter (member node): refused if Ceph is there or unreadable, like the
    ///     "Shut down" step of maintenance: without noout, Ceph rebalances the whole cluster, others' VMs included.
    /// </summary>
    private async Task EnsureShutdownScopeAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        if (access.Scope(Capabilities.NodesMaintenance).CoversDatacenter(datacenter.Id))
            return;
        var ceph = await CephReader.ReadAsync(clients.CreateReader(datacenter), await inventory.GetNodesAsync(datacenter, ct), CephParts.Flags, ct);
        if (CephPresenceRules.Of(ceph.Installed, ceph.Error, seenPresent: false) != CephPresence.Absent)
            throw ApiException.Forbidden(F(Messages.Maintenance_Scope_WholeDatacenter, Messages.Hardware_PowerOffLabel, Messages.Maintenance_Scope_ReasonCephDown));
    }

    /// <summary>Running update job per node: two clicks never launch two updates of the same host.</summary>
    private static readonly ConcurrentDictionary<(string DatacenterId, string Node), string> _Active = new();

    private static readonly SemaphoreSlim _Launch = new(1, 1);

    // --- Lecture ---

    public async Task<IReadOnlySet<string>> NodesWithCardAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NodeManagementCards.AsNoTracking().Where(c => c.DatacenterId == datacenterId).Select(c => c.Node).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
    }

    public async Task<NodeHardwareDto> GetAsync(string datacenterId, string node, CancellationToken ct)
    {
        var (datacenter, row) = await LoadAsync(datacenterId, node, ct);
        return await ReadDtoAsync(datacenter, node, row, ct);
    }

    private async Task<NodeHardwareDto> ReadDtoAsync(DatacenterRecord datacenter, string node, NodeManagementCardRow? row, CancellationToken ct)
    {
        var running = (await RunningAsync(datacenter, node, ct)).Count;
        if (row is null)
            return new NodeHardwareDto { ActiveJobId = ActiveJob(datacenter.Id, node), Maintenance = maintenances.Active(datacenter.Id, node)?.Title, RunningGuests = running };
        // Listed offline by Proxmox (not only absent, as during "Add a node"): the forced restart is offered.
        // Silent datacenter: the Proxmox list is unreadable, the card is read anyway (online by default).
        var online = true;
        try
        {
            online = !(await inventory.GetNodesAsync(datacenter, ct)).Any(n => n.Name == node && !n.Online);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nœuds de {Datacenter} illisibles pendant la lecture de la carte de {Node} : {Message}", datacenter.Name, node, ex.Message);
        }

        var unread = new NodeHardwareDto
        {
            Card = ToDto(row), ActiveJobId = ActiveJob(datacenter.Id, node), Maintenance = maintenances.Active(datacenter.Id, node)?.Title, RunningGuests = running,
            ProxmoxOnline = online
        };
        try
        {
            if (row.Kind == ManagementCardKind.Ipmi)
            {
                var power = await ipmi.PowerAsync(firmware.IpmiTarget(datacenter, row), ct);
                return unread with
                {
                    Card = await PinnedAsync(datacenter, node, row, ct), Read = true, Power = power, CanPowerOn = power == HostPowerState.Off,
                    CanPowerOff = power == HostPowerState.On
                };
            }

            var reading = await firmware.ReadAsync(firmware.Target(datacenter, row), withInventory: true, ct);
            return unread with
            {
                Card = await PinnedAsync(datacenter, node, row, ct),
                Read = true, Power = reading.Power, Model = reading.Model, SerialNumber = reading.Serial, Firmwares = NodeHardwareRules.Rows(reading.Items, firmware.Catalog()),
                CanPowerOn = reading.Reset is { } reset && NodeHardwareRules.CanPowerOn(reading.Power, reset.Allowed),
                CanPowerOff = reading.Reset is { } off && NodeHardwareRules.CanPowerOff(reading.Power, off.Allowed)
            };
        }
        catch (Exception ex) when (ex is RedfishException or IpmiException)
        {
            logger.LogInformation("Matériel de {Node} ({Datacenter}) illisible : {Message}", node, datacenter.Name, ex.Message);
            return unread with { Error = ex.Message };
        }
    }

    /// <summary>
    ///     VMs of the node that may be running, "unknown" included (a node not yet in the cluster has none); unreadable inventory: none counted.
    /// </summary>
    private async Task<IReadOnlyList<GuestSummary>> RunningAsync(DatacenterRecord datacenter, string node, CancellationToken ct, bool fresh = false)
    {
        try
        {
            if (fresh)
                inventory.Invalidate(datacenter.Id);
            return NodeHardwareRules.GuestsThatMayRun(await inventory.GetGuestsAsync(datacenter, ct), node);
        }
        catch (ApiException ex) when (!fresh)
        {
            logger.LogDebug("VM de {Node} illisibles : {Message}", node, ex.Message);
            return [];
        }
    }

    /// <summary>
    ///     Stop through the card of an online node in the cluster: one stop at a time, so refused while another operation stops or restarts nodes
    ///     (<see cref="ClusterNodeOpsRules.Conflicts" />, <paramref name="ownJob" /> left aside), then if the guard of a maintenance refuses it: quorum lost
    ///     (the remaining nodes, frozen, would fence themselves with their HA VMs), Ceph, network change waiting on the node.
    /// </summary>
    private async Task<string?> StopRefusalAsync(DatacenterRecord datacenter, string node, CancellationToken ct, string? ownJob = null) =>
        jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenter.Id && !j.IsFinished && j.Id != ownJob && ClusterNodeOpsRules.Conflicts(j.Tool)) is { } running
            ? F(Messages.ClusterPower_Busy, running.Title)
            : await maintenance.NodeStopRefusalAsync(datacenter, node, ct);

    /// <summary>
    ///     Just before the restart that ends a firmware update launched alone: the node must still be empty (a VM may have been
    ///     created, started or placed there by HA during the updates) and its stop must not lose the quorum (another node may have gone down).
    /// </summary>
    private async Task<string?> RestartRefusalAsync(DatacenterRecord datacenter, string node, CancellationToken ct) =>
        await RunningAsync(datacenter, node, ct, fresh: true) is { Count: > 0 } running
            ? F(Messages.Hardware_RestartGuests, ObjectList.Block(running.Select(g => g.Name).Take(5)))
            : await StopRefusalAsync(datacenter, node, ct, ActiveJob(datacenter.Id, node));

    // --- Carte ---

    /// <summary>One change at a time per card: the password of one save never goes to the vault with the address of another.</summary>
    private static readonly KeyedLocks _CardLocks = new();

    public async Task<NodeHardwareDto> SaveCardAsync(string datacenterId, string node, ManagementCardRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var turn = await _CardLocks.EnterAsync($"{datacenterId}|{node}", ct);
        var (datacenter, saved) = await LoadAsync(datacenterId, node, ct);
        // The card address sets where its password goes at the next "Power on": armed like every write of a production datacenter.
        await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.NodeManagementCard, null), ct);
        if (NodeHardwareValidator.Validate(request, saved is null ? null : ToDto(saved)) is { } error)
            throw ApiException.Validation(error);
        await EnsureCardAddressAllowedAsync(request, ct);
        var unpinned = false;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var row = await db.NodeManagementCards.FirstOrDefaultAsync(c => c.DatacenterId == datacenter.Id && c.Node == node, ct);
            // Password entered: to the connector vault once the database has accepted the row, and before the commit (a refused row leaves the
            // vault as it is, a vault that does not write saves nothing); column empty except in a rollback to a version without a vault
            // (Wilco:VaultBackToDatabase). Not entered: the one kept (vault, or column not yet transferred).
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var typed = !string.IsNullOrEmpty(request.Password);
            var password = typed ? options.Value.VaultBackToDatabase ? encryption.Encrypt(request.Password!)! : "" : row?.Password ?? "";
            if (row is null)
            {
                row = new NodeManagementCardRow
                {
                    DatacenterId = datacenter.Id, Node = node, Address = request.Address.Trim(), Username = request.Username.Trim(), Password = password
                };
                db.NodeManagementCards.Add(row);
            }

            // Other destination (type or normalized address, not just the text): other host, its fingerprint will be kept at the first contact.
            if (!NodeHardwareRules.SameDestination(row.Kind, row.Address, request.Kind, request.Address))
            {
                unpinned = row.CertificateFingerprint is not null;
                (row.CertificateFingerprint, row.CertificatePinnedAt, row.PresentedFingerprint, row.PresentedAt) = (null, null, null, null);
            }
            (row.Kind, row.Address, row.Username, row.Password, row.UpdatedAt, row.UpdatedBy) =
                (request.Kind, request.Address.Trim(), request.Username.Trim(), password, time.GetUtcNow(), user.Email);
            await db.SaveChangesAsync(ct);
            if (typed)
                coffre.WriteCard(datacenter.Id, node, request.Kind, request.Address.Trim(), request.Password!);
            await transaction.CommitAsync(ct);
            saved = row;
        }

        await audit.LogAsync(user, AuditActions.NodeManagementCard, AuditEntityTypes.Node, node, new AuditContext
        {
            EntityName = node, Datacenter = datacenter,
            Detail = AuditDetail.Of(unpinned ? nameof(Messages.AuditText_Hw_AddedUnpinned) : nameof(Messages.AuditText_Hw_Added),
                NodeHardwareRules.KindName(request.Kind), request.Address.Trim(), request.Username.Trim(),
                AuditDetail.Of(string.IsNullOrEmpty(request.Password) ? nameof(Messages.AuditText_Hw_PasswordKept) : nameof(Messages.AuditText_Hw_PasswordChanged)))
        });
        return await ReadDtoAsync(datacenter, node, saved, ct);
    }

    public async Task<ManagementCardTestDto> TestCardAsync(string datacenterId, string node, ManagementCardRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (datacenter, saved) = await LoadAsync(datacenterId, node, ct);
        if (NodeHardwareValidator.Validate(request, saved is null ? null : ToDto(saved)) is { } error)
            throw ApiException.Validation(error);
        await EnsureCardAddressAllowedAsync(request, ct);
        // Temporary card, never saved: the entered password is encrypted like that of a card (the reading decrypts it).
        var card = new NodeManagementCardRow
        {
            DatacenterId = datacenter.Id, Node = node, Kind = request.Kind, Address = request.Address.Trim(), Username = request.Username.Trim(),
            Password = string.IsNullOrEmpty(request.Password) ? saved!.Password : encryption.Encrypt(request.Password)!,
            // Same destination (type and normalized address): the kept fingerprint applies to the test too.
            CertificateFingerprint = saved is not null && NodeHardwareRules.SameDestination(saved.Kind, saved.Address, request.Kind, request.Address)
                ? saved.CertificateFingerprint : null
        };
        var context = new AuditContext { EntityName = node, Datacenter = datacenter };
        var label = $"{NodeHardwareRules.KindName(card.Kind)} · {card.Address}";
        try
        {
            ManagementCardTestDto result;
            if (card.Kind == ManagementCardKind.Ipmi)
                result = new ManagementCardTestDto { Ok = true, Power = await ipmi.PowerAsync(firmware.IpmiTarget(datacenter, card), ct) };
            else
            {
                var reading = await firmware.ReadAsync(firmware.Target(datacenter, card, remember: false), withInventory: false, ct);
                result = new ManagementCardTestDto { Ok = true, Power = reading.Power, Model = reading.Model };
            }

            await audit.LogAsync(user, AuditActions.NodeManagementCardTest, AuditEntityTypes.Node, node, context with { Details = label });
            return result;
        }
        catch (Exception ex) when (ex is RedfishException or IpmiException)
        {
            logger.LogInformation("Test de la carte de {Node} ({Datacenter}) : {Message}", node, datacenter.Name, ex.Message);
            await audit.LogAsync(user, AuditActions.NodeManagementCardTest, AuditEntityTypes.Node, node, context with { Success = false, Detail = AuditDetail.Failure(label, ex.Message) });
            return new ManagementCardTestDto { Error = ex.Message };
        }
    }

    public async Task DeleteCardAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        using var turn = await _CardLocks.EnterAsync($"{datacenterId}|{node}", ct);
        var (datacenter, row) = await LoadAsync(datacenterId, node, ct);
        await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.NodeManagementCard, null), ct);
        if (row is null)
            throw ApiException.NotFound(F(Messages.Hardware_NoCard, node));
        await using (var db = await contexts.CreateDbContextAsync(ct))
            await db.NodeManagementCards.Where(c => c.DatacenterId == datacenter.Id && c.Node == node).ExecuteDeleteAsync(ct);
        coffre.EraseCard(datacenter.Id, node);
        await audit.LogAsync(user, AuditActions.NodeManagementCard, AuditEntityTypes.Node, node, new AuditContext
        {
            EntityName = node, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Hw_Removed), NodeHardwareRules.KindName(row.Kind), row.Address)
        });
    }

    // --- Alimentation ---

    public string? StartRefusal(string datacenterId, string node) => maintenances.StartRefusal(datacenterId, node);

    public Task<NodeHardwareDto> PowerOnAsync(string datacenterId, string node, AppUser user, CancellationToken ct) =>
        PowerAsync(datacenterId, node, on: true, user, ct);

    public Task<NodeHardwareDto> PowerOffAsync(string datacenterId, string node, AppUser user, CancellationToken ct) =>
        PowerAsync(datacenterId, node, on: false, user, ct);

    public async Task<IReadOnlyList<HardwareEventDto>> EventsAsync(string datacenterId, string node, CancellationToken ct)
    {
        var (datacenter, row) = await LoadAsync(datacenterId, node, ct);
        if (row is null)
            throw ApiException.InvalidState(F(Messages.Hardware_NoCard, node));
        var count = (int)Math.Clamp(settings.GetInteger(MaterielSettings.EventCount), 1, 100);
        try
        {
            return row.Kind == ManagementCardKind.Ipmi
                ? await ipmi.EventsAsync(firmware.IpmiTarget(datacenter, row), count, ct)
                : await RedfishEventsAsync(firmware.Target(datacenter, row), count, ct);
        }
        catch (Exception ex) when (ex is RedfishException or IpmiException)
        {
            throw ApiException.ConnectorUnavailable(ex.Message);
        }
    }

    /// <summary>Logs of the first Manager then of the first System; a resource without a log (or refused) is skipped.</summary>
    private async Task<IReadOnlyList<HardwareEventDto>> RedfishEventsAsync(RedfishTarget target, int count, CancellationToken ct)
    {
        var root = await redfish.GetAsync(target, NodeHardwareRules.ServiceRoot, ct);
        var services = new List<string>();
        foreach (var collection in new[] { RedfishJson.Link(root, "Managers"), RedfishJson.Link(root, "Systems") })
        {
            if (collection is null)
                continue;
            try
            {
                if (RedfishJson.Members(await redfish.GetAsync(target, collection, ct)) is not [var first, ..]
                    || RedfishJson.Link(await redfish.GetAsync(target, first, ct), "LogServices") is not { } logs)
                    continue;
                services.AddRange(RedfishJson.Members(await redfish.GetAsync(target, logs, ct)));
            }
            catch (RedfishException ex) when (ex.Status is not null && !ex.CertificateChanged)
            {
                logger.LogDebug("Journaux Redfish de {Node} : {Collection} passé ({Message})", target.Node, collection, ex.Message);
            }
        }

        if (HardwareEventRules.PickLogService(services) is not { } service)
            return [];
        var log = await redfish.GetAsync(target, service, ct);
        return HardwareEventRules.RedfishEntries(await redfish.GetAsync(target, RedfishJson.Link(log, "Entries") ?? $"{service}/Entries", ct), count);
    }

    public async Task<NodeHardwareDto> PowerCycleAsync(string datacenterId, string node, AppUser user, CancellationToken ct, bool frozenByLinks = false)
    {
        var (datacenter, row) = await LoadAsync(datacenterId, node, ct);
        var context = new AuditContext { EntityName = node, Datacenter = datacenter };
        try
        {
            if (row is null)
                throw ApiException.InvalidState(F(Messages.Hardware_NoCard, node));
            // Silent for Proxmox does not mean frozen while it is being updated: a cold restart would cut the packages or the firmware halfway.
            if (maintenances.Active(datacenter.Id, node) is { } working)
                throw ApiException.InvalidState(F(Messages.Hardware_PowerCycleMaintenance, node, working.Title));
            if (ActiveJob(datacenter.Id, node) is not null)
                throw ApiException.InvalidState(F(Messages.Hardware_UpdateRunning, node));
            inventory.Invalidate(datacenter.Id);
            if (NodeHardwareRules.PowerCycleRefusal(await inventory.GetNodesAsync(datacenter, ct), node, frozenByLinks) is { } refusal)
                throw ApiException.InvalidState(refusal);
            if (await RunningAsync(datacenter, node, ct, fresh: true) is { Count: > 0 } running)
                throw ApiException.InvalidState(F(Messages.Hardware_PowerCycleGuests, node, RunningNames(running)));
            AuditDetail details;
            if (row.Kind == ManagementCardKind.Ipmi)
            {
                var target = firmware.IpmiTarget(datacenter, row);
                if (await ipmi.PowerAsync(target, ct) != HostPowerState.On)
                    throw ApiException.InvalidState(F(Messages.Hardware_NotOn, node));
                await ipmi.CycleAsync(target, user, ct);
                details = AuditDetail.Of(nameof(Messages.AuditText_Hw_Chassis), "power cycle", target.Host, target.Port);
            }
            else
            {
                var target = firmware.Target(datacenter, row);
                var reading = await firmware.ReadAsync(target, withInventory: false, ct);
                if (reading.Power != HostPowerState.On)
                    throw ApiException.InvalidState(F(Messages.Hardware_NotOn, node));
                if (reading.Reset is not { } reset || NodeHardwareRules.ColdRestartType(reset.Allowed) is not { } type)
                    throw ApiException.InvalidState(F(Messages.Hardware_NoPowerCycle, node));
                await redfish.PostAsync(target, reset.Target, new Dictionary<string, string> { ["ResetType"] = type }, user, ct);
                details = AuditDetail.Of(nameof(Messages.AuditText_Hw_Reset), type, NodeHardwareRules.KindName(row.Kind), row.Address);
            }

            await audit.LogAsync(user, AuditActions.NodePowerCycle, AuditEntityTypes.Node, node, context with { Detail = details });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.NodePowerCycle, AuditEntityTypes.Node, node,
                context with { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_NodeSsh_Refused), ex.Message) });
            throw;
        }
        catch (Exception ex) when (ex is RedfishException or IpmiException)
        {
            await audit.LogAsync(user, AuditActions.NodePowerCycle, AuditEntityTypes.Node, node, context with { Success = false, Details = ex.Message });
            throw ApiException.ConnectorUnavailable(ex.Message);
        }

        inventory.Invalidate(datacenter.Id);
        return await ReadDtoAsync(datacenter, node, row, ct);
    }

    /// <summary>
    ///     Start (host off) or clean shutdown (host on, no running VM) through the card: Redfish Reset "On" or
    ///     "GracefulShutdown", IPMI power up or soft. Audited under NodePowerOn or NodeShutdown, refusals included.
    /// </summary>
    private async Task<NodeHardwareDto> PowerAsync(string datacenterId, string node, bool on, AppUser user, CancellationToken ct)
    {
        var (datacenter, row) = await LoadAsync(datacenterId, node, ct);
        var action = on ? AuditActions.NodePowerOn : AuditActions.NodeShutdown;
        var context = new AuditContext { EntityName = node, Datacenter = datacenter };
        try
        {
            if (!on)
                await EnsureShutdownScopeAsync(datacenter, ct);
            if (row is null)
                throw ApiException.InvalidState(F(Messages.Hardware_NoCard, node));
            // Off because somebody works on it: not started under their hands, whoever asks (person, schedule, fix of Health).
            if (on && maintenances.StartRefusal(datacenter.Id, node) is { } held)
                throw ApiException.InvalidState(held);
            if (!on && ActiveJob(datacenter.Id, node) is not null)
                throw ApiException.InvalidState(F(Messages.Hardware_UpdateRunning, node));
            // Held until the order is noted: two stops asked together never check the cluster as if the other did not exist.
            using var reserved = on ? null : maintenances.Reserve(datacenter);
            if (!on && await StopRefusalAsync(datacenter, node, ct) is { } refused)
                throw ApiException.InvalidState(refused);
            if (!on && await RunningAsync(datacenter, node, ct, fresh: true) is { Count: > 0 } running)
                throw ApiException.InvalidState(F(Messages.Hardware_PowerOffGuests, node, RunningNames(running)));
            var wanted = on ? HostPowerState.Off : HostPowerState.On;
            AuditDetail details;
            if (row.Kind == ManagementCardKind.Ipmi)
            {
                var target = firmware.IpmiTarget(datacenter, row);
                if (await ipmi.PowerAsync(target, ct) != wanted)
                    throw ApiException.InvalidState(F(on ? Messages.Hardware_NotOff : Messages.Hardware_NotOn, node));
                await NoteStopAsync(datacenter, node, !on, () => ipmi.ControlAsync(target, on, user, ct));
                details = AuditDetail.Of(nameof(Messages.AuditText_Hw_Chassis), on ? "power up" : "soft", target.Host, target.Port);
            }
            else
            {
                var target = firmware.Target(datacenter, row);
                var reading = await firmware.ReadAsync(target, withInventory: false, ct);
                if (reading.Power != wanted)
                    throw ApiException.InvalidState(F(on ? Messages.Hardware_NotOff : Messages.Hardware_NotOn, node));
                var allowed = reading.Reset is { } reset && (on ? NodeHardwareRules.CanPowerOn(reading.Power, reset.Allowed) : NodeHardwareRules.CanPowerOff(reading.Power, reset.Allowed));
                if (!allowed)
                    throw ApiException.InvalidState(F(on ? Messages.Hardware_NoPowerOn : Messages.Hardware_NoPowerOff, node));
                var type = on ? "On" : "GracefulShutdown";
                await NoteStopAsync(datacenter, node, !on,
                    () => redfish.PostAsync(target, reading.Reset!.Target, new Dictionary<string, string> { ["ResetType"] = type }, user, ct));
                details = AuditDetail.Of(nameof(Messages.AuditText_Hw_Reset), type, NodeHardwareRules.KindName(row.Kind), row.Address);
            }

            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context with { Detail = details });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context with { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_NodeSsh_Refused), ex.Message) });
            throw;
        }
        catch (Exception ex) when (ex is RedfishException or IpmiException)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context with { Success = false, Details = ex.Message });
            throw ApiException.ConnectorUnavailable(ex.Message);
        }

        inventory.Invalidate(datacenter.Id);
        return await ReadDtoAsync(datacenter, node, row, ct);
    }

    /// <summary>
    ///     Order to the card, noted if it stops the node (<see cref="MaintenanceRegistry.CardStopSent" />): taken by the card, or left without an answer
    ///     (it may have been taken), by the card or by the remote connector. A refusal, by the card or by the arming, is not an order.
    /// </summary>
    private async Task NoteStopAsync(DatacenterRecord datacenter, string node, bool stops, Func<Task> order)
    {
        try
        {
            await order();
        }
        catch (Exception ex) when (stops && ex is IpmiException or RedfishException { Status: null } or UnknownOutcomeException)
        {
            maintenances.CardStopSent(datacenter.Id, node);
            throw;
        }

        if (stops)
            maintenances.CardStopSent(datacenter.Id, node);
    }

    // --- Firmware update ---

    public async Task<JobDto> UpdateFirmwareAsync(string datacenterId, string node, FirmwareUpdateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (datacenter, row) = await LoadAsync(datacenterId, node, ct);
        var context = new AuditContext { EntityName = node, Datacenter = datacenter };
        await _Launch.WaitAsync(ct);
        try
        {
            if (row is null)
                throw ApiException.InvalidState(F(Messages.Hardware_NoCard, node));
            if (ActiveJob(datacenter.Id, node) is not null)
                throw ApiException.InvalidState(F(Messages.Hardware_UpdateRunning, node));
            // Refused outright (the job checks it again and audits it too): nothing is read on the card without arming.
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.FirmwareUpdate, ct);
            var plan = await firmware.PlanAsync(datacenter, node, request, ct);
            if (plan.Rows.Count == 0)
                throw ApiException.InvalidState(F(Messages.Hardware_NothingToUpdate, node));
            if (plan.Reading.SimpleUpdate is null)
                throw ApiException.InvalidState(F(Messages.Hardware_NoUpdateService, node));

            JobDto job;
            if (await RunningAsync(datacenter, node, ct, fresh: true) is { Count: > 0 } running)
            {
                // Running VMs: refusal, unless "Empty then update" (node Maintenance, firmwares instead of packages).
                if (!request.Drain)
                    throw ApiException.InvalidState(F(Messages.Hardware_GuestsRunning, node, RunningNames(running)));
                job = await maintenance.StartFirmwareAsync(datacenter.Id, node, request, plan.Labels, user, ct);
            }
            else
            {
                // Restart through the card at the end (BIOS, controllers…): the guard of the shutdown (Maintenance has its own).
                using var reserved = maintenances.Reserve(datacenter);
                if (NodeFirmwareSteps.MayNeedRestart(plan) && await StopRefusalAsync(datacenter, node, ct) is { } refused)
                    throw ApiException.InvalidState(refused);
                var pending = new ConcurrentQueue<string>();
                List<JobStep> steps = [firmware.EmptyStep(datacenter, node), .. firmware.UpdateSteps(plan, user, pending)];
                if (NodeFirmwareSteps.MayNeedRestart(plan))
                    steps.Add(firmware.RestartStep(plan, user, pending, token => RestartRefusalAsync(datacenter, node, token),
                        () => maintenances.CardStopSent(datacenter.Id, node)));
                job = await jobs.StartAsync(ToolIds.FirmwareUpdate, F(Messages.Hardware_Job_Title, node), datacenter, user, steps, 1, AppLinks.Datacenter(datacenter.Id),
                    OperationCodes.FirmwareUpdate);
            }

            _Active[(datacenter.Id, node)] = job.Id;
            return job;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.NodeFirmwareUpdate, AuditEntityTypes.Node, node, context with { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_NodeSsh_Refused), ex.Message) });
            throw;
        }
        finally
        {
            _Launch.Release();
        }
    }

    // --- Outils ---

    private string? ActiveJob(string datacenterId, string node)
    {
        if (!_Active.TryGetValue((datacenterId, node), out var id))
            return null;
        if (jobs.Get(id) is { IsFinished: false })
            return id;
        _Active.TryRemove(new KeyValuePair<(string, string), string>((datacenterId, node), id));
        return null;
    }

    private async Task<(DatacenterRecord Datacenter, NodeManagementCardRow? Row)> LoadAsync(string datacenterId, string node, CancellationToken ct)
    {
        if (NodeValidator.Name(node) is { } invalid)
            throw ApiException.Validation(invalid);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return (datacenter, await firmware.CardAsync(datacenter.Id, node, ct));
    }

    /// <summary>
    ///     Card read again after a successful reading: the fingerprint kept at the first contact is in the database, not in the row read before;
    ///     without it, "Fingerprint kept" would only appear on reopening.
    /// </summary>
    private async Task<ManagementCardDto> PinnedAsync(DatacenterRecord datacenter, string node, NodeManagementCardRow row, CancellationToken ct) =>
        row.CertificateFingerprint is null && await firmware.CardAsync(datacenter.Id, node, ct) is { } fresh ? ToDto(fresh) : ToDto(row);

    private ManagementCardDto ToDto(NodeManagementCardRow row) => new()
    {
        DatacenterId = row.DatacenterId, Node = row.Node, Kind = row.Kind, Address = row.Address, Username = row.Username,
        HasPassword = !string.IsNullOrEmpty(row.Password) || coffre.Lire(CleSecret.DeLaCarte(row.DatacenterId, row.Node)) is { Length: > 0 }, UpdatedAt = row.UpdatedAt, UpdatedBy = row.UpdatedBy,
        CertificateFingerprint = row.CertificateFingerprint, CertificatePinnedAt = row.CertificatePinnedAt
    };
}
