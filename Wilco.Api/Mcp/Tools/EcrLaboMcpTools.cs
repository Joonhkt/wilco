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
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Writes: Lab": the environment side (back to the clean state, snapshots, extension, options, note), then
///     lab administration (settings, access to templates, models, quotas) and the decision on extension requests. Each tool takes over
///     the checks of its API action (<see cref="McpMirrorAttribute" />), its rate limit and its audited refusals, and calls the same lab
///     service (rights, quotas, safeguards, audit) with the rights of the token's person. No arming in the tool, as on screen: the lab
///     service refuses an unarmed production datacenter. A deletion or a rollback requires the name retyped by the person.
/// </summary>
[McpServerToolType]
[Authorize]
internal sealed class EcrLaboMcpTools(
    InfraMcpGate gate,
    ILaboService labo,
    IAccessContext access,
    IRoleCatalog roles,
    ILogger<EcrLaboMcpTools> logger)
{
    private const string EnvironmentHelp = "Environment name or id (see list_environments or get_lab_admin_environments).";
    private const string Typed = "The exact name asked, typed by the user to confirm (never filled in by you).";
    private const int Shown = 50;

    private EffectiveAccessDto Access => access.Required();

    // ------------------------------------------------------------------ an environment

    [McpServerTool(Name = "reset_lab", Title = "Reset a lab environment", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Bring all the VMs of a lab environment back to its clean state; what changed since is lost. Ask the user to type the environment name and pass it as confirmName.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.ResetAsync))]
    public Task<string> ResetLabAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default)
    {
        var name = "";
        return WriteAsync(async () => Env(F(Messages.Mcp_EcrLabo_Reset, name), await labo.ResetAsync(await IdAsync(environment, ct), gate.User, Access, ct)), ct,
            async () => InfraMcpRules.ConfirmsObject(confirmName, name = await NameAsync(environment, ct)));
    }

    [McpServerTool(Name = "promote_lab", Title = "Keep the state as the clean state", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Keep the current state of a lab environment as its new clean state (the one 'reset' returns to); the previous clean state is replaced.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.PromoteAsync))]
    public Task<string> PromoteLabAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var env = await labo.PromoteAsync(await IdAsync(environment, ct), gate.User, Access, ct);
            return Env(F(Messages.Mcp_EcrLabo_Promote, env.Name), env);
        }, ct);

    [McpServerTool(Name = "create_lab_snapshot", Title = "Snapshot a lab environment", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Take a personal snapshot of a lab environment (the number allowed is a setting).")]
    [McpMirror(typeof(LaboController), nameof(LaboController.CreateSnapshotAsync))]
    public Task<string> CreateLabSnapshotAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        [Description("Snapshot name.")] [Required] [MaxLength(40)] string name, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var env = await labo.CreateSnapshotAsync(await IdAsync(environment, ct), name.Trim(), gate.User, Access, ct);
            return Env(F(Messages.Mcp_EcrLabo_SnapshotCreate, env.Name, name.Trim()), env);
        }, ct);

    [McpServerTool(Name = "restore_lab_snapshot", Title = "Restore a lab snapshot", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Bring a lab environment back to one of its personal snapshots; what changed since is lost. Ask the user to type the snapshot name and pass it as confirmName.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.RestoreSnapshotAsync))]
    public Task<string> RestoreLabSnapshotAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        [Description("Snapshot name.")] [Required] [MaxLength(40)] string name,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var env = await labo.RestoreSnapshotAsync(await IdAsync(environment, ct), name.Trim(), gate.User, Access, ct);
            return Env(F(Messages.Mcp_EcrLabo_SnapshotRestore, env.Name, name.Trim()), env);
        }, ct, () => Task.FromResult(InfraMcpRules.ConfirmsObject(confirmName, name.Trim())));

    [McpServerTool(Name = "delete_lab_snapshot", Title = "Delete a lab snapshot", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a personal snapshot of a lab environment. Ask the user to type the snapshot name and pass it as confirmName.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.DeleteSnapshotAsync))]
    public Task<string> DeleteLabSnapshotAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        [Description("Snapshot name.")] [Required] [MaxLength(40)] string name,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var env = await labo.DeleteSnapshotAsync(await IdAsync(environment, ct), name.Trim(), gate.User, Access, ct);
            return Env(F(Messages.Mcp_EcrLabo_SnapshotDelete, env.Name, name.Trim()), env);
        }, ct, () => Task.FromResult(InfraMcpRules.ConfirmsObject(confirmName, name.Trim())));

    [McpServerTool(Name = "request_lab_extension", Title = "Ask the administrators to extend a lab environment", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Ask the administrators for an extension of a lab environment once the self-service extensions are used up (mail, ticket or Teams as set up). A reason is required.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.RequestExtensionAsync))]
    public Task<string> RequestLabExtensionAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        [Description("Why the extension is needed.")] [Required] [MaxLength(1000)] string reason, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var id = await IdAsync(environment, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrLabo_ExtensionRequest, environment.Trim()),
                InfraMcpRules.Describe(await labo.RequestExtensionAsync(id, new LaboExtensionRequestCreate { Reason = reason.Trim() }, gate.User, Access, ct), Shown));
        }, ct);

    [McpServerTool(Name = "skip_lab_shutdown", Title = "Skip tonight's lab shutdown", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("'Not tonight': skip tonight's automatic shutdown of a lab environment; it resumes the next day. Only offered before the shutdown hour.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.SkipShutdownAsync))]
    public Task<string> SkipLabShutdownAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var env = await labo.SkipShutdownAsync(await IdAsync(environment, ct), gate.User, Access, ct);
            return Env(F(Messages.Mcp_EcrLabo_SkipShutdown, env.Name), env);
        }, ct);

    [McpServerTool(Name = "set_lab_options", Title = "Set the options of a lab environment", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Automatic shutdown in the evening and clean-state reset at night for a lab environment; an option left out keeps its value.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.SetOptionsAsync))]
    public Task<string> SetLabOptionsAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        [Description("Shut the VMs down every evening. Omit to keep it.")] bool? autoShutdown = null,
        [Description("Return to the clean state every night. Omit to keep it.")] bool? nightlyReset = null, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var id = await IdAsync(environment, ct);
            var current = await labo.GetEnvironmentAsync(id, gate.User, Access, ct);
            var env = await labo.SetOptionsAsync(id, new LaboOptionsRequest
            {
                AutoShutdown = autoShutdown ?? current.AutoShutdown, NightlyReset = nightlyReset ?? current.NightlyReset
            }, gate.User, Access, ct);
            return Env(F(Messages.Mcp_EcrLabo_Options, env.Name), env);
        }, ct);

    [McpServerTool(Name = "set_lab_note", Title = "Set the note of a lab environment", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Note of a lab environment (why, ticket); empty text removes it.")]
    [McpMirror(typeof(LaboController), nameof(LaboController.SetNoteAsync))]
    public Task<string> SetLabNoteAsync([Description(EnvironmentHelp)] [Required] [MaxLength(64)] string environment,
        [Description("Note; empty text removes it.")] [MaxLength(500)] string? note = null, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var env = await labo.SetNoteAsync(await IdAsync(environment, ct), new LaboNoteRequest { Note = note }, gate.User, Access, ct);
            return Env(F(Messages.Mcp_EcrLabo_Note, env.Name), env);
        }, ct);

    // ------------------------------------------------------------------ lab administration

    [McpServerTool(Name = "save_lab_admin_settings", Title = "Save the lab settings", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change the lab settings (see get_lab_admin_settings); what is left out is kept. Empty text clears storage, bridge or Guacamole group, VLAN 0 clears a VLAN. Creates the lab pool if missing.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.SaveSettingsAsync))]
    public Task<string> SaveLabAdminSettingsAsync(
        [Description("Datacenter id of the lab (see get_lab_admin_datacenters).")] [MaxLength(64)] string? datacenterId = null,
        [Description("Proxmox pool of the lab VMs.")] [MaxLength(64)] string? pool = null,
        [Description("Storage of full clones.")] [MaxLength(64)] string? storage = null,
        [Description("Bridge of the clones' network cards.")] [MaxLength(64)] string? bridge = null,
        [Description("VLAN of the clones; 0 clears it.")] [Range(0, 4094)] int? vlanTag = null,
        [Description("Linked clones.")] bool? linkedClone = null,
        [Description("Local hour of the evening shutdown.")] [Range(0, 23)] int? shutdownHour = null,
        [Description("Local hour of the night reset.")] [Range(0, 23)] int? nightlyResetHour = null,
        [Description("Days before expiry when the reminder shows.")] [Range(0, 365)] int? reminderDays = null,
        [Description("Days between expiry and deletion.")] [Range(0, 365)] int? graceDays = null,
        [Description("Administrator account created in the clones.")] [MaxLength(64)] string? adminUser = null,
        [Description("Cluster RAM used (%) above which a creation is refused.")] [Range(1, 100)] int? clusterRamMaxPercent = null,
        [Description("Node RAM used (%) above which no lab VM is placed there.")] [Range(1, 100)] int? nodeRamMaxPercent = null,
        [Description("Total RAM the lab may reserve, in GB (0: no ceiling).")] [Range(0, 100000)] int? laboRamMaxGb = null,
        [Description("Lifetime of an environment at creation, in days.")] [Range(1, 3650)] int? lifetimeDays = null,
        [Description("Length of one extension, in days.")] [Range(1, 3650)] int? extensionDays = null,
        [Description("Self-service extensions per environment.")] [Range(0, 100)] int? maxExtensions = null,
        [Description("Include the RAM in clean states and snapshots.")] bool? snapshotWithRam = null,
        [Description("Expiry reminders also to the Teams channel.")] bool? reminderTeams = null,
        [Description("One VLAN per environment, taken in the range below.")] bool? vlanPerEnvironment = null,
        [Description("First VLAN of the range; 0 clears it.")] [Range(0, 4094)] int? vlanRangeStart = null,
        [Description("Last VLAN of the range; 0 clears it.")] [Range(0, 4094)] int? vlanRangeEnd = null,
        [Description("RDP in the browser through Guacamole.")] bool? guacamoleEnabled = null,
        [Description("Guacamole connection group of the lab.")] [MaxLength(128)] string? guacamoleGroup = null, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var merged = InfraMcpRules.MergeLaboSettings(await labo.GetSettingsAsync(ct), new InfraMcpRules.LaboSettingsChanges
            {
                DatacenterId = datacenterId, Pool = pool, Storage = storage, Bridge = bridge, VlanTag = vlanTag, LinkedClone = linkedClone, ShutdownHour = shutdownHour,
                NightlyResetHour = nightlyResetHour, ReminderDays = reminderDays, GraceDays = graceDays, AdminUser = adminUser, ClusterRamMaxPercent = clusterRamMaxPercent,
                NodeRamMaxPercent = nodeRamMaxPercent, LaboRamMaxGb = laboRamMaxGb, LifetimeDays = lifetimeDays, ExtensionDays = extensionDays, MaxExtensions = maxExtensions,
                SnapshotWithRam = snapshotWithRam, ReminderTeams = reminderTeams, VlanPerEnvironment = vlanPerEnvironment, VlanRangeStart = vlanRangeStart,
                VlanRangeEnd = vlanRangeEnd, GuacamoleEnabled = guacamoleEnabled, GuacamoleGroup = guacamoleGroup
            });
            return InfraMcpRules.Done(Messages.Mcp_EcrLabo_Settings, InfraMcpRules.Describe(await labo.SaveSettingsAsync(merged, gate.User, ct), Shown));
        }, ct);

    [McpServerTool(Name = "add_lab_admin_template_access", Title = "Open a lab template to someone", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Open a template to a person, a group or everyone in the lab (see get_lab_admin_template_access); the template becomes one of the lab's.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.AddTemplateAccessAsync))]
    public Task<string> AddLabAdminTemplateAccessAsync([Description("Template VM number.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int templateVmId,
        [Description("Who gets it.")] [AllowedValues(nameof(LaboPrincipalType.User), nameof(LaboPrincipalType.Group), nameof(LaboPrincipalType.Everyone))] string principalType,
        [Description("Person login ('user:...') or group id, as listed by get_lab_admin_template_access; empty for Everyone.")] [MaxLength(256)] string? principalId = null,
        CancellationToken ct = default) =>
        WriteAsync(async () => InfraMcpRules.Done(F(Messages.Mcp_EcrLabo_TemplateAccess, templateVmId), InfraMcpRules.Describe(await labo.AddTemplateAccessAsync(
            new LaboTemplateAccessRequest
            {
                TemplateVmId = templateVmId, PrincipalType = Enum.Parse<LaboPrincipalType>(principalType), PrincipalId = principalId?.Trim() ?? ""
            }, gate.User, ct), Shown)), ct);

    [McpServerTool(Name = "remove_lab_admin_template_access", Title = "Remove a lab template access line", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Remove one access line 'template to who' (id from get_lab_admin_template_access); the template stays in the lab. Ask the user to type the template name and pass it as confirmName.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.RemoveTemplateAccessAsync))]
    public Task<string> RemoveLabAdminTemplateAccessAsync([Description("Access line id.")] [Range(1, long.MaxValue)] long id,
        [Description(Typed)] [Required] [MaxLength(128)] string confirmName, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            await labo.RemoveTemplateAccessAsync(id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrLabo_TemplateAccessRemoved, id));
        }, ct, async () =>
        {
            var line = (await labo.GetTemplateAccessAsync(ct)).Lines.FirstOrDefault(l => l.Id == id) ?? throw ApiException.NotFound(Messages.Labo_Error_AccessLineNotFound);
            return InfraMcpRules.ConfirmsObject(confirmName, line.TemplateName);
        });

    [McpServerTool(Name = "remove_lab_admin_template", Title = "Remove a template from the lab", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Remove a template from the lab with its access lines (id from get_lab_admin_template_access); the Proxmox VM stays. Ask the user to type the template name and pass it as confirmName.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.RemoveTemplateAsync))]
    public Task<string> RemoveLabAdminTemplateAsync([Description("Lab template id.")] [Range(1, long.MaxValue)] long id,
        [Description(Typed)] [Required] [MaxLength(128)] string confirmName, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var name = (await labo.GetTemplatesAsync(ct)).First(t => t.Id == id).Name;
            await labo.RemoveTemplateAsync(id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrLabo_TemplateRemoved, name));
        }, ct, async () =>
        {
            var template = (await labo.GetTemplatesAsync(ct)).FirstOrDefault(t => t.Id == id) ?? throw ApiException.NotFound(Messages.Error_Labo_TemplateNotFound);
            return InfraMcpRules.ConfirmsObject(confirmName, template.Name);
        });

    [McpServerTool(Name = "create_lab_admin_model", Title = "Create a lab environment model", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create an environment model: several lab templates created together. VMs written 'templateVmId:role' (the role is required); profiles are the roles allowed to create it (none: all).")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.CreateModelAsync))]
    public Task<string> CreateLabAdminModelAsync([Description("Model name.")] [Required] [MaxLength(64)] string name,
        [Description("VMs, e.g. ['9000:server', '9001:workstation'].")] [Required] [MinLength(1)] [MaxLength(20)] string[] vms,
        [Description("Description.")] [MaxLength(500)] string? description = null,
        [Description("Role ids allowed to create it (see get_lab_admin_quotas); empty: everyone with the lab.")] [MaxLength(50)] string[]? profiles = null,
        CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var (list, error) = InfraMcpRules.LaboModelVms(vms);
            var request = await KnownRolesAsync(new LaboModelRequest
            {
                Name = name.Trim(), Description = description?.Trim() ?? "", Vms = list ?? throw new McpException(error!), Profiles = RoleIds(profiles)
            }, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrLabo_Model, request.Name), InfraMcpRules.Describe(await labo.SaveModelAsync(null, request, gate.User, ct), Shown));
        }, ct);

    [McpServerTool(Name = "update_lab_admin_model", Title = "Change a lab environment model", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change an environment model (id from get_lab_admin_template_access models); what is left out is kept. Environments already created do not change.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.UpdateModelAsync))]
    public Task<string> UpdateLabAdminModelAsync([Description("Model id.")] [Range(1, long.MaxValue)] long id,
        [Description("Model name. Omit to keep it.")] [MaxLength(64)] string? name = null,
        [Description("Description. Omit to keep it.")] [MaxLength(500)] string? description = null,
        [Description("VMs 'templateVmId:role' (the role is required), e.g. ['9000:server']. Omit to keep them.")] [MaxLength(20)] string[]? vms = null,
        [Description("Role ids allowed to create it. Omit to keep them; an empty list means everyone.")] [MaxLength(50)] string[]? profiles = null,
        CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var current = (await labo.GetModelsAsync(ct)).FirstOrDefault(m => m.Id == id) ?? throw ApiException.NotFound(Messages.Error_Labo_ModelNotFound);
            var (list, error) = InfraMcpRules.LaboModelVms(vms);
            var request = await KnownRolesAsync(new LaboModelRequest
            {
                Name = name?.Trim() ?? current.Name, Description = description?.Trim() ?? current.Description,
                Vms = vms is null ? current.Vms : list ?? throw new McpException(error!), Profiles = profiles is null ? current.Profiles : RoleIds(profiles)
            }, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrLabo_Model, request.Name), InfraMcpRules.Describe(await labo.SaveModelAsync(id, request, gate.User, ct), Shown));
        }, ct);

    [McpServerTool(Name = "delete_lab_admin_model", Title = "Delete a lab environment model", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete an environment model (id from get_lab_admin_template_access models). Ask the user to type the model name and pass it as confirmName.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.DeleteModelAsync))]
    public Task<string> DeleteLabAdminModelAsync([Description("Model id.")] [Range(1, long.MaxValue)] long id,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            await labo.DeleteModelAsync(id, gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrLabo_ModelDeleted, id));
        }, ct, async () =>
        {
            var model = (await labo.GetModelsAsync(ct)).FirstOrDefault(m => m.Id == id) ?? throw ApiException.NotFound(Messages.Error_Labo_ModelNotFound);
            return InfraMcpRules.ConfirmsObject(confirmName, model.Name);
        });

    [McpServerTool(Name = "save_lab_admin_quotas", Title = "Set the lab quota of a role", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the lab quota of one role (see get_lab_admin_quotas): environments, RAM, lifetime; a value left out keeps the one read. The other roles are not touched.")]
    [McpMirror(typeof(LaboAdminController), nameof(LaboAdminController.SaveQuotasAsync))]
    public Task<string> SaveLabAdminQuotasAsync([Description("Role id (built-in or custom).")] [Required] [MaxLength(128)] string profile,
        [Description("Environments at the same time.")] [Range(0, 1000)] int? maxEnvironments = null,
        [Description("RAM in MB over all the environments.")] [Range(0, 100_000_000)] long? maxMemoryMb = null,
        [Description("Longest lifetime in days.")] [Range(1, 3650)] int? maxDays = null, CancellationToken ct = default) =>
        WriteAsync(async () =>
        {
            var quotas = await KnownRolesAsync(InfraMcpRules.MergeLaboQuota(await labo.GetQuotasAsync(ct), profile, maxEnvironments, maxMemoryMb, maxDays), ct);
            var known = await roles.GetAsync(ct);
            return InfraMcpRules.Done(F(Messages.Mcp_EcrLabo_Quota, known.GetValueOrDefault(profile.Trim())?.Name ?? profile.Trim()),
                InfraMcpRules.Describe(InfraMcpRules.LaboQuotasWithRoleNames(await labo.SaveQuotasAsync(quotas, gate.User, ct), p => known.GetValueOrDefault(p)?.Name,
                    [.. Profiles.All]), Shown));
        }, ct);

    // ------------------------------------------------------------------ demandes de prolongation

    [McpServerTool(Name = "grant_lab_extension", Title = "Grant a lab extension request", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Grant a lab extension request (id from get_lab_extension_requests): one more extension, the requester is told by mail. An answer text is optional.")]
    [McpMirror(typeof(LaboExtensionRequestsController), nameof(LaboExtensionRequestsController.GrantAsync))]
    public Task<string> GrantLabExtensionAsync([Description("Request id.")] [Range(1, long.MaxValue)] long id,
        [Description("Answer sent to the requester.")] [MaxLength(1000)] string? response = null, CancellationToken ct = default) =>
        DecideAsync(id, true, response, ct);

    [McpServerTool(Name = "refuse_lab_extension", Title = "Refuse a lab extension request", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Refuse a lab extension request (id from get_lab_extension_requests); the reason is required and the requester is told by mail.")]
    [McpMirror(typeof(LaboExtensionRequestsController), nameof(LaboExtensionRequestsController.RefuseAsync))]
    public Task<string> RefuseLabExtensionAsync([Description("Request id.")] [Range(1, long.MaxValue)] long id,
        [Description("Reason sent to the requester.")] [Required] [MaxLength(1000)] string response, CancellationToken ct = default) =>
        DecideAsync(id, false, response, ct);

    private Task<string> DecideAsync(long id, bool grant, string? response, CancellationToken ct, [CallerMemberName] string method = "") =>
        WriteAsync(async () => InfraMcpRules.Done(F(grant ? Messages.Mcp_EcrLabo_ExtensionGranted : Messages.Mcp_EcrLabo_ExtensionRefused, id), InfraMcpRules.Describe(
            await labo.DecideExtensionAsync(id, grant, new LaboExtensionDecision { Response = response?.Trim() ?? "" }, gate.User, ct), Shown)),
            ct, null, method);

    // ------------------------------------------------------------------ commun

    /// <summary>
    ///     Checks of the mirrored action (server open, roles, function, token, rate limit: refusals audited), retyped name checked before any call,
    ///     then the lab service; its refusal (right, unknown object, unarmed datacenter) is traced under "MCP outil" like the gate's refusals.
    /// </summary>
    private Task<string> WriteAsync(Func<Task<string>> act, CancellationToken ct, Func<Task<bool>>? confirmed = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(""), tool, true, ct);
            try
            {
                if (confirmed is not null && !await confirmed())
                    throw await gate.RefusedAsync(tool, StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
                return await act();
            }
            catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
            {
                throw await gate.RefusedAsync(tool, ex.StatusCode, ex.Message);
            }
        });

    /// <summary>Name of an environment (re-read by the service: another person's environment is refused as on screen).</summary>
    private async Task<string> NameAsync(string environment, CancellationToken ct) =>
        (await labo.GetEnvironmentAsync(await IdAsync(environment, ct), gate.User, Access, ct)).Name;

    /// <summary>Identifier of the environment designated by its name or its identifier (common resolver, a single not-found message).</summary>
    private Task<string> IdAsync(string environment, CancellationToken ct) => LaboMcpResolver.IdAsync(labo, gate.User, Access, environment, ct);

    /// <summary>A template can only be reserved to roles that exist, like the API action.</summary>
    private async Task<LaboModelRequest> KnownRolesAsync(LaboModelRequest request, CancellationToken ct)
    {
        var known = await roles.GetAsync(ct);
        return request.Profiles.FirstOrDefault(p => !known.ContainsKey(p)) is { } unknown
            ? throw ApiException.Validation(F(Messages.Roles_Error_NotFound, unknown))
            : request;
    }

    /// <summary>A quota only applies to a role that exists, like the API action.</summary>
    private async Task<IReadOnlyList<LaboQuotaDto>> KnownRolesAsync(IReadOnlyList<LaboQuotaDto> quotas, CancellationToken ct)
    {
        var known = await roles.GetAsync(ct);
        return quotas.FirstOrDefault(q => !known.ContainsKey(q.Profile)) is { } unknown
            ? throw ApiException.Validation(F(Messages.Roles_Error_NotFound, unknown.Profile))
            : quotas;
    }

    private static IReadOnlyList<string> RoleIds(string[]? profiles) =>
        [.. (profiles ?? []).Select(p => (p ?? "").Trim()).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>The environment re-read after the action (same short view as get_environment: without internal identifiers or bytes), and the job to follow if it launched one (with get_lab_job: wait_job is closed to lab keys).</summary>
    private static string Env(string what, LaboEnvironmentDto env) =>
        InfraMcpRules.Done(what, InfraMcpRules.Describe(LaboMcpRules.View(env), Shown) + (env.JobId is { Length: > 0 } job ? F(Messages.Mcp_Labo_JobFollow, job, env.Name) : ""));

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
