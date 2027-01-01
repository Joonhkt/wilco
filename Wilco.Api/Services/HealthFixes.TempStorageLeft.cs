using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>Health point "temporary storage left on this cluster": one per storage that a cut restore did not remove. Unreadable: said by Health, never "all is well".</summary>
internal sealed class TempStorageLeftHealthContribution(PbsKeylessRestore keyless) : IHealthContribution
{
    public string Name => Messages.Sante_Check_TempStorageLeft;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        foreach (var storage in await keyless.LeftoversAsync(dc, ct))
            add(new HealthService.AlertId(HealthCheckIds.TempStorageLeft, storage), HealthSeverity.Warning, () => Messages.Sante_Category_Storage,
                () => string.Format(CultureInfo.CurrentCulture, Messages.Health_TempStorageLeft, storage), () => Messages.Health_TempStorageLeft_Detail,
                AppLinks.Datacenter(dc.Id));
    }
}

/// <summary>temp-storage-left: "Remove": this storage alone, read again just before (arming, audit).</summary>
internal sealed class TempStorageLeftFix(PbsKeylessRestore keyless, IInventoryService inventory) : IHealthFix
{
    public HealthFixRight Right { get; } = new(UserRoles.AddClusterStorage, Capabilities.NodesMaintenance);

    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.TempStorageLeft];
    public bool IsSafeAuto => false;
    public bool IsDeletion => true;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cause = HealthFixService.CauseOf(context.Finding);
        var left = await keyless.LeftoversAsync(await inventory.GetDatacenterAsync(context.TargetId, ct), ct);
        return context.Subject is { } storage && left.Contains(storage)
            ? new HealthFixDiagnosis(cause, Messages.Sante_Fix_TempStorageLeft_Gesture, "bi-x-circle", storage)
            : new HealthFixDiagnosis(cause, Blocker: Messages.Sante_Fix_TempStorageLeft_Done);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        if (context.Subject is not { } storage || !(await keyless.LeftoversAsync(datacenter, ct)).Contains(storage))
            throw ApiException.InvalidState(Messages.Sante_Fix_TempStorageLeft_Done);
        var number = await keyless.RemoveLeftAsync(datacenter, context.User, storage, ct);
        inventory.Invalidate(datacenter.Id);
        return new OperationResult { OperationNumber = number };
    }
}
