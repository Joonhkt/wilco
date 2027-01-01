using Entities.Constants;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Checks of the State of wilco: prod without isolation, silent connector, link certificate, broken audit chain, audit key changed.</summary>
internal sealed partial class HealthService
{
    private const string WilcoStateLink = "/wilco-state";

    /// <summary>Checks taken from the State of wilco: shown only to whoever reads the State (<see cref="UserRoles.ReadWilcoState" />).</summary>
    internal static readonly string[] WilcoStateChecks =
    [
        HealthCheckIds.ProdNoIsolation, HealthCheckIds.ConnectorSilent, HealthCheckIds.LinkCertificate, HealthCheckIds.AuditChainBroken, HealthCheckIds.AuditKeyChanged,
        HealthCheckIds.AuditNotWritten, HealthCheckIds.VaultRescueMissing,
        HealthCheckIds.TasksStoppedByDeparture, HealthCheckIds.PortalPushTooBig, HealthCheckIds.PortalSilent
    ];

    private static readonly string[] _WilcoStateRoles = UserRoles.ReadWilcoState.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Does the person read the State of wilco (same roles as the page)?</summary>
    internal static bool ReadsWilcoState(IReadOnlyList<string> roles) => roles.Any(r => _WilcoStateRoles.Contains(r, StringComparer.Ordinal));

