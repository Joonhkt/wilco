using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Health item "VMs on an old QEMU": one per datacenter, each VM with its version and the one installed on its node;
///     Information, Warning when more than half of the running VMs are concerned. The button opens "Relaunch by migration".
///     Reading kept "sante.qemu.cache" minutes (one status/current per running VM).
/// </summary>
internal sealed class QemuOutdatedHealthContribution(ToolsService tools, ISettingsService settings) : IHealthContribution
{
    private const int MaxItems = 50;

    public string Name => Messages.Health_Qemu_Name;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        if (!settings.GetBoolean(QemuRefreshSettings.HealthEnabled))
            return;
        var reading = await tools.ReadQemuAsync(dc, fresh: false, ct);
        var outdated = reading.Outdated;
        if (outdated.Count == 0)
            return;
        var severity = outdated.Count * 2 > reading.Running.Count ? HealthSeverity.Warning : HealthSeverity.Info;
        add(new HealthService.AlertId(HealthCheckIds.VmQemuOutdated), severity, () => Messages.Sante_Category_Vm,
            () => string.Format(CultureInfo.CurrentCulture, Messages.Health_Qemu_Title, outdated.Count), () => Messages.Health_Qemu_Detail,
            AppLinks.Tool(dc.Id, ToolIds.QemuRefresh),
            () => [.. outdated.Take(MaxItems).Select(g => new HealthItemDto
            {
                Label = g.Name, Link = AppLinks.Guest(dc.Id, g.VmId),
                Note = string.Format(CultureInfo.CurrentCulture, Messages.Health_Qemu_Item, reading.Status[g.VmId].RunningQemu, reading.InstalledOn(g.Node))
            })]);
    }
}
