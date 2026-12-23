using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Health item "HA: placement ignoring RAM": one per datacenter of at least 2 online nodes where VMs are under HA and
///     whose placement (<c>crs: ha</c>) is "basic" or missing; "static" and "dynamic" are not reported. Unreadable option: nothing.
/// </summary>
internal sealed class HaCrsBasicHealthContribution(IInventoryService inventory, IClusterConfigService config, ISettingsService settings) : IHealthContribution
{
    public string Name => Messages.Sante_Check_HaCrs;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        if (!settings.GetBoolean(HaCrsSettings.Advice))
            return;
        var overview = await inventory.GetOverviewAsync(dc.Id, AppUser.System, ct);
        var haResources = overview.HaResources.Count;
        if (haResources == 0 || overview.Nodes.Count(n => n.Online) < 2)
            return;
        string? crsHa;
        try
        {
            crsHa = (await config.GetOptionValuesAsync(dc.Id, ct)).CrsHa;
        }
        catch (ApiException)
        {
            return;
        }

        if (!ClusterOptionsRules.AdvisesStaticCrs(crsHa, haResources, overview.Nodes.Count(n => n.Online)))
            return;
        add(new HealthService.AlertId(HealthCheckIds.HaCrsBasic), HealthSeverity.Info, () => Messages.Sante_Category_Ha, () => Messages.Health_HaCrsBasic,
            () => string.Format(CultureInfo.CurrentCulture, Messages.Health_HaCrsBasic_Detail, haResources), AppLinks.Datacenter(dc.Id, "options"));
    }
}

/// <summary>
///     ha-crs-basic: "Set to static": writes <c>crs: ha=static</c> through <c>ClusterConfigService.SaveOptionsAsync</c> (arming veto,
///     "cluster options" audit, refusal if the option has changed in the meantime, <c>crs</c> sub-keys kept). No VM is moved: only the next
///     start or the next recovery by HA takes it into account. Never done on its own.
/// </summary>
internal sealed class HaCrsStaticFix(IClusterConfigService config, IInventoryService inventory) : IHealthFix
{
    /// <summary>Right of the cluster options, which this action replays.</summary>
    public HealthFixRight Right { get; } = new(UserRoles.ManageClusterOptions, Capabilities.NodesMaintenance);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.HaCrsBasic];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = await config.GetOptionValuesAsync(context.TargetId, ct);
        var overview = await inventory.GetOverviewAsync(context.TargetId, context.User, ct);
        if (!ClusterOptionsRules.IsBasicCrs(options.CrsHa))
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Crs_Already, options.CrsHa));
        if (!ClusterOptionsRules.AdvisesStaticCrs(options.CrsHa, overview.HaResources.Count, overview.Nodes.Count(n => n.Online)))
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: Messages.Sante_Fix_Crs_Moot);
        return new HealthFixDiagnosis(Messages.Sante_Fix_Crs_Cause, Messages.Sante_Fix_Crs_Gesture, "bi-sliders", overview.Health.ClusterName ?? overview.Datacenter.Name);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = await config.GetOptionValuesAsync(context.TargetId, ct);
        // Item still displayed while the placement changed elsewhere ("dynamic" set since): never moved back.
        if (!ClusterOptionsRules.IsBasicCrs(options.CrsHa))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Crs_Already, options.CrsHa));
        await config.SaveOptionsAsync(context.TargetId,
            new ClusterOptionsRequest { Group = ClusterOptionsGroup.Ha, Values = options with { CrsHa = "static" }, Seen = options }, context.User, ct);
        return new OperationResult();
    }
}
