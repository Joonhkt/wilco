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

/// <summary>Backups of the VMs of a datacenter, for the Backup column of the VM tab of its page.</summary>
public interface IDatacenterBackupsService
{
    /// <summary>
    ///     Last backup (all backup storages of the online nodes, read shared with the Clients space and kept for the time of
    ///     its setting) and last vzdump failure (read shared with the PBS page) of each VM of the datacenter that the caller sees.
    /// </summary>
    Task<DatacenterBackupsDto> GetAsync(string datacenterId, CancellationToken ct);
}

internal sealed class DatacenterBackupsService(
    IInventoryService inventory,
    IClientState state,
    IPbsWriterService writers,
    IPbsServerRepository pbsServers,
    IAccessContext access,
    ISettingsService settings,
    ILogger<DatacenterBackupsService> logger) : IDatacenterBackupsService
{
    public async Task<DatacenterBackupsDto> GetAsync(string datacenterId, CancellationToken ct)
    {
        // Only their VMs (the whole datacenter, a pool or VMs); a datacenter where they see nothing is unknown to them.
        var scope = access.Scope(Capabilities.Infrastructure);
        if (!scope.TouchesDatacenter(datacenterId))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, datacenterId));
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);

        IReadOnlyList<GuestSummary> guests;
        IReadOnlyDictionary<int, ClientBackupDto> backups;
        try
        {
            guests = scope.Filter(await inventory.GetGuestsAsync(datacenter, ct));
            backups = guests.Count == 0 ? new Dictionary<int, ClientBackupDto>() : await state.GetBackupsAsync(datacenter, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Sauvegardes de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return new DatacenterBackupsDto { Error = ex.Message };
        }

        IReadOnlyList<PbsBackupFailureDto> failures;
        try
        {
            failures = guests.Count == 0 ? [] : await writers.GetVzdumpFailuresAsync(false, ct);
        }
        catch (ApiException ex)
        {
            // Without the failures, the column keeps the last backup of each VM.
            logger.LogInformation("Échecs vzdump illisibles : {Message}", ex.Message);
            failures = [];
        }

        var vmIds = guests.Where(g => !g.IsTemplate).OrderBy(g => g.VmId).Select(g => g.VmId);
        return new DatacenterBackupsDto
        {
            Guests = BackupStatusRules.Merge(vmIds, backups, failures.Where(f => string.Equals(f.DatacenterId, datacenterId, StringComparison.Ordinal))),
            // Only the PBS servers that are a VM among what the person sees: no server name beyond their scope.
            PbsNames = [.. BackupCoverageRules.PbsGuestNames((await pbsServers.GetAllAsync(ct)).Select(s => (s.Name, (string?)s.ApiUrl)))
                .Where(n => guests.Any(g => string.Equals(g.Name, n, StringComparison.OrdinalIgnoreCase)))],
            SkippedPrefixes = BackupCoverageRules.ParsePrefixes(settings.GetText(CouvertureSauvegardeSettings.SkippedPrefixes))
        };
    }
}
