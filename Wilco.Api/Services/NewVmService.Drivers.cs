using System.Diagnostics;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

internal sealed partial class NewVmService
{
    /// <summary>
    ///     First step of a Windows VM without VirtIO drivers on its node: the official ISO downloaded by the node
    ///     (download-url) to its ISO storage; arming veto, audit (ISO upload), task awaited by the job.
    /// </summary>
    private JobStep DriversStep(DatacenterRecord datacenter, string node, DriversDownload drivers, AppUser user) =>
        new(F(Messages.NewVm_Step_Drivers, drivers.FileName, drivers.Storage), token => DownloadDriversAsync(datacenter, node, drivers, user, token)) { Guard = true };

    private async Task<string?> DownloadDriversAsync(DatacenterRecord datacenter, string node, DriversDownload drivers, AppUser user, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = drivers.FileName, Datacenter = datacenter, Detail = $"{IsoRules.ForAudit(drivers.Url)} → {drivers.Storage} ({node})" };
        try
        {
            var upid = await clients.CreateWriter(datacenter, user).PostAsync($"nodes/{Uri.EscapeDataString(node)}/storage/{Uri.EscapeDataString(drivers.Storage)}/download-url",
                [new("content", "iso"), new("filename", drivers.FileName), new("url", drivers.Url)], ct);
            await audit.LogAsync(user, AuditActions.IsoUpload, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            // Followed: the job waits for its end (the VM mounts the ISO afterwards), the banner shows it.
            if (upid is not null && upid.StartsWith("UPID:", StringComparison.Ordinal))
                await tracker.TrackAsync(datacenter, upid, F(Messages.NewVm_Step_Drivers, drivers.FileName, drivers.Storage), user);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.IsoUpload, AuditEntityTypes.Datacenter, datacenter.Id,
                context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }
}
