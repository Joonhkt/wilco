using System.Security.Claims;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Services;

/// <summary>"View as": the person through whose eyes the admin looks at the application (read-only), for this circuit.</summary>
public sealed class ViewAsState
{
    /// <summary>"user:&lt;id&gt;", or null outside "view as".</summary>
    public string? Target { get; private set; }

    public string? Name { get; private set; }

    public event Action? Changed;

    public void Start(string target, string name)
    {
        Target = target;
        Name = name;
        Changed?.Invoke();
    }

    public void Stop()
    {
        Target = null;
        Name = null;
        Changed?.Invoke();
    }

    /// <summary>
    ///     Silent end, when the circuit closes (<see cref="ViewAsCircuitHandler" />): no component left to redraw. Returns the
    ///     person who was being viewed, or null outside "view as".
    /// </summary>
    internal string? End()
    {
        var target = Target;
        Target = null;
        Name = null;
        return target;
    }
}

/// <summary>
///     Rights of the signed-in (or viewed) person for this circuit: selector spaces, menus, buttons. The API checks each call
///     on its side; this only avoids showing what would be refused.
/// </summary>
internal sealed class AccessState
{
    private readonly IProxmoxApiClient _Api;
    private readonly ViewAsState _ViewAs;
    private readonly PublicSettingsState _Settings;
    private bool _ClientsHidden;
    private readonly bool _ModulesOpen;

    /// <summary>Rights read once, read again at the next request if the first read failed (API restarted, outage).</summary>
    private readonly RetriedLoad<EffectiveAccessDto> _Load;

    /// <summary>Last reading asked: "view as" started or left during a reading, the older answer is for somebody else.</summary>
    private int _Reads;

    public AccessState(IProxmoxApiClient api, ViewAsState viewAs, PublicSettingsState? settings = null, IConfiguration? configuration = null)
    {
        _ModulesOpen = configuration?.GetValue<bool>(OpenModules.Key) ?? false;
        _Api = api;
        _Settings = settings ?? new PublicSettingsState(api);
        _ViewAs = viewAs;
        _Load = new RetriedLoad<EffectiveAccessDto>(LoadAsync);
    }

    public EffectiveAccessDto? Current { get; private set; }

    public event Action? Changed;

    public IReadOnlyList<string> Spaces => Current?.Spaces ?? [];

    /// <summary>Clients space hidden (setting "interface.espace-clients" disabled).</summary>
    public bool ClientsHidden => _ClientsHidden;

    /// <inheritdoc cref="UiAccess.ModulesOpen" />
    public bool ModulesOpen => _ModulesOpen;

    // "See the clients" is false while the space is hidden: Health, VM page, Tasks and reports no longer show anything of it.
    public bool Has(string capability) => !(_ClientsHidden && capability == Entities.Constants.Capabilities.ClientsView)
                                          && Current is { } access && access.Grants.Any(g => g.Capability == capability);

    /// <summary>The function is granted by a role, on any scope (even an object group with no object of the page's type).</summary>
    public bool HoldsFunction(string capability) => Has(capability) || Current?.HeldFunctions.Contains(capability) == true;

    public bool Allows(string capability, ScopeType scopeType, string? scopeId, string? datacenterId = null) =>
        Current is { } access && AccessRules.Allows(access.Grants, capability, scopeType, scopeId, datacenterId);

    /// <summary>
    ///     Write button on a whole datacenter (tool, node maintenance, package reread): the function on this datacenter
    ///     (or on "all"), as the API checks it; never in "view as" (read-only).
    /// </summary>
    public bool CanOnDatacenter(string capability, string? datacenterId) =>
        !IsViewingAs && datacenterId is not null && Current is { } access && JobAccessRules.OnDatacenter(access.Grants, capability, datacenterId);

    /// <summary>
    ///     The right exists on this whole datacenter (that of the viewed person in "view as"): note "You lack the function" and
    ///     reason for a greyed button, even when previewing another person's rights.
    /// </summary>
    public bool HoldsOnDatacenter(string capability, string? datacenterId) =>
        datacenterId is not null && Current is { } access && JobAccessRules.OnDatacenter(access.Grants, capability, datacenterId);

    /// <summary>"Node maintenance" on this node (node that is a member of an object group) or this whole datacenter, like the API.</summary>
    public bool HoldsMaintenance(string? datacenterId, string? node) =>
        datacenterId is not null && Current is { } access
                                 && NodeMemberRules.MayMaintain(AccessScope.Of(access.Grants, Entities.Constants.Capabilities.NodesMaintenance), datacenterId, node);

    /// <summary>Maintenance button of a node (<see cref="HoldsMaintenance" />); never in "view as".</summary>
    public bool CanMaintain(string? datacenterId, string? node) => !IsViewingAs && HoldsMaintenance(datacenterId, node);