    /// <summary>
    ///     The alerts of the State of wilco page, taken as they are (same rules, <see cref="Entities.Services.EtatWilcoRules" />): a single
    ///     pass for the whole application, carried by the first block like the public address.
    /// </summary>
    private async Task CheckWilcoStateAsync(DatacenterRecord dc, AddFinding add, CancellationToken ct)
    {
        if (etatWilco is null)
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc))
            return;
        var state = await etatWilco.GetAsync(ct);
        foreach (var alert in state.Alerts)
            AddWilcoAlert(alert, add);
    }

    /// <summary>No recovery code for the vault: warning (not critical), with the first block; the State of wilco card creates one.</summary>
    private async Task CheckVaultRescueAsync(DatacenterRecord dc, AddFinding add, CancellationToken ct)
    {
        if (vaultRescue is null)
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc))
            return;
        if (!(await vaultRescue.EtatAsync(ct)).Exists)
            add(new(HealthCheckIds.VaultRescueMissing), HealthSeverity.Warning, () => Messages.Sante_Category_WilcoState, () => Messages.Health_VaultRescue_Missing,
                () => Messages.Health_VaultRescue_Missing_Detail, WilcoStateLink);
    }

    /// <summary>
    ///     wilco does nothing by itself on this datacenter or this PBS until a person allows it: a PBS added again no longer receives the copies of
    ///     the hosts, whatever the cluster. The choice of an administrator, not a failure.
    /// </summary>
    private async Task<IReadOnlyList<HealthFindingDto>> CheckAutomaticTasksAsync(DatacenterRecord point, CancellationToken ct)
    {
        if (!(await datacenters.GetAutomaticWaitsAsync(ct)).ContainsKey(point.Id))
            return [];
        var isPbs = point.Kind == EndpointKind.Pbs;
        return
        [
            HealthTexts.InEachLanguage(() => new HealthFindingDto
            {
                Severity = HealthSeverity.Info, Check = HealthCheckIds.AutomaticTasksWaiting, Category = Messages.Sante_Category_WilcoState,
                Title = string.Format(CultureInfo.CurrentCulture, Messages.Health_AutomaticTasks, point.Name),
                Detail = isPbs ? Messages.Health_AutomaticTasks_PbsDetail : Messages.Health_AutomaticTasks_Detail, DatacenterName = point.Name,
                Link = isPbs ? "/infrastructure?tab=pbs" : "/infrastructure"
            })
        ];
    }

    /// <summary>
    ///     Schedules stopped because their author no longer has a Proxmox identity: one item per former author, with the first block.
    ///     They are resumed in the Scheduler ("Resume": whoever resumes becomes their author).
    /// </summary>
    private async Task CheckStoppedTasksAsync(DatacenterRecord dc, AddFinding add, CancellationToken ct)
    {
        if (departedTasks is null)
            return;
        if (!HealthResults.IsFirst(await datacenters.GetAllAsync(ct), dc))
            return;
        foreach (var stopped in await departedTasks.StoppedAsync(ct))
            add(new(HealthCheckIds.TasksStoppedByDeparture, stopped.Email), HealthSeverity.Warning, () => Messages.Sante_Category_WilcoState,
                () => string.Format(CultureInfo.CurrentCulture, Entities.Services.Words.Of(stopped.Count, Messages.Health_TasksStoppedOne, Messages.Health_TasksStopped), stopped.Email, stopped.Count),
                () => string.Format(CultureInfo.CurrentCulture, Messages.Health_TasksStopped_Detail, stopped.Email, stopped.Count), "/tools/action-planner");
    }

    /// <summary>Health item of a State alert (pure core of the mapping, tested without a database).</summary>
    private static void AddWilcoAlert(EtatAlerteDto alert, AddFinding add)
    {
        string Subject() => alert.PieceId == "portal" ? Messages.Etat_Portal : string.Format(CultureInfo.CurrentCulture, Messages.Etat_Connector, alert.Subject);
        switch (alert.Kind)
        {
            case EtatAlerteKind.ProdWithoutIsolation:
                add(new(HealthCheckIds.ProdNoIsolation), alert.Severity, () => Messages.Sante_Category_WilcoState,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_ProdNoIsolation, alert.Subject), () => Messages.Health_ProdNoIsolation_Detail, WilcoStateLink);
                break;
            case EtatAlerteKind.ConnectorSilent when alert.Value is { } minutes:
                add(new(HealthCheckIds.ConnectorSilent, alert.PieceId), alert.Severity, () => Messages.Sante_Category_WilcoState,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_ConnectorSilent, alert.Subject, minutes),
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_ConnectorSilent_Detail, alert.Subject, minutes,
                        alert.At?.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)), WilcoStateLink);
                break;
            case EtatAlerteKind.ConnectorSilent:
                add(new(HealthCheckIds.ConnectorSilent, alert.PieceId), alert.Severity, () => Messages.Sante_Category_WilcoState,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_ConnectorSilent_Never, alert.Subject), () => Messages.Health_ConnectorSilent_Never_Detail,
                    WilcoStateLink);
                break;
            case EtatAlerteKind.CertificateExpiring:
                var date = () => alert.At?.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
                add(new(HealthCheckIds.LinkCertificate, alert.PieceId), alert.Severity, () => Messages.Sante_Category_WilcoState,
                    () => string.Format(CultureInfo.CurrentCulture, alert.Severity == HealthSeverity.Critical ? Messages.Health_LinkCert_Expired : Messages.Health_LinkCert_Expiring,
                        Subject(), alert.Value),
                    () => string.Format(CultureInfo.CurrentCulture, alert.Severity == HealthSeverity.Critical ? Messages.Health_LinkCert_Expired_Detail : Messages.Health_LinkCert_Expiring_Detail,
                        Subject(), date(), date()), WilcoStateLink);
                break;
            case EtatAlerteKind.AuditChainBroken:
                add(new(HealthCheckIds.AuditChainBroken), alert.Severity, () => Messages.Sante_Category_WilcoState, () => Messages.Health_AuditChain_Broken,
                    () => alert.Value is { } line ? string.Format(CultureInfo.CurrentCulture, Messages.Health_AuditChain_Broken_Detail, line) : Messages.Health_AuditChain_Broken_NoLine,
                    "/audit");
                break;
            case EtatAlerteKind.AuditKeyChanged:
                add(new(HealthCheckIds.AuditKeyChanged), alert.Severity, () => Messages.Sante_Category_WilcoState, () => Messages.Health_AuditKey_Changed,
                    () => Messages.Health_AuditKey_Changed_Detail, WilcoStateLink);
                break;
            case EtatAlerteKind.AuditNotWritten:
                add(new(HealthCheckIds.AuditNotWritten), alert.Severity, () => Messages.Sante_Category_WilcoState, () => Messages.Health_Audit_NotWritten,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_Audit_NotWritten_Detail, alert.At?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)),
                    WilcoStateLink);
                break;
            case EtatAlerteKind.PortalSilent:
                add(new(HealthCheckIds.PortalSilent), alert.Severity, () => Messages.Sante_Category_WilcoState,
                    () => string.Format(CultureInfo.CurrentCulture, Messages.Health_PortalSilent, alert.Value ?? 0),
                    () => alert.At is { } last
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Health_PortalSilent_Detail, alert.Value ?? 0, last.ToLocalTime().ToString("t", CultureInfo.CurrentCulture))
                        : Messages.Health_PortalSilent_Never_Detail, WilcoStateLink);
                break;
            case EtatAlerteKind.PortalPushTooBig:
                var dropped = alert.Severity == HealthSeverity.Critical;
                add(new(HealthCheckIds.PortalPushTooBig), alert.Severity, () => Messages.Sante_Category_WilcoState,
                    () => string.Format(CultureInfo.CurrentCulture, dropped ? Messages.Health_PortalPush_Dropped : Messages.Health_PortalPush_Trimmed, alert.Subject),
                    () => dropped ? Messages.Health_PortalPush_Dropped_Detail : Messages.Health_PortalPush_Trimmed_Detail, WilcoStateLink);
                break;
        }
    }
}
