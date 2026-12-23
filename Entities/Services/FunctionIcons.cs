using Entities.Constants;

namespace Entities.Services;

/// <summary>
///     Bootstrap icon of each catalog function (<see cref="Capabilities" />), for the "My permissions" list of the My account page: what
///     the function allows (see, start, open the console…) or the screen it opens. Every function has its own (checked by a test).
/// </summary>
public static class FunctionIcons
{
    /// <summary>Icon of an unknown function (role from a newer version, for example).</summary>
    public const string Default = "bi-check2-circle";

    // Functions from here, then those of the modules (Entities/Modules, Functions: their icon).
    private static readonly Dictionary<string, string> _Icons = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Capabilities.Infrastructure] = "bi-eye-fill",
        [Capabilities.VmPower] = "bi-power",
        [Capabilities.VmConsole] = "bi-terminal-fill",
        [Capabilities.VmCommand] = "bi-terminal",
        [Capabilities.VmSnapshots] = "bi-camera-fill",
        [Capabilities.VmSnapshotsDelete] = "bi-trash-fill",
        [Capabilities.VmBackups] = "bi-archive-fill",
        [Capabilities.VmMigrate] = "bi-arrow-left-right",
        [Capabilities.VmHa] = "bi-shield-fill-check",
        [Capabilities.VmDisks] = "bi-device-hdd-fill",
        [Capabilities.VmConfig] = "bi-gear-fill",
        [Capabilities.VmCreate] = "bi-window-stack",
        [Capabilities.TasksStop] = "bi-stop-circle-fill",
        [Capabilities.Tools] = "bi-tools",
        [Capabilities.NodesUpdate] = "bi-arrow-up-circle-fill",
        [Capabilities.NodesMaintenance] = "bi-wrench-adjustable-circle-fill",
        [Capabilities.Arming] = "bi-unlock-fill",
        [Capabilities.Pbs] = "bi-database-fill",
        [Capabilities.PbsOperate] = "bi-database-fill-gear",
        [Capabilities.LaboUse] = "bi-eyedropper",
        [Capabilities.Administration] = "bi-sliders",
        [Capabilities.LaboExtensions] = "bi-calendar-plus-fill",
        [Capabilities.ClientsView] = "bi-buildings-fill",
        [Capabilities.ClientsAccess] = "bi-box-arrow-up-right",
        [Capabilities.ClientsOperate] = "bi-play-circle-fill",
        [Capabilities.ClientsUpdate] = "bi-arrow-repeat",
        [Capabilities.ClientsDeploy] = "bi-rocket-takeoff-fill",
        [Capabilities.ClientsDestroy] = "bi-x-octagon-fill",
        [Capabilities.ClientsRegistry] = "bi-journal-text",
        [Capabilities.ClientsCatalog] = "bi-ui-checks-grid",
        [Capabilities.Datacenters] = "bi-buildings",
        [Capabilities.Certificates] = "bi-shield-lock",
        [Capabilities.AuditRead] = "bi-journal-check",
        [Capabilities.RightsManage] = "bi-person-badge-fill",
        [Capabilities.ViewAs] = "bi-person-bounding-box",
        [Capabilities.IntegrationsManage] = "bi-plug-fill",
        [Capabilities.SettingsManage] = "bi-sliders2",
        [Capabilities.ConfigurationTransfer] = "bi-box-arrow-in-down",
        [Capabilities.AppTemplatesManage] = "bi-box-seam",
        [Capabilities.AppInstall] = "bi-box-arrow-down",
        [Capabilities.Pilotage] = "bi-bar-chart-fill",
        [Capabilities.PilotageCosts] = "bi-currency-euro"
    }.Concat(Modules.ModuleCatalog.Functions.Select(f => KeyValuePair.Create(f.Id, f.Icon))).ToDictionary(StringComparer.Ordinal);

    /// <summary>Functions that have an icon.</summary>
    public static IReadOnlyCollection<string> Known => _Icons.Keys;

    /// <summary>Icon of the function, or <see cref="Default" />.</summary>
    public static string Of(string capability) => _Icons.GetValueOrDefault(capability, Default);
}
