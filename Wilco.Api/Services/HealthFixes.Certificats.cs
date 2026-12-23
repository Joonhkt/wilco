using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Proxmox;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     "Certificate expiring soon": ACME configured on the node, "Renew with ACME" starts the node's renewal (job,
///     armed); otherwise, no action here: the certificate is imported from Administration › Certificates (files to choose).
/// </summary>
internal sealed class CertificateHealthFix(IInventoryService inventory, IProxmoxClientFactory clients, IClusterNodeOpsService ops) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.Certificate];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cause = HealthFixService.CauseOf(context.Finding);
        if (context.Subject is not { Length: > 0 } node)
            return new HealthFixDiagnosis(cause);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var config = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/config", ct: ct);
        return ClusterNodeOpsService.AcmeConfigured(config)
            ? new HealthFixDiagnosis(cause, Messages.Sante_Fix_Certificate_Acme, "bi-arrow-repeat", node)
            : new HealthFixDiagnosis(cause, TargetLabel: node, Blocker: Messages.Sante_Fix_Certificate_Import);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        // Diagnosis read again: without a node (all those of the datacenter) or without ACME, nothing is started; the job is returned to be tracked.
        var diagnosis = await DiagnoseAsync(context, ct);
        if (context.Subject is not { Length: > 0 } || diagnosis.Gesture is null)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        var job = await ops.StartCertificatesAsync(context.TargetId, context.User, ct, context.Subject);
        return new OperationResult { Job = job, OperationNumber = job.OperationNumber };
    }
}
