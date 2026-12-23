using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Built-in role: stable identifier, name, description and original functions.</summary>
/// <param name="Id">Identifier (<see cref="Profiles" />), that of the assignments and of the Lab quotas.</param>
/// <param name="Name">Displayed name.</param>
/// <param name="Description">What the role allows.</param>
/// <param name="Functions">Original functions (without the functions they imply).</param>
/// <param name="Locked">Infra admin (all functions, always) and Blocked (none): neither editable nor deletable.</param>
public sealed record BuiltInRole(string Id, string Name, string Description, IReadOnlyList<string> Functions, bool Locked = false);

/// <summary>
///     Pure core of the function catalog: every function of the application (stable identifier, label, description, group, scopes that make
///     sense for it, functions it implies, derived authorization role), and the built-in roles. Every API controller action is attached to a
///     function (<c>[Function]</c> attribute, checked by a test).
/// </summary>
public static class FunctionCatalog
{
    private static readonly ScopeType[] _Global = [ScopeType.All];
    private static readonly ScopeType[] _WholeDatacenter = [ScopeType.All, ScopeType.Datacenter];
    private static readonly ScopeType[] _Infra = [ScopeType.All, ScopeType.Datacenter, ScopeType.Pool, ScopeType.Vm];
    private static readonly ScopeType[] _Clients = [ScopeType.All, ScopeType.Datacenter, ScopeType.Client, ScopeType.Vm];
    private static readonly ScopeType[] _Labo = [ScopeType.All, ScopeType.Labo];

    /// <summary>VM operations: seeing the infrastructure and arming come with them, on the same scope.</summary>
    private static readonly string[] _VmWrite = [Capabilities.Infrastructure, Capabilities.Arming];

    /// <summary>All functions, in the order of the catalog (and of <see cref="Capabilities.All" />).</summary>
    public static IReadOnlyList<FunctionDto> All => _All.Value;