    /// <summary>
    ///     Action scheduler for a limited account: a part of this datacenter (pools, VMs) and an action function on VMs;
    ///     null: on one of them. Only the "VM" target is then offered; the API rechecks each action on each VM.
    /// </summary>
    public bool PlansOnPart(string? datacenterId = null) =>
        Current is { } access && (datacenterId is null ? access.Grants.Select(g => AccessRules.DatacenterOf(g.ScopeType, g.ScopeId)).OfType<string>().Distinct(StringComparer.Ordinal)
            : [datacenterId]).Any(dc => ActionPlannerScope.MayPlanOnPart(f => AccessScope.Of(access.Grants, f), dc));

    /// <summary>Schedule, edit or delete on this datacenter: "Node maintenance" on all of it, or limited account; never in "view as".</summary>
    public bool CanPlan(string? datacenterId) => CanOnDatacenter(Entities.Constants.Capabilities.NodesMaintenance, datacenterId) || (!IsViewingAs && datacenterId is not null && PlansOnPart(datacenterId));

    /// <summary>
    ///     The function is not granted on the whole datacenter: its choice lists (storages, networks, ISOs, nodes) are reduced to the
    ///     person's object groups; an empty list says so in one line. The API remains the authority.
    /// </summary>
    public bool LimitedToGroups(string capability, string? datacenterId) =>
        Current is not null && datacenterId is not null && !HoldsOnDatacenter(capability, datacenterId);

    /// <summary>
    ///     "You lack the function …" sentence of a tool (null: allowed), on the chosen datacenter, otherwise on one of them. "View as" is
    ///     the preview of that person's rights: the note shows there too. The API rechecks.
    /// </summary>
    public string? MissingFunctionText(string capability, string? datacenterId)
    {
        var allowed = string.IsNullOrEmpty(datacenterId) ? Has(capability) : HoldsOnDatacenter(capability, datacenterId);
        var label = FunctionCatalog.Find(capability)?.Label ?? capability;
        // Maintenance held on a part of the datacenter (nodes, pool, group): no "you lack".
        return allowed ? null
            : !string.IsNullOrEmpty(datacenterId) && Current is { } access && AccessScope.Of(access.Grants, capability).TouchesDatacenter(datacenterId)
                ? Text.T("Tout le cluster demande la fonction « {0} » sur le datacenter entier ; vous ne l'avez que sur une partie (page Droits).", label)
                : Text.T("Il vous manque la fonction « {0} ». Demandez-la à un administrateur (page Droits).", label);
    }

    /// <summary>
    ///     Button that acts on VMs of a datacenter (eject a CD from the ISO page): the function somewhere in this datacenter (itself, one of
    ///     its pools or one of its VMs), the API then filtering each VM; never in "view as".
    /// </summary>
    public bool CanInDatacenter(string capability, string? datacenterId) =>
        !IsViewingAs && datacenterId is not null && Current is { } access && AccessScope.Of(access.Grants, capability).TouchesDatacenter(datacenterId);

    /// <summary>The right exists (that of the viewed person in "view as"), for an action on VMs of a datacenter (the function somewhere in this datacenter).</summary>
    public bool HoldsInDatacenter(string capability, string? datacenterId) =>
        datacenterId is not null && Current is { } access && AccessScope.Of(access.Grants, capability).TouchesDatacenter(datacenterId);

    /// <summary>Button that acts on a specific VM (console of a lab VM): the function on it, its pool or its datacenter; never in "view as".</summary>
    public bool CanOnGuest(string capability, string? datacenterId, int vmId, string? pool) => !IsViewingAs && HoldsOnGuest(capability, datacenterId, vmId, pool);

    /// <summary>
    ///     The function applies to this VM (itself, its pool or its datacenter), "view as" included: a row action is decided on the VM
    ///     of the row, not on the function held elsewhere (Docker, Vulnerabilities).
    /// </summary>
    public bool HoldsOnGuest(string capability, string? datacenterId, int vmId, string? pool) =>
        datacenterId is not null && Current is { } access && AccessRules.AllowsGuest(access.Grants, capability, datacenterId, vmId, pool);

    /// <summary>"Delete" this VM: "Create VMs" on it, not counting a template that is a member of a group (open to cloning only).</summary>
    public bool CanDeleteGuest(string? datacenterId, int vmId, string? pool) =>
        datacenterId is not null && Current is { } access && AccessRules.AllowsGuestDelete(access.Grants, datacenterId, vmId, pool);

    /// <summary>
    ///     Reason for a greyed bulk button: the function is missing on all the checked VMs (null: at least one has it, the API skips the
    ///     others). Rights not read: null (the API decides). A single computation for all the buttons of the bulk actions bar.
    /// </summary>
    public string? WhyNotOnGuests(string capability, IEnumerable<GuestSummary> guests) =>
        Current is { } access && !AccessRules.AllowsAnyGuest(access.Grants, capability, guests.Select(g => (g.DatacenterId, g.VmId, g.Pool)))
            ? Text.T("Droit « {0} » requis sur les VM cochées", FunctionCatalog.Find(capability)?.Label ?? capability)
            : null;

