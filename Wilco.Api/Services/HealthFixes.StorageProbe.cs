using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     shared-storage-inactive: "Diagnose" an inactive shared storage (NFS, CIFS…): the server address read in the storage
///     configuration, then a ping and a TCP connection to the port of its service (read only, nothing sent), and the cause in one line. No
///     write: the action only says why; the light reading of the row does not probe, only the dialog does.
/// </summary>
internal sealed class SharedStorageProbeFix(IInventoryService inventory, IProxmoxClientFactory clients, INodeReachability reach, ISettingsService settings) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.SharedStorageInactive];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public bool IsHeavyRead => true;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var storage = context.Subject ?? "";
        if (context.Light)
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding));
        PveStorageConfig? config = null;
        try
        {
            var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
            config = (await clients.CreateReader(datacenter).GetAsync<List<PveStorageConfig>>("storage", ct: ct)).FirstOrDefault(c => c.Storage == storage);
        }
        catch (ApiException)
        {
            // Unreadable configuration: the cause says so (address not read), without failing the dialog.
        }

        var probe = StorageProbeRules.Probe(config?.Type, config?.Port);
        var host = config?.Server;
        bool? ping = null;
        bool? port = null;
        if (!string.IsNullOrWhiteSpace(host))
        {
            var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.ReturnProbeTimeoutSeconds)));
            var pinged = await reach.PingAsync(host, timeout, ct);
            ping = pinged.Unavailable ? null : pinged.Reached;
            if (probe is { } p)
                port = (await reach.ConnectAsync(host, p.Port, timeout, ct)).Reached;
        }

        return new HealthFixDiagnosis(StorageProbeRules.Cause(storage, host, probe, ping, port));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct) =>
        throw ApiException.InvalidState((await DiagnoseAsync(context, ct)).Cause);
}
