using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Disk space of a Docker host and "Clean up": untagged images and build cache, never the volumes.</summary>
internal sealed partial class DockerService
{
    public async Task<DockerDiskDto> DiskAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var (_, row, vm) = await HostAsync(datacenterId, vmId, ct);
        if (await FromModuleAsync(row, null, module => module.DiskAsync(ct), ct) is var (read, error))
            return read ?? new DockerDiskDto { Error = error };
        var run = await ExecuteAsync(row, vm, DockerCommands.DiskUsage(), null, null, ct);
        if (run.Error is not null)
            return new DockerDiskDto { Error = run.Error };
        return DockerOutput.Disk(run.Output) ?? new DockerDiskDto { Error = F(Messages.Docker_FilesUnreadable, vm) };
    }

    public async Task<JobDto> CleanAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        var title = F(Messages.Docker_Job_Clean, vm);
        var ready = await ReadyAsync(datacenter, row, vm, title, AuditActions.DockerClean, RecordUse.Change, user, module => [module.Clean()], ct);
        var command = DockerCommands.Prune();
        var repair = await RepairForAsync(datacenter, row, user, ct);
        var step = new JobStep(title, async (context, token) =>
        {
            string? failure = F(Messages.Docker_Interrupted, title);
            long? freed = null;
            try
            {
                var (run, bounded) = await BoundedAsync(datacenter, row, vm, command, ready?.Orders[0], title, user, context, token, repair);
                failure = bounded;
                freed = run is null ? null : DockerOutput.Reclaimed(run.Output);
            }
            finally
            {
                var what = freed is { } bytes ? AuditDetail.Of(nameof(Messages.Docker_Audit_CleanFreed), vm, DisplayFormat.DecimalBytes(bytes))
                    : AuditDetail.Of(nameof(Messages.Docker_Audit_Clean), vm);
                await audit.LogAsync(user, AuditActions.DockerClean, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
                    new AuditContext { EntityName = vm, Datacenter = datacenter, Success = failure is null,
                        Detail = failure is null ? what : AuditDetail.Failure(what, failure) });
            }

            if (failure is not null)
                throw ApiException.InvalidState(failure);
            // The freed space shows in the result.
            await context.ReportAsync(freed is { } done ? F(Messages.Docker_Step_CleanFreed, DisplayFormat.DecimalBytes(done)) : Messages.Docker_Step_Clean);
            return null;
        });
        return await StartJobAsync(ToolIds.DockerClean, title, datacenter, vmId, user, [step], ready?.IsSigned == true);
    }
}
