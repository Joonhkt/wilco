using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;

namespace Wilco.Api.Services;

internal sealed partial class DockerService
{
    /// <summary>
    ///     "Check rights" of a Docker host: the read-only probe through the saved connection (fingerprint required, never
    ///     retained from here), then the pure rule. Traced like "Test" (1693), failure included.
    /// </summary>
    public async Task<HostRightsDto> RightsAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var (datacenter, row, name) = await HostAsync(datacenterId, vmId, ct);
        if (await FromModuleAsync(row, null, module => module.RightsAsync(ct), ct) is not var (probe, error))
        {
            var run = await ExecuteAsync(row, name, HostRightsRules.DockerProbe(row.StacksDir), null, null, ct, pin: false);
            (probe, error) = (HostRightsRules.ParseDocker(run.Output), run.Error);
        }

        probe ??= HostRightsRules.ParseDocker("");
        string publicKey;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            publicKey = (await db.DockerKeys.AsNoTracking().OrderBy(k => k.Id).FirstOrDefaultAsync(ct))?.PublicKey ?? "";
        var tested = AuditDetail.Of(nameof(Messages.Docker_Audit_Tested), row.User, row.Address, row.Port);
        await audit.LogAsync(user, AuditActions.DockerHost, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext
            {
                EntityName = name, Datacenter = datacenter, Code = OperationCodes.DockerHostGestures.Test, Success = probe.Reached,
                Detail = probe.Reached || error is null ? tested : AuditDetail.Failure(tested, error)
            });
        return HostRightsRules.Docker(row.User, row.Address, row.Port, row.StacksDir, publicKey, probe, time.GetUtcNow());
    }
}