    private static readonly PerLanguage<IReadOnlyList<FunctionDto>> _All = new(() =>
    [
        // ------------------------------------------------------------ Infrastructure
        Fn(Capabilities.Infrastructure, FunctionGroup.Infrastructure, Messages.Function_Infrastructure, Messages.Function_Infrastructure_Description,
            _Infra),
        Fn(Capabilities.VmPower, FunctionGroup.Infrastructure, Messages.Function_VmPower, Messages.Function_VmPower_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmConsole, FunctionGroup.Infrastructure, Messages.Function_VmConsole, Messages.Function_VmConsole_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmCommand, FunctionGroup.Infrastructure, Messages.Function_VmCommand, Messages.Function_VmCommand_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.AppInstall, FunctionGroup.Infrastructure, Messages.Function_AppInstall, Messages.Function_AppInstall_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmSnapshots, FunctionGroup.Infrastructure, Messages.Function_VmSnapshots, Messages.Function_VmSnapshots_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmSnapshotsDelete, FunctionGroup.Infrastructure, Messages.Function_VmSnapshotsDelete, Messages.Function_VmSnapshotsDelete_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmBackups, FunctionGroup.Infrastructure, Messages.Function_VmBackups, Messages.Function_VmBackups_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmMigrate, FunctionGroup.Infrastructure, Messages.Function_VmMigrate, Messages.Function_VmMigrate_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmHa, FunctionGroup.Infrastructure, Messages.Function_VmHa, Messages.Function_VmHa_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmDisks, FunctionGroup.Infrastructure, Messages.Function_VmDisks, Messages.Function_VmDisks_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmConfig, FunctionGroup.Infrastructure, Messages.Function_VmConfig, Messages.Function_VmConfig_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.VmCreate, FunctionGroup.Infrastructure, Messages.Function_VmCreate, Messages.Function_VmCreate_Description,
            _WholeDatacenter, _VmWrite, writes: true),
        Fn(Capabilities.TasksStop, FunctionGroup.Infrastructure, Messages.Function_TasksStop, Messages.Function_TasksStop_Description,
            _Infra, _VmWrite, writes: true),
        Fn(Capabilities.Tools, FunctionGroup.Infrastructure, Messages.Function_Tools, Messages.Function_Tools_Description,
            _WholeDatacenter, _VmWrite, writes: true),
        Fn(Capabilities.NodesUpdate, FunctionGroup.Infrastructure, Messages.Function_NodesUpdate, Messages.Function_NodesUpdate_Description,
            _WholeDatacenter, _VmWrite, writes: true),
        Fn(Capabilities.NodesMaintenance, FunctionGroup.Infrastructure, Messages.Function_NodesMaintenance, Messages.Function_NodesMaintenance_Description,
            _WholeDatacenter, _VmWrite, writes: true),
        Fn(Capabilities.Arming, FunctionGroup.Infrastructure, Messages.Function_Arming, Messages.Function_Arming_Description,
            _Infra, [Capabilities.Infrastructure]),
        Fn(Capabilities.Pbs, FunctionGroup.Infrastructure, Messages.Function_Pbs, Messages.Function_Pbs_Description, _Global),
        Fn(Capabilities.PbsOperate, FunctionGroup.Infrastructure, Messages.Function_PbsOperate, Messages.Function_PbsOperate_Description,
            _Global, [Capabilities.Pbs],
            writes: true),

        // ------------------------------------------------------------ Labo
        Fn(Capabilities.LaboUse, FunctionGroup.Labo, Messages.Function_LaboUse, Messages.Function_LaboUse_Description, _Labo, writes: true),
        Fn(Capabilities.Administration, FunctionGroup.Labo, Messages.Function_Administration, Messages.Function_Administration_Description,
            _Global, [Capabilities.LaboUse, Capabilities.LaboExtensions], writes: true),
        // The Lab space (where the requests are) comes with it: "Use the Lab" without a configured quota does not open any creation.
        Fn(Capabilities.LaboExtensions, FunctionGroup.Labo, Messages.Function_LaboExtensions, Messages.Function_LaboExtensions_Description,
            _Global, [Capabilities.LaboUse], writes: true),

        // ------------------------------------------------------------ Clients
        Fn(Capabilities.ClientsView, FunctionGroup.Clients, Messages.Function_ClientsView, Messages.Function_ClientsView_Description, _Clients),
        Fn(Capabilities.ClientsAccess, FunctionGroup.Clients, Messages.Function_ClientsAccess, Messages.Function_ClientsAccess_Description,
            _Clients, [Capabilities.ClientsView]),
        Fn(Capabilities.ClientsOperate, FunctionGroup.Clients, Messages.Function_ClientsOperate, Messages.Function_ClientsOperate_Description,
            _Clients, [Capabilities.ClientsView], writes: true),
        Fn(Capabilities.ClientsUpdate, FunctionGroup.Clients, Messages.Function_ClientsUpdate, Messages.Function_ClientsUpdate_Description,
            _Clients, [Capabilities.ClientsView], writes: true),
        Fn(Capabilities.ClientsDeploy, FunctionGroup.Clients, Messages.Function_ClientsDeploy, Messages.Function_ClientsDeploy_Description,
            _Clients, [Capabilities.ClientsView], writes: true),
        Fn(Capabilities.ClientsDestroy, FunctionGroup.Clients, Messages.Function_ClientsDestroy, Messages.Function_ClientsDestroy_Description,
            _Clients, [Capabilities.ClientsView], writes: true),
        Fn(Capabilities.ClientsRegistry, FunctionGroup.Clients, Messages.Function_ClientsRegistry, Messages.Clients_Function_ClientsRegistry_Description,
            _Global, [Capabilities.ClientsView],
            writes: true),
        Fn(Capabilities.ClientsCatalog, FunctionGroup.Clients, Messages.Function_ClientsCatalog, Messages.Function_ClientsCatalog_Description,
            _Global, [Capabilities.ClientsView],
            writes: true),

        // ------------------------------------------------------------ Administration
        Fn(Capabilities.Datacenters, FunctionGroup.Administration, Messages.Function_Datacenters, Messages.Function_Datacenters_Description, _Global,
            [Capabilities.Infrastructure, Capabilities.Pbs], writes: true),
        Fn(Capabilities.Certificates, FunctionGroup.Administration, Messages.Function_Certificates, Messages.Function_Certificates_Description, _Global,
            [Capabilities.Infrastructure, Capabilities.Arming], writes: true),
        Fn(Capabilities.AuditRead, FunctionGroup.Administration, Messages.Function_AuditRead, Messages.Function_AuditRead_Description, _WholeDatacenter),
        Fn(Capabilities.RightsManage, FunctionGroup.Administration, Messages.Function_RightsManage, Messages.Function_RightsManage_Description,
            _Global, writes: true),
        Fn(Capabilities.ViewAs, FunctionGroup.Administration, Messages.Function_ViewAs, Messages.Function_ViewAs_Description, _Global),
        Fn(Capabilities.IntegrationsManage, FunctionGroup.Administration, Messages.Function_IntegrationsManage, Messages.Function_IntegrationsManage_Description,
            _Global, writes: true),
        Fn(Capabilities.SettingsManage, FunctionGroup.Administration, Messages.Function_SettingsManage, Messages.Function_SettingsManage_Description,
            _Global, writes: true),
        // Export and import of the configuration: separate from Settings, given to administrators only (no built-in role by default).
        Fn(Capabilities.ConfigurationTransfer, FunctionGroup.Administration, Messages.Function_ConfigurationTransfer,
            Messages.Function_ConfigurationTransfer_Description, _Global, writes: true),
        // Application templates: their lines run as root inside the VMs, same rank as the free command; never through an API key.
        Fn(Capabilities.AppTemplatesManage, FunctionGroup.Administration, Messages.Function_AppTemplatesManage,
            Messages.Function_AppTemplatesManage_Description, _Global, [Capabilities.Infrastructure], writes: true),

        // ------------------------------------------------------------ Pilotage
        Fn(Capabilities.Pilotage, FunctionGroup.Pilotage, Messages.Function_Pilotage, Messages.Function_Pilotage_Description, _Global),
        Fn(Capabilities.PilotageCosts, FunctionGroup.Pilotage, Messages.Function_PilotageCosts, Messages.Function_PilotageCosts_Description,
            _Global, [Capabilities.Pilotage], writes: true),

        // ------------------------------------------------------------ Modules (Entities/Modules, Functions), appended
        .. Modules.ModuleCatalog.Functions.Select(f => Fn(f.Id, f.Group, Localization.Text.T(f.Label), Localization.Text.T(f.Description),
            [.. f.Scopes.Prepend(ScopeType.All).Distinct()], f.Implies is null ? null : [.. f.Implies], f.Writes))
    ]);

