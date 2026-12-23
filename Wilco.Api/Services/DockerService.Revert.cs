using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Roll back to the previous version": before each "Update" of a stack, the images in use are recorded (only one
///     generation kept, per service); rolling back pins them through a temporary compose override and restarts the services.
/// </summary>
internal sealed partial class DockerService
{
    /// <summary>Images from before the last update of a stack; empty if nothing is kept.</summary>
    public async Task<DockerPreviousDto> GetPreviousAsync(string datacenterId, int vmId, string stack, CancellationToken ct)
    {
        if (DockerValidator.Stack(stack) is { } invalid)
            throw ApiException.Validation(invalid);
        var (_, row, _) = await HostAsync(datacenterId, vmId, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var kept = await db.DockerPreviousImages.AsNoTracking()
            .Where(p => p.DatacenterId == row.DatacenterId && p.VmId == vmId && p.Stack == stack).OrderBy(p => p.Service).ToListAsync(ct);
        return kept.Count == 0
            ? new DockerPreviousDto()
            : new DockerPreviousDto
            {
                SavedAt = kept[0].SavedAt, SavedBy = kept[0].SavedBy,
                Services = [.. kept.Select(p => new DockerPreviousServiceDto { Service = p.Service, Image = p.Image, Id = DockerRevertRules.Short(p.Digest.Length > 0 ? p.Digest : p.ImageId) })]
            };
    }

    /// <summary>
    ///     First step of "Update" of a stack: reads the images in use (kept in memory in <paramref name="before" />, nothing
    ///     is written yet). Unreadable: the step fails and nothing is pulled.
    /// </summary>
    private JobStep SnapshotStep(DockerHostRow row, string vm, DockerStackDto stack, List<DockerPreviousImage> before) =>
        new(F(Messages.Docker_Step_Snapshot, stack.Name), async (context, token) =>
        {
            var run = await ExecuteAsync(row, vm, DockerCommands.Snapshot(stack), null, null, token);
            if (run.Error is not null)
                throw ApiException.InvalidState(run.Error);
            before.Clear();
            before.AddRange(DockerRevertRules.Parse(run.Output));
            await context.ReportAsync(F(Messages.Docker_Step_SnapshotDone, before.Count));
            return null;
        });

    /// <summary>
    ///     Last step of "Update" of a stack (so successful): re-reads the images; if one has really changed, the previous images
    ///     replace the old record (a single generation per service). Nothing changed: the previous record stays, rolling back still leads there.
    ///     No container before: the old record is removed (nothing to restore).
    /// </summary>
    private JobStep KeepPreviousStep(DockerHostRow row, string vm, DockerStackDto stack, List<DockerPreviousImage> before, AppUser user) =>
        new(F(Messages.Docker_Step_Keep, stack.Name), async (context, token) =>
        {
            var run = await ExecuteAsync(row, vm, DockerCommands.Snapshot(stack), null, null, token);
            if (run.Error is not null)
                throw ApiException.InvalidState(run.Error);
            if (before.Count > 0 && !DockerRevertRules.Changed(before, DockerRevertRules.Parse(run.Output)))
            {
                await context.ReportAsync(F(Messages.Docker_Step_KeepUnchanged));
                return null;
            }

            await using var db = await contexts.CreateDbContextAsync(token);
            await db.DockerPreviousImages.Where(p => p.DatacenterId == row.DatacenterId && p.VmId == row.VmId && p.Stack == stack.Name).ExecuteDeleteAsync(token);
            var now = time.GetUtcNow();
            db.DockerPreviousImages.AddRange(before.Select(i => new DockerPreviousImageRow
            {
                DatacenterId = row.DatacenterId, VmId = row.VmId, Stack = stack.Name, Service = i.Service, Image = i.Image, ImageId = i.Id, Digest = i.Digest,
                SavedAt = now, SavedBy = user.Email
            }));
            await db.SaveChangesAsync(token);
            await context.ReportAsync(F(Messages.Docker_Step_KeepDone, before.Count));
            return null;
        });

    /// <summary>
    ///     "Roll back to the previous version": the images recorded before the last update are pinned, the services restarted; a job,
    ///     arming, audit. Once restored, they are no longer kept (a single rollback).
    /// </summary>
    public async Task<JobDto> RevertAsync(string datacenterId, int vmId, string stack, AppUser user, CancellationToken ct)
    {
        if (DockerValidator.Stack(stack) is { } invalid)
            throw ApiException.Validation(invalid);
        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var previous = (await db.DockerPreviousImages.AsNoTracking().Where(p => p.DatacenterId == row.DatacenterId && p.VmId == vmId && p.Stack == stack).ToListAsync(ct))
            .Select(p => new DockerPreviousImage(p.Service, p.Image, p.ImageId, p.Digest)).ToList();
        if (previous.Count == 0)
            throw ApiException.InvalidState(F(Messages.Docker_NoPrevious, stack));
        var (_, stacks, error) = await ReadHostAsync(row, vm, false, ct, repair: await RepairForAsync(datacenter, row, user, ct));
        if (error is not null)
            throw ApiException.InvalidState(error);
        var target = stacks.FirstOrDefault(s => s.Name == stack) ?? throw ApiException.NotFound(F(Messages.Docker_StackUnknown, stack));
        if (!target.Runnable)
            throw ApiException.InvalidState(F(Messages.Docker_StackNoDirectory, Messages.Docker_Action_Update, stack));
        var title = F(Messages.Docker_Job_Revert, stack, vm);
        await EnsureArmedAsync(datacenter, row, vm, title, AuditActions.DockerRevert, user, ct);
        var command = DockerCommands.Revert(target, previous);
        var step = new JobStep(title, async (context, token) =>
        {
            string? failure = F(Messages.Docker_Interrupted, title);
            try
            {
                failure = (await BoundedAsync(row, vm, command, title, context.AppendOutputAsync, token)).Failure;
            }
            finally
            {
                ForgetRead((row.DatacenterId, vmId));
                var what = AuditDetail.Of(nameof(Messages.Docker_Audit_Revert), stack, vm, previous.Count);
                await audit.LogAsync(user, AuditActions.DockerRevert, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
                    new AuditContext { EntityName = vm, Datacenter = datacenter, Success = failure is null, Detail = failure is null ? what : AuditDetail.Failure(what, failure) });
            }

            if (failure is not null)
                throw ApiException.InvalidState(failure);
            await using var forget = await contexts.CreateDbContextAsync(token);
            await forget.DockerPreviousImages.Where(p => p.DatacenterId == row.DatacenterId && p.VmId == vmId && p.Stack == stack).ExecuteDeleteAsync(token);
            await context.ReportAsync(F(Messages.Docker_Step_Revert, stack));
            return null;
        });
        return await jobs.StartAsync(ToolIds.DockerRevert, title, datacenter, user, [step], 1, DockerRules.HostUrl(datacenter.Id, vmId));
    }
}
