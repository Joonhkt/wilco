using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Writes: infrastructure and VMs": Proxmox alerts, ready-to-use templates, replication, reverse proxies,
///     web links, Windows Defender, snapshots kept from a package update, HA resource left over from a deleted VM. Each tool
///     takes over the checks of its API action (<see cref="McpMirrorAttribute" />), its rate limit, the arming as on screen for an action
///     towards Proxmox, and calls the same service; an action that deletes requires the name retyped by the person, checked before any call.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class EcrInfraVmMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    IProxmoxAlertsService alerts,
    IReadyTemplateService readyTemplates,
    IGuestOperationsService guests,
    IReverseProxyService proxies,
    IWebLinksService links,
    IGuestDefenderService defender,
    IGuestPackagesService packages,
    ISnapshotExpiryService expiries,
    ILogger<EcrInfraVmMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Vm = InfraMcpTools.VmIdHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string Typed = "The exact name of the object, typed by the user to confirm (never filled in by you).";
    private const int Shown = 50;

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ alertes de Proxmox

    [McpServerTool(Name = "enable_proxmox_alert", Title = "Enable the Proxmox alerts", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Send the native Proxmox alerts of a datacenter to an e-mail address, like Settings > Notifications; test mail by default." + Arming)]
    [McpMirror(typeof(ProxmoxAlertsController), nameof(ProxmoxAlertsController.EnableAsync))]
    public Task<string> EnableProxmoxAlertAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("E-mail address that receives the alerts.")] [Required] [MaxLength(254)] string address,
        [Description("Send a test mail (default true).")] bool sendTest = true, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.ProxmoxAlertsOn, _ => address.Trim(), async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_ProxmoxAlerts, dc.Name),
                InfraMcpRules.ProxmoxAlerts(await alerts.EnableAsync(dc.Id, new ProxmoxAlertsRequest { Address = address.Trim(), SendTest = sendTest }, gate.User, ct))),
            ct);

    [McpServerTool(Name = "disable_proxmox_alert", Title = "Remove the Proxmox alerts", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Remove the Proxmox alert target and rule set for a datacenter (see get_proxmox_alerts); other targets stay." + Arming)]
    [McpMirror(typeof(ProxmoxAlertsController), nameof(ProxmoxAlertsController.DisableAsync))]
    public Task<string> DisableProxmoxAlertAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.ProxmoxAlertsOff, dc => dc.Name, async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_ProxmoxAlerts, dc.Name), InfraMcpRules.ProxmoxAlerts(await alerts.DisableAsync(dc.Id, gate.User, ct))), ct);

    // ------------------------------------------------------------------ ready-to-use templates

    private const string ReadySource = "CloudImage (official cloud image), Vm (an existing VM, copied first) or WindowsIso (unattended Windows Server).";

    [McpServerTool(Name = "review_ready_template", Title = "Review a ready-to-use template", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Check a ready-to-use template before preparing it, like the review step of 'Prepare a ready-to-use template': each check, " +
                 "who fixes it, the steps to come. Nothing is created.")]
    [McpMirror(typeof(ReadyTemplatesController), nameof(ReadyTemplatesController.ReviewAsync))]
    public Task<string> ReviewReadyTemplateAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(ReadySource)] [Required] [AllowedValues("CloudImage", "Vm", "WindowsIso")] string source,
        [Description("Node of the template.")] [Required] [MaxLength(64)] string node,
        [Description("Storage of the template disk.")] [Required] [MaxLength(64)] string storage,
        [Description("VMID of the template.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Template name.")] [Required] [MaxLength(63)] string name,
        [Description("CloudImage: image id (see get_ready_template_options).")] [MaxLength(64)] string? image = null,
        [Description("Vm: VMID of the source VM.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int? sourceVmId = null,
        [Description("Vm: copy the VM first (default true).")] bool copy = true,
        [Description("WindowsIso: ISO volume id.")] [MaxLength(512)] string? windowsIso = null,
        [Description("WindowsIso: edition index (default 1).")] [Range(1, 20)] int windowsEdition = 1,
        [Description("Skip the QEMU guest agent.")] bool noAgent = false,
        [Description("Public SSH key of the default user.")] [MaxLength(4096)] string? sshKey = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var request = Ready(source, node, storage, vmId, name, image, sourceVmId, copy, null, windowsIso, windowsEdition, null, null, noAgent, sshKey);
            return InfraMcpRules.Describe(await readyTemplates.ReviewAsync(dc.Id, request, ct), Shown);
        });

    [McpServerTool(Name = "start_ready_template", Title = "Prepare a ready-to-use template", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Prepare a ready-to-use template (review_ready_template first); a job, see get_job. Secrets never logged, never returned." + Arming)]
    [McpMirror(typeof(ReadyTemplatesController), nameof(ReadyTemplatesController.StartAsync))]
    public Task<string> StartReadyTemplateAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(ReadySource)] [Required] [AllowedValues("CloudImage", "Vm", "WindowsIso")] string source,
        [Description("Node of the template.")] [Required] [MaxLength(64)] string node,
        [Description("Storage of the template disk.")] [Required] [MaxLength(64)] string storage,
        [Description("VMID of the template.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Template name.")] [Required] [MaxLength(63)] string name,
        [Description("CloudImage: image id (see get_ready_template_options).")] [MaxLength(64)] string? image = null,
        [Description("Vm: VMID of the source VM.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int? sourceVmId = null,
        [Description("Vm: copy the VM first (default true).")] bool copy = true,
        [Description("Vm without copy: the source VM name typed by the user.")] [MaxLength(64)] string? confirmName = null,
        [Description("WindowsIso: ISO volume id.")] [MaxLength(512)] string? windowsIso = null,
        [Description("WindowsIso: edition index (default 1).")] [Range(1, 20)] int windowsEdition = 1,
        [Description("WindowsIso: administrator password. Never logged, never returned.")] [MaxLength(128)] string? adminPassword = null,
        [Description("WindowsIso: product key. Never logged, never returned.")] [MaxLength(64)] string? productKey = null,
        [Description("Skip the QEMU guest agent.")] bool noAgent = false,
        [Description("Public SSH key of the default user.")] [MaxLength(4096)] string? sshKey = null,
        CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.ReadyTemplate, _ => name.Trim(), async dc =>
            InfraMcpRules.Job(F(Messages.Mcp_EcrInfra_ReadyTemplate, name.Trim()), await readyTemplates.StartAsync(dc.Id,
                Ready(source, node, storage, vmId, name, image, sourceVmId, copy, confirmName, windowsIso, windowsEdition, adminPassword, productKey, noAgent, sshKey),
                gate.User, ct)), ct);

    [McpServerTool(Name = "allow_ready_template_snippets", Title = "Allow snippets on a storage", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Allow the 'snippets' content on the storage a ready-to-use template needs on this node, like 'Allow snippets' of the " +
                 "template window." + Arming)]
    [McpMirror(typeof(ReadyTemplatesController), nameof(ReadyTemplatesController.AllowSnippetsAsync))]
    public Task<string> AllowReadyTemplateSnippetsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.ReadySnippets, _ => node.Trim(), async dc =>
            InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_Snippets, node.Trim()),
                InfraMcpRules.ReadyTemplateOptions(await readyTemplates.AllowSnippetsAsync(dc.Id, node.Trim(), gate.User, ct), Shown)), ct);

    [McpServerTool(Name = "undo_ready_template", Title = "Undo a template copy", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the VM copy the template assistant made, like Undo (a job). Ask the user to type the VM name as confirmName." + Arming)]
    [McpMirror(typeof(ReadyTemplatesController), nameof(ReadyTemplatesController.UndoAsync))]
    public Task<string> UndoReadyTemplateAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("The VM name (any case) or its VMID, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(64)] string confirmName,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            if (!InfraMcpRules.Confirms(guest.Guest.Name, vmId, confirmName))
                throw McpCalls.NotConfirmed(Messages.Error_Mcp_NotConfirmed);
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.ReadyTemplateUndo, vmId)], async () =>
                InfraMcpRules.Job(F(Messages.Mcp_EcrInfra_ReadyTemplate, guest.DisplayName),
                    await readyTemplates.UndoAsync(dc.Id, new ReadyTemplateUndoRequest { VmId = vmId, ConfirmName = confirmName.Trim() }, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ replication

    private const string ReplicationId = "Replication job id (e.g. 101-0, see list_replication_jobs).";

    [McpServerTool(Name = "run_replication", Title = "Run a replication now", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run a replication job now, like 'Run now' on the Replication tab of the datacenter." + Arming)]
    [McpMirror(typeof(ReplicationController), nameof(ReplicationController.RunAsync))]
    public Task<string> RunReplicationAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(ReplicationId)] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.Replication, _ => id.Trim(), async dc =>
            InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_Replication, id.Trim()),
                await guests.ReplicateNowAsync(dc.Id, ReplicationJobRules.VmId(id.Trim()) ?? 0, id.Trim(), gate.User, ct)), ct);

    [McpServerTool(Name = "update_replication", Title = "Change a replication job", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change the schedule, rate limit or comment of a replication job, like its pencil on the Replication tab; what is left out is kept." + Arming)]
    [McpMirror(typeof(ReplicationController), nameof(ReplicationController.UpdateAsync))]
    public Task<string> UpdateReplicationAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(ReplicationId)] [Required] [MaxLength(64)] string id,
        [Description("Proxmox calendar event (e.g. */15, 02:00).")] [MaxLength(100)] string? schedule = null,
        [Description("Rate limit in MB/s; 0 removes it.")] [Range(0, 100000)] double? rate = null,
        [Description("Comment.")] [MaxLength(200)] string? comment = null, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.Replication, _ => id.Trim(), async dc =>
        {
            var current = (await guests.GetReplicationJobsAsync(dc.Id, ct)).Jobs.FirstOrDefault(j => j.Id == id.Trim());
            var request = new ReplicationJobRequest
            {
                Schedule = schedule?.Trim() ?? current?.Schedule ?? "*/15", Rate = rate is null ? current?.Rate : rate == 0 ? null : rate,
                Comment = comment ?? current?.Comment
            };
            return InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_Replication, id.Trim()),
                await guests.UpdateReplicationAsync(dc.Id, id.Trim(), request, gate.User, ct));
        }, ct);

    [McpServerTool(Name = "set_replication_enabled", Title = "Switch a replication on or off", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Switch a replication job off (enabled false) or back on, like the switch of the Replication tab." + Arming)]
    [McpMirror(typeof(ReplicationController), nameof(ReplicationController.SetEnabledAsync))]
    public Task<string> SetReplicationEnabledAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(ReplicationId)] [Required] [MaxLength(64)] string id,
        [Description("True to switch it on, false to switch it off.")] bool enabled, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.Replication, _ => id.Trim(), async dc =>
            InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_Replication, id.Trim()),
                await guests.SetReplicationEnabledAsync(dc.Id, id.Trim(), enabled, gate.User, ct)), ct);

    [McpServerTool(Name = "delete_replication", Title = "Delete a replication job", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a replication job (the copy on the target is removed at the next run). Ask the user to type the job id and pass it " +
                 "as confirmName." + Arming)]
    [McpMirror(typeof(ReplicationController), nameof(ReplicationController.DeleteAsync))]
    public Task<string> DeleteReplicationAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(ReplicationId)] [Required] [MaxLength(64)] string id,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        DatacenterGestureAsync(datacenter, TokenArmingRules.ReplicationDelete, _ => id.Trim(), async dc =>
            InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_Replication, id.Trim()),
                await guests.DeleteReplicationAsync(dc.Id, id.Trim(), confirmName.Trim(), gate.User, ct)), ct,
            confirmed: InfraMcpRules.ConfirmsObject(confirmName, id.Trim()));

    // ------------------------------------------------------------------ reverse proxies (Integrations)

    private const string ProxyKind = "Traefik or HaProxy.";

    [McpServerTool(Name = "add_reverse_proxy_config", Title = "Declare a reverse proxy", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Declare a reverse proxy in Integrations: kind, address, account and secret (API password or SSH key), configuration path. " +
                 "The secret is never logged, never returned.")]
    [McpMirror(typeof(ReverseProxyConfigController), nameof(ReverseProxyConfigController.AddAsync))]
    public Task<string> AddReverseProxyConfigAsync([Description("Name shown in the app.")] [Required] [MaxLength(100)] string name,
        [Description(ProxyKind)] [Required] [AllowedValues("Traefik", "HaProxy")] string kind,
        [Description("Host name or IP address.")] [Required] [MaxLength(253)] string address,
        [Description("Port. Omit for the default.")] [Range(1, 65535)] int? port = null,
        [Description("Account name.")] [MaxLength(100)] string? username = null,
        [Description("Password or key of the account. Never logged, never returned.")] [MaxLength(8192)] string? secret = null,
        [Description("Path of the configuration on the host.")] [MaxLength(500)] string? configPath = null,
        [Description("Short note shown next to the address (public, internal).")] [MaxLength(50)] string? note = null,
        [Description("Accept an invalid TLS certificate.")] bool skipTlsVerification = false, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var saved = await proxies.SaveAsync(null, new ReverseProxyRequest
            {
                Name = name.Trim(), Kind = Enum.Parse<ReverseProxyKind>(kind, true), Address = address.Trim(), Port = port, Username = Blank(username),
                Secret = secret, ConfigPath = Blank(configPath), Note = Blank(note), SkipTlsVerification = skipTlsVerification
            }, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_ReverseProxy, saved.Name), InfraMcpRules.ReverseProxy(saved));
        });

    [McpServerTool(Name = "update_reverse_proxy_config", Title = "Change a reverse proxy", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a reverse proxy of Integrations (see get_reverse_proxy_config); what is left out is kept, the secret too. The secret is " +
                 "never logged, never returned.")]
    [McpMirror(typeof(ReverseProxyConfigController), nameof(ReverseProxyConfigController.UpdateAsync))]
    public Task<string> UpdateReverseProxyConfigAsync([Description("Proxy id (see get_reverse_proxy_config).")] [Required] [MaxLength(64)] string id,
        [Description("Name shown in the app.")] [MaxLength(100)] string? name = null,
        [Description(ProxyKind)] [AllowedValues("Traefik", "HaProxy")] string? kind = null,
        [Description("Host name or IP address.")] [MaxLength(253)] string? address = null,
        [Description("Port.")] [Range(1, 65535)] int? port = null,
        [Description("Account name.")] [MaxLength(100)] string? username = null,
        [Description("New password or key. Omit to keep it. Never logged, never returned.")] [MaxLength(8192)] string? secret = null,
        [Description("Path of the configuration on the host.")] [MaxLength(500)] string? configPath = null,
        [Description("Short note shown next to the address.")] [MaxLength(50)] string? note = null,
        [Description("Accept an invalid TLS certificate.")] bool? skipTlsVerification = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var current = await ProxyAsync(id, ct);
            var saved = await proxies.SaveAsync(current.Id, new ReverseProxyRequest
            {
                Name = Blank(name) ?? current.Name, Kind = kind is null ? current.Kind : Enum.Parse<ReverseProxyKind>(kind, true),
                Address = Blank(address) ?? current.Address, Port = port ?? current.Port, Username = username is null ? current.Username : Blank(username),
                Secret = secret, ConfigPath = configPath is null ? current.ConfigPath : Blank(configPath), Note = note is null ? current.Note : Blank(note),
                SkipTlsVerification = skipTlsVerification ?? current.SkipTlsVerification
            }, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_ReverseProxy, saved.Name), InfraMcpRules.ReverseProxy(saved));
        });

    [McpServerTool(Name = "delete_reverse_proxy_config", Title = "Remove a reverse proxy", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove a reverse proxy from Integrations (the proxy itself is not touched). Ask the user to type the proxy name and pass it " +
                 "as confirmName.")]
    [McpMirror(typeof(ReverseProxyConfigController), nameof(ReverseProxyConfigController.DeleteAsync))]
    public Task<string> DeleteReverseProxyConfigAsync([Description("Proxy id (see get_reverse_proxy_config).")] [Required] [MaxLength(64)] string id,
        [Description(Typed)] [Required] [MaxLength(100)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var current = await ProxyAsync(id, ct);
            if (!InfraMcpRules.ConfirmsObject(confirmName, current.Name))
                throw McpCalls.NotConfirmed(Messages.Mcp_EcrInfra_NotConfirmed);
            await proxies.DeleteAsync(current.Id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_ReverseProxy, current.Name));
        });

    [McpServerTool(Name = "read_reverse_proxy", Title = "Read a reverse proxy now", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read a declared reverse proxy now, like Read on Integrations: its sites, domains, Let's Encrypt, open ports. Nothing is changed.")]
    [McpMirror(typeof(ReverseProxyConfigController), nameof(ReverseProxyConfigController.ReadAsync))]
    public Task<string> ReadReverseProxyAsync([Description("Proxy id (see get_reverse_proxy_config).")] [Required] [MaxLength(64)] string id,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            return InfraMcpRules.Describe(await proxies.ReadNowAsync(id.Trim(), ct), Shown, secretFlags: true);
        });

    // ------------------------------------------------------------------ liens web

    [McpServerTool(Name = "generate_web_link", Title = "Regenerate the web links", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Regenerate the web links of a Proxmox VE or PBS interface (see list_web_links), like Regenerate on the Links page.")]
    [McpMirror(typeof(WebLinksController), nameof(WebLinksController.GenerateAsync))]
    public Task<string> GenerateWebLinkAsync([Description("Datacenter or PBS id (see list_web_links).")] [Required] [MaxLength(64)] string id,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var regenerated = await links.RegenerateAsync(id.Trim(), gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_WebLinks, regenerated.Endpoint.Name), InfraMcpRules.WebLinks(regenerated));
        });

    // ------------------------------------------------------------------ VM

    [McpServerTool(Name = "set_guest_defender", Title = "Switch Windows Defender", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Turn the real-time protection of Windows Defender of a Windows VM off (enable false) or back on, through the QEMU guest agent, " +
                 "like the Defender card of the VM sheet." + Arming)]
    [McpMirror(typeof(GuestDefenderController), nameof(GuestDefenderController.SetAsync))]
    public Task<string> SetGuestDefenderAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("True to turn it back on, false to turn it off.")] bool enable, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, enable ? TokenArmingRules.DefenderOn : TokenArmingRules.DefenderOff, vmId)],
                async () => InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_Defender, guest.DisplayName), await defender.SetAsync(dc.Id, vmId, enable, gate.User, ct)),
                ct);
        });

    [McpServerTool(Name = "delete_guest_packages_snapshots", Title = "Delete the snapshots kept by an update", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the snapshots a package update job kept (a job). Refused if a VM is outside your rights. Job id typed as confirmName." + Arming)]
    [McpMirror(typeof(GuestPackagesController), nameof(GuestPackagesController.DeleteSnapshotsAsync))]
    public Task<string> DeleteGuestPackagesSnapshotsAsync([Description("Package update job id (see get_guest_packages_job).")] [Required] [MaxLength(64)] string jobId,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            // Roles and rate limit of the action first (refusal audited), like the API before its body; then the retyped name, before any read: its VMs
            // are only checked afterwards, so its refusal is traced (every refused action leaves a trace), like a job without a kept snapshot.
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            if (!InfraMcpRules.ConfirmsObject(confirmName, jobId.Trim()))
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
            var kept = (await packages.GetJobAsync(jobId.Trim(), ct)).Guests.Where(g => g.Snapshot is not null)
                .Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId }).ToList();
            if (kept.Count == 0)
                throw await gate.RefusedAsync(Tool(), StatusCodes.Status404NotFound, Messages.Packages_NoSnapshotKept);
            // Each VM checked as the action does VM by VM (rights, function): the tool refuses as soon as one VM is outside the rights.
            var gestures = new List<McpGesture>();
            for (var i = 0; i < kept.Count; i++)
            {
                await gate.CheckAsync(Mirror(), new McpTarget(kept[i].DatacenterId, kept[i].VmId), Tool(), false, ct);
                gestures.Add(new McpGesture(await inventory.GetDatacenterAsync(kept[i].DatacenterId, ct), TokenArmingRules.SnapshotDelete, kept[i].VmId));
            }

            return await gate.RunArmedAsync(gestures, async () =>
                InfraMcpRules.Job(F(Messages.Mcp_EcrInfra_PackagesSnapshots, jobId.Trim()), await packages.DeleteSnapshotsAsync(jobId.Trim(), kept, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "cancel_guest_packages_auto_delete", Title = "Keep a snapshot planned for deletion", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Cancel the planned automatic deletion of a snapshot kept by a package update (id from get_guest_packages_job): the snapshot " +
                 "stays. Ask the user to type the snapshot name as confirmName.")]
    [McpMirror(typeof(GuestPackagesController), nameof(GuestPackagesController.CancelAutoDeleteAsync))]
    public Task<string> CancelGuestPackagesAutoDeleteAsync([Description("Planned deletion id.")] [Range(1, long.MaxValue)] long id,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            SnapshotAutoDto planned;
            try
            {
                planned = await expiries.GetAsync(id, ct);
            }
            catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
            {
                // Unknown planned deletion: refusal traced, its VM cannot be checked.
                throw await gate.RefusedAsync(Tool(), ex.StatusCode, ex.Message);
            }

            await gate.CheckAsync(Mirror(), new McpTarget(planned.DatacenterId, planned.VmId), Tool(), false, ct);
            if (!InfraMcpRules.ConfirmsObject(confirmName, planned.Snapshot))
                throw McpCalls.NotConfirmed(Messages.Mcp_EcrInfra_NotConfirmed);
            var cancelled = await expiries.CancelAsync(id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrInfra_AutoDelete, cancelled.Snapshot, cancelled.Name));
        });

    [McpServerTool(Name = "remove_guest_remains_ha", Title = "Remove the leftover HA resource", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Remove the HA resource left by a deleted VM (Clean on its remains). Ask the user to type the VMID and pass it as confirmName." + Arming)]
    [McpMirror(typeof(GuestRemainsController), nameof(GuestRemainsController.RemoveHaAsync))]
    public Task<string> RemoveGuestRemainsHaAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VMID of the deleted VM.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("The VMID, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(64)] string confirmName,
        CancellationToken ct = default)
    {
        var number = vmId.ToString(CultureInfo.InvariantCulture);
        return DatacenterGestureAsync(datacenter, TokenArmingRules.HaRemains, _ => number, async dc =>
            InfraMcpRules.Operation(F(Messages.Mcp_EcrInfra_HaRemains, number), await guests.RemoveLeftoverHaAsync(dc.Id, vmId, gate.User, ct)), ct,
            confirmed: InfraMcpRules.ConfirmsObject(confirmName, number));
    }

    // ------------------------------------------------------------------ commun

    /// <summary>
    ///     Action on an object of the datacenter: checks of the mirrored action (rights, function, rate limit, refusals audited), retyped name before any
    ///     call, then arming (action and object named in the request, or the link to click) and the screen's service.
    /// </summary>
    private Task<string> DatacenterGestureAsync(string datacenter, string gesture, Func<DatacenterDto, string> name, Func<DatacenterDto, Task<string>> act,
        CancellationToken ct, bool confirmed = true, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            var dc = await gate.DatacenterAsync(datacenter, ct, tool);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id), tool, true, ct);
            if (!confirmed)
                throw McpCalls.NotConfirmed(Messages.Mcp_EcrInfra_NotConfirmed);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            return await gate.RunArmedAsync([new McpGesture(record, gesture, null, TokenArmingRules.ObjectName(name(dc)))], () => act(dc), ct);
        });

    private async Task<ReverseProxyDto> ProxyAsync(string id, CancellationToken ct) =>
        (await proxies.GetAllAsync(ct)).FirstOrDefault(p => p.Id == id.Trim()) ?? throw new McpException(Messages.Error_Proxy_NotFound);

    private static ReadyTemplateRequest Ready(string source, string node, string storage, int vmId, string name, string? image, int? sourceVmId, bool copy,
        string? confirmName, string? windowsIso, int windowsEdition, string? adminPassword, string? productKey, bool noAgent, string? sshKey) =>
        new()
        {
            Source = Enum.Parse<ReadyTemplateSource>(source, true), Node = node.Trim(), Storage = storage.Trim(), VmId = vmId, Name = name.Trim(),
            Image = Blank(image), SourceVmId = sourceVmId, Copy = copy, ConfirmName = Blank(confirmName), WindowsIso = Blank(windowsIso),
            WindowsEdition = windowsEdition, AdminPassword = adminPassword, ProductKey = productKey, NoAgent = noAgent, SshKey = Blank(sshKey)
        };

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string F(string format, params object?[] args) => string.Format(C, format, args);

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