    private static Dictionary<string, FunctionDto> _ById => _ByIdByLanguage.Value;

    private static readonly PerLanguage<Dictionary<string, FunctionDto>> _ByIdByLanguage = new(() => All.ToDictionary(f => f.Id, StringComparer.Ordinal));
    private static readonly Dictionary<string, int> _Ranks = All.Select((f, i) => (f.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.Ordinal);

    /// <summary>Built-in roles, in the order of <see cref="Profiles.All" />; created at startup if missing.</summary>
    public static IReadOnlyList<BuiltInRole> BuiltInRoles => _BuiltInRoles.Value;

    private static readonly PerLanguage<IReadOnlyList<BuiltInRole>> _BuiltInRoles = new(CreateBuiltInRoles);

    /// <summary>
    ///     Built-in roles as stored in the database: in French, the original language, whatever the person's language (creation, "Back to the
    ///     original functions", "changed" badge).
    /// </summary>
    private static readonly Lazy<Dictionary<string, BuiltInRole>> _BuiltInOrigin = new(() =>
    {
        var culture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            return CreateBuiltInRoles().ToDictionary(r => r.Id, StringComparer.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    });

    private static IReadOnlyList<BuiltInRole> CreateBuiltInRoles() =>
    [
        new(Profiles.AdminInfra, Messages.Profile_AdminInfra, Messages.Profile_AdminInfra_Description, Capabilities.All, Locked: true),
        new(Profiles.LectureInfra, Messages.Profile_LectureInfra, Messages.Profile_LectureInfra_Description,
            [Capabilities.Infrastructure, Capabilities.Pbs]),
        new(Profiles.OperateurInfra, Messages.Profile_OperateurInfra, Messages.Profile_OperateurInfra_Description,
            [Capabilities.Infrastructure, Capabilities.Pbs, Capabilities.VmPower, Capabilities.VmConsole, Capabilities.VmSnapshots, Capabilities.VmBackups]),
        new(Profiles.OperateurClient, Messages.Profile_OperateurClient, Messages.Clients_Profile_OperateurClient_Description,
            [
                Capabilities.ClientsView, Capabilities.ClientsAccess, Capabilities.ClientsOperate, Capabilities.ClientsUpdate, Capabilities.ClientsDeploy,
                Capabilities.ClientsDestroy, Capabilities.ClientsRegistry, Capabilities.ClientsCatalog
            ]),
        new(Profiles.SupportClient, Messages.Profile_SupportClient, Messages.Profile_SupportClient_Description,
            [Capabilities.ClientsView, Capabilities.ClientsAccess, Capabilities.ClientsOperate, Capabilities.LaboUse]),
        new(Profiles.Developpeur, Messages.Profile_Developpeur, Messages.Profile_Developpeur_Description, [Capabilities.LaboUse]),
        new(Profiles.Direction, Messages.Profile_Direction, Messages.Profile_Direction_Description, [Capabilities.Pilotage]),
        new(Profiles.Bloque, Messages.Profile_Bloque, Messages.Profile_Bloque_Description, [], Locked: true)
    ];

    private static Dictionary<string, BuiltInRole> _BuiltIn => _BuiltInByLanguage.Value;

    private static readonly PerLanguage<Dictionary<string, BuiltInRole>> _BuiltInByLanguage = new(() => BuiltInRoles.ToDictionary(r => r.Id, StringComparer.Ordinal));

    public static FunctionDto? Find(string id) => _ById.GetValueOrDefault(id);

    public static bool IsKnown(string id) => _ById.ContainsKey(id);

    /// <summary>French labels (database language, like the Permissions screen) of these functions, for the audit; the identifier of an unknown function; "aucune" without any function.</summary>
    public static string FrenchLabels(IReadOnlyCollection<string> functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        return functions.Count == 0
            ? "aucune"
            : LanguageScope.Render(Languages.French, () => string.Join(", ", functions.Select(f => Find(f)?.Label ?? f)));
    }

    public static BuiltInRole? BuiltIn(string roleId) => _BuiltIn.GetValueOrDefault(roleId);

    /// <summary>Built-in role in French, as stored in the database, whatever the person's language.</summary>
    public static BuiltInRole? BuiltInOrigin(string roleId) => _BuiltInOrigin.Value.GetValueOrDefault(roleId);

    /// <summary>
    ///     Displayed name of a role: a built-in role that keeps its original name takes the catalog's one, in the person's language
    ///     ("Blocked" for "Bloqué"); any other keeps its own.
    /// </summary>
    public static string RoleName(string roleId, string storedName) =>
        BuiltInOrigin(roleId) is { } origin && origin.Name == storedName && BuiltIn(roleId) is { } builtIn ? builtIn.Name : storedName;

    /// <summary>
    ///     Name of a built-in role in the person's language, when only its stored name (in French) is known: "Infra operator" for
    ///     "Opérateur infra"; any other name (custom role, or already translated) as it is.
    /// </summary>
    public static string RoleNameFromStored(string storedName) =>
        _BuiltInOrigin.Value.Values.FirstOrDefault(origin => origin.Name == storedName) is { } found && BuiltIn(found.Id) is { } builtIn ? builtIn.Name : storedName;

    /// <summary>Displayed description of a role: the original one of a built-in role, in the person's language; any other as it is.</summary>
    public static string RoleDescription(string roleId, string storedDescription) =>
        BuiltInOrigin(roleId) is { } origin && origin.Description == storedDescription && BuiltIn(roleId) is { } builtIn ? builtIn.Description : storedDescription;

    /// <summary>Rank in the catalog (sorting of effective rights); an unknown function goes last.</summary>
    public static int Rank(string id) => _Ranks.TryGetValue(id, out var rank) ? rank : int.MaxValue;

    /// <summary>
    ///     Does the function make sense on this scope? On an object group: if it opens something on at least one kind of member
    ///     (<see cref="ObjectGroupRules.ValidOnGroups" />).
    /// </summary>
    public static bool ValidOn(string function, ScopeType scope) =>
        _ById.TryGetValue(function, out var f) && (scope == ScopeType.Group ? ObjectGroupRules.ValidOnGroups(function) : f.Scopes.Contains(scope));

    /// <summary>Ticked functions and all those they imply (transitively), in catalog order; unknown ones are ignored.</summary>
    public static IReadOnlyList<string> Expand(IEnumerable<string> functions)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(functions.Where(IsKnown));
        while (pending.TryPop(out var id))
        {
            if (!result.Add(id))
                continue;
            foreach (var implied in _ById[id].Implies)
                pending.Push(implied);
        }

        return [.. result.OrderBy(Rank)];
    }

    /// <summary>Functions given automatically by the ticked ones (ticked and greyed boxes of the editor), without the ticked ones themselves.</summary>
    public static IReadOnlyList<string> ImpliedBy(IReadOnlyCollection<string> functions) =>
        [.. Expand(functions).Where(f => !functions.Contains(f, StringComparer.Ordinal))];

    /// <summary>Scopes on which these functions give at least something (choice of the scope of an assignment).</summary>
    public static IReadOnlyList<ScopeType> ScopesOf(IEnumerable<string> functions)
    {
        var expanded = Expand(functions);
        return [.. Enum.GetValues<ScopeType>().Where(scope => expanded.Any(f => ValidOn(f, scope)))];
    }

    /// <summary>Spaces opened by these functions (preview "this role opens the spaces …").</summary>
    public static IReadOnlyList<string> SpacesOf(IEnumerable<string> functions)
    {
        var expanded = Expand(functions);
        var spaces = new List<string>();
        if (expanded.Any(f => _ById[f].Group == FunctionGroup.Infrastructure))
            spaces.Add(Spaces.Infrastructure);
        if (expanded.Contains(Capabilities.LaboUse))
            spaces.Add(Spaces.Labo);
        if (expanded.Contains(Capabilities.ClientsView))
            spaces.Add(Spaces.Clients);
        return spaces;
    }

    /// <summary>
    ///     Base "Proxmox" role (Entra app role, accounts from the configuration): identifier of its implicit assignment, on all. It keeps what
    ///     it gave before roles existed (all infrastructure functions: VM operations, tools, node updates, PBS, arming), without datacenter
    ///     administration or rights. It is not a role of the Permissions page.
    /// </summary>
    public const string LegacyProxmoxRole = UserRoles.Proxmox;

    /// <summary>
    ///     Functions of the base "Proxmox" role: the whole Infrastructure group, except the free command inside a VM (root in the guest: never
    ///     given by an implicit role).
    /// </summary>
    public static IReadOnlyList<string> LegacyProxmoxFunctions { get; } =
        [.. All.Where(f => f.Group == FunctionGroup.Infrastructure && f.Id is not (Capabilities.VmCommand or Capabilities.AppInstall)).Select(f => f.Id)];

    /// <summary>Functions of a base role carried by the token (outside the Permissions page), null for any other identifier.</summary>
    public static IReadOnlyList<string>? LegacyFunctions(string roleId) => roleId == LegacyProxmoxRole ? LegacyProxmoxFunctions : null;

    /// <summary>Original functions of a built-in role (all of them for Infra admin), empty for an unknown role.</summary>
    public static IReadOnlyList<string> DefaultFunctions(string roleId) => _BuiltIn.TryGetValue(roleId, out var role) ? role.Functions : [];

    /// <summary>Functions given by each built-in role, as originally (fallback when the database does not have its roles yet).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> DefaultRoleFunctions { get; } =
        BuiltInRoles.ToDictionary(r => r.Id, r => r.Functions, StringComparer.Ordinal);

    public static string GroupLabel(FunctionGroup group) => group switch
    {
        FunctionGroup.Infrastructure => Messages.FunctionGroup_Infrastructure,
        FunctionGroup.Labo => Messages.FunctionGroup_Labo,
        FunctionGroup.Clients => Messages.FunctionGroup_Clients,
        FunctionGroup.Administration => Messages.FunctionGroup_Administration,
        FunctionGroup.Pilotage => Messages.FunctionGroup_Pilotage,
        _ => group.ToString()
    };

    private static FunctionDto Fn(string id, FunctionGroup group, string label, string description, ScopeType[] scopes, string[]? implies = null,
        bool writes = false) =>
        new()
        {
            Id = id, Group = group, Label = label, Description = description, Scopes = scopes, Implies = implies ?? [], Role = UserRoles.Of(id),
            Writes = writes
        };
}