    /// <summary>"Stop" this job: "Stop" on its datacenter, or its launcher; never in "view as".</summary>
    public bool CanInterrupt(JobDto job) => !IsViewingAs && Current is { } access && JobAccessRules.CanInterrupt(access, job.DatacenterId, job.RequestedById);

    /// <summary>Answer a manual action of this job: the function on its datacenter, or its launcher; never in "view as".</summary>
    public bool CanAct(string capability, JobDto job) =>
        !IsViewingAs && Current is { } access && JobAccessRules.CanAct(access, capability, job.DatacenterId, job.RequestedById);

    /// <summary>
    ///     Arm this datacenter, as the API checks it: "Arm" somewhere in the datacenter (itself, one of its pools or one of its VMs); a
    ///     PBS server: "Operate PBS" on all. Never in "view as".
    /// </summary>
    public bool CanArm(DatacenterDto datacenter) =>
        !IsViewingAs && Current is { } access && (datacenter.Kind == EndpointKind.Pbs
            ? AccessScope.Of(access.Grants, Entities.Constants.Capabilities.PbsOperate).IsEverything
            : AccessScope.Of(access.Grants, Entities.Constants.Capabilities.Arming).TouchesDatacenter(datacenter.Id));

    /// <summary>
    ///     Does this person read this datacenter in full ("See the infrastructure" on all or on it), and not only a pool or some VMs? Pages
    ///     that cover a whole datacenter (tools, reports, Ceph). Unreadable rights: yes (the API decides).
    /// </summary>
    public bool ReadsWholeDatacenter(string datacenterId) => DashboardReads.ReadsWholeDatacenter(Current?.Grants, datacenterId);

    /// <summary>Does this person read the whole infrastructure ("See the infrastructure" on all)? Pages common to all datacenters (reverse proxy). Unreadable rights: yes (the API decides).</summary>
    public bool ReadsAllInfrastructure => Current is not { } access || AccessScope.Of(access.Grants, Entities.Constants.Capabilities.Infrastructure).IsEverything;

    public Task<EffectiveAccessDto?> EnsureLoadedAsync() => _Load.GetAsync();

    /// <summary>To be called again after a change of "view as" or of rights.</summary>
    public async Task ReloadAsync() => await _Load.ReloadAsync();

    private async Task<(bool Ok, EffectiveAccessDto? Value)> LoadAsync()
    {
        var read = ++_Reads;
        var clientsSpace = _Settings.GetTextAsync(InterfaceSettings.ClientsSpace);
        var response = await _Api.GetMyAccessAsync();
        var clients = await clientsSpace;
        // Older than the last question: dropped, whoever was waiting for it gets the rights of the last one.
        if (read != _Reads)
            return (true, await _Load.GetAsync());
        // Clients space: hidden as long as the setting does not show it; unreadable settings, its default.
        _ClientsHidden = !SettingRules.AsBoolean(clients);
        Current = response.Success ? response.Data : null;
        if (_ClientsHidden && Current is { } access)
            Current = access with { Spaces = [.. access.Spaces.Where(s => s != Entities.Constants.Spaces.Clients)] };
        Changed?.Invoke();
        return (response.Success, Current);
    }

    /// <summary>
    ///     Landing space, same rule as <see cref="UiAccess.Home" /> on the rights read: Clients for a role geared towards them (Support,
    ///     never the Lab first), otherwise Infrastructure if allowed, otherwise the person's first space.
    /// </summary>
    public string? HomeSpace => Current is { } access
        ? UiAccess.Of(_ => false, access, viewingAs: true, _ClientsHidden).Home
        : Spaces.Contains(Entities.Constants.Spaces.Infrastructure) ? Entities.Constants.Spaces.Infrastructure : Spaces.Count > 0 ? Spaces[0] : null;

    public bool IsViewingAs => _ViewAs.Target is not null;

    /// <summary>
    ///     What the interface offers (sidebar, palette, help): the session roles and its spaces, or, in "view as",
    ///     those of the viewed person.
    /// </summary>
    public UiAccess Ui(ClaimsPrincipal user) => UiAccess.Of(user.IsInRole, Current, IsViewingAs, _ClientsHidden, _ModulesOpen);

    /// <summary>Can the audit log be read (<see cref="UserRoles.ReadAudit" />, or the viewed person in "view as"): "Log" link, audit tile.</summary>
    public async Task<bool> CanReadAuditAsync(Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState>? authentication)
    {
        await EnsureLoadedAsync();
        var user = authentication is null ? new ClaimsPrincipal() : (await authentication).User;
        return Ui(user).InAny(UserRoles.ReadAudit);
    }
}
