using Entities.Models;
using Entities.Resources;
using Wilco.Api.Connectors;

namespace Wilco.Api.Services;

/// <summary>"Gatus unreachable": "Read again" reruns the reading of the Gatus API; failure = the reason comes up, nothing is written.</summary>
internal sealed class GatusReadFix(IGatusClient gatus) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.GatusDown];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Messages.Sante_Fix_Gatus_Gesture, "bi-arrow-repeat"));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        await gatus.GetEndpointsAsync(ct);
        return new OperationResult();
    }
}
