using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Health point "destroying a pool stays allowed": read on Ceph itself, so whatever left it (deletion cut by a restart, withdrawal refused
///     because the production was no longer armed). Unreadable: said by Health, never "all is well".
/// </summary>
internal sealed class CephDeleteAllowedHealthContribution(ICephManageService ceph) : IHealthContribution
{
    public string Name => Messages.Sante_Check_CephDeleteAllowed;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        if (await ceph.DestroyLeftAllowedAsync(dc.Id, ct))
            add(new HealthService.AlertId(HealthCheckIds.CephDeleteAllowed), HealthSeverity.Critical, () => Messages.Sante_Category_Ceph,
                () => Messages.Health_CephDeleteAllowed, () => Messages.Health_CephDeleteAllowed_Detail, AppLinks.Ceph(dc.Id));
    }
}

/// <summary>ceph-delete-allowed: "Forbid again" by the SSH key, read again just before (arming, audit). Never alone: closing it is a write like another.</summary>
internal sealed class CephDeleteAllowedFix(ICephManageService ceph) : IHealthFix
{
    public HealthFixRight Right { get; } = new(UserRoles.ManageCeph, Capabilities.NodesMaintenance);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.CephDeleteAllowed];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cause = HealthFixService.CauseOf(context.Finding);
        return await ceph.DestroyLeftAllowedAsync(context.TargetId, ct)
            ? new HealthFixDiagnosis(cause, Messages.Sante_Fix_CephDeleteAllowed_Gesture, "bi-lock", "mon_allow_pool_delete")
            : new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_CephDeleteAllowed_Done);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!await ceph.DestroyLeftAllowedAsync(context.TargetId, ct))
            throw ApiException.InvalidState(Messages.Sante_Fix_CephDeleteAllowed_Done);
        await ceph.ForbidDestroyAsync(context.TargetId, context.User, ct);
        return new OperationResult();
    }
}
