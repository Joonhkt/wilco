using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.LinkedModules;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Save and apply" and "compose changed": the API keeps the applied compose.yaml of each stack and,
///     at each read, compares it (SHA-256) with the file in place.
/// </summary>
internal sealed partial class DockerService
{
    /// <summary>
    ///     Checked by docker compose config and saved (refused: nothing is saved or applied, as with "Save"), then a job:
    ///     images pulled, changed services restarted; the applied compose is kept at the end.
    /// </summary>
    public async Task<JobDto> ApplyAsync(string datacenterId, int vmId, string stack, DockerStackFilesRequest request, AppUser user, CancellationToken ct)
    {
        var saved = await SaveFilesAsync(datacenterId, vmId, stack, request, user, true, ct);
        var (datacenter, row, vm) = await HostAsync(datacenterId, vmId, ct);
        EnsureWritable(row, vm);
        var target = await EditableStackAsync(row, vm, stack, user, ct);
        // A module refuses to start a stack that runs: an update applies the files either way.
        var ready = await modules.ToChangeAsync(user, row, RecordUse.Root, ct) is not { } module ? null
            : await modules.ReadyAsync(user, row, [module.Pull(target.Name), module.Action(DockerTargetKind.Stack, target.Name, DockerAction.Update, false)], ct);
        var (pull, up) = DockerCommands.Apply(target);
        JobStep[] steps =
        [
            Step(datacenter, row, vm, DockerTargetKind.Stack, target.Name, DockerAction.Update, pull, user, order: ready?.Orders[0]) with
            {
                Label = F(Messages.Docker_Step_Pull, target.Name)
            },
            Step(datacenter, row, vm, DockerTargetKind.Stack, target.Name, DockerAction.Start, up, user, order: ready?.Orders[1]) with
            {
                Label = F(Messages.Docker_Step_Up, target.Name), OnSuccess = token => KeepAppliedAsync(row, target, saved.Compose, user.Email, token)
            }
        ];
        return await jobs.StartAsync(ToolIds.ComposeApply, F(Messages.Docker_Job_Apply, target.Name, vm), datacenter, user, steps, 1,
            DockerRules.HostUrl(datacenter.Id, vmId));
    }

    /// <summary>Applied compose.yaml of a stack, kept by the API; empty if it has never been seen.</summary>
    public async Task<DockerAppliedDto> GetAppliedAsync(string datacenterId, int vmId, string stack, AppUser user, CancellationToken ct)
    {
        var (_, row, _) = await HostAsync(datacenterId, vmId, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var kept = await db.DockerComposes.AsNoTracking()
            .FirstOrDefaultAsync(c => c.DatacenterId == row.DatacenterId && c.VmId == vmId && c.Stack == stack, ct);
        if (kept is null)
            return new DockerAppliedDto();
        var compose = kept.Compose;
        // What is hidden in the files is hidden here too.
        if (IsHidden(user, row) && await modules.ToChangeAsync(user, row, RecordUse.Root, ct) is { } module)
        {
            if ((await module.ShownFilesAsync(stack, ct)).Applied is not { } shown)
                return new DockerAppliedDto();
            compose = shown;
        }

        return new DockerAppliedDto { Compose = compose, AppliedAt = kept.AppliedAt, AppliedBy = kept.AppliedBy };
    }

    /// <summary>Are the secrets of the files that a module gives hidden: from an API key, and from anyone on a host connected for reading?</summary>
    private static bool IsHidden(AppUser user, DockerHostRow row) => user.TokenId is not null || row.Access == DockerAccessLevel.Read;

    /// <summary>The compose that the module of the host applied last, when it is not the one kept here.</summary>
    private async Task RefreshKeptAsync(DockerHostRow row, DockerStackDto stack, string applied, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var hash = DockerComposeRules.Hash(applied);
        if (!await db.DockerComposes.AnyAsync(c => c.DatacenterId == row.DatacenterId && c.VmId == row.VmId && c.Stack == stack.Name && c.Hash == hash, ct))
            await KeepAppliedAsync(row, stack, applied, "", ct);
    }

    /// <summary>Keeps the applied compose of a stack (replaces the previous one); empty <paramref name="by" />: read on the host the first time.</summary>
    private async Task KeepAppliedAsync(DockerHostRow row, DockerStackDto stack, string compose, string by, CancellationToken ct, bool onlyIfNew = false)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var kept = await db.DockerComposes.FirstOrDefaultAsync(c => c.DatacenterId == row.DatacenterId && c.VmId == row.VmId && c.Stack == stack.Name, ct);
        if (kept is not null && onlyIfNew)
            return;
        if (kept is null)
        {
            kept = new DockerComposeRow { DatacenterId = row.DatacenterId, VmId = row.VmId, Stack = stack.Name, ComposeFile = stack.ComposeFile, Compose = "", Hash = "" };
            db.DockerComposes.Add(kept);
        }

        (kept.ComposeFile, kept.Compose, kept.Hash, kept.AppliedAt, kept.AppliedBy) = (stack.ComposeFile, compose, DockerComposeRules.Hash(compose), time.GetUtcNow(), by);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        // Two first reads at the same time: the first one kept is enough.
        catch (DbUpdateException) when (onlyIfNew)
        {
        }
    }

    /// <summary>After a successful "Update": the compose.yaml in place becomes the applied compose. Unreadable: the old one is kept.</summary>
    private async Task RefreshAppliedAsync(DockerHostRow row, string vm, DockerStackDto stack, AppUser user, CancellationToken ct)
    {
        if (!stack.Editable)
            return;
        var run = await ExecuteAsync(row, vm, DockerCommands.ReadFiles(stack), null, null, ct, asker: user);
        if (run.Error is null && DockerOutput.Files(run.Output, stack.ComposeFile) is { } files)
            await KeepAppliedAsync(row, stack, files.Compose, user.Email, ct);
    }

    /// <summary>Stack deleted: the applied compose and the previous images kept under its name are removed.</summary>
    private async Task ForgetStackAsync(DockerHostRow row, string stack, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.DockerComposes.Where(c => c.DatacenterId == row.DatacenterId && c.VmId == row.VmId && c.Stack == stack).ExecuteDeleteAsync(ct);
        await db.DockerPreviousImages.Where(p => p.DatacenterId == row.DatacenterId && p.VmId == row.VmId && p.Stack == stack).ExecuteDeleteAsync(ct);
    }

    /// <summary>Read stacks whose file in place differs from the kept applied compose: "compose changed".</summary>
    private async Task<IReadOnlyList<DockerStackDto>> MarkChangedAsync(DockerHostRow row, IReadOnlyList<DockerStackDto> stacks, IReadOnlyDictionary<string, string> sums,
        CancellationToken ct)
    {
        if (sums.Count == 0 || stacks.Count == 0)
            return stacks;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var kept = await db.DockerComposes.AsNoTracking().Where(c => c.DatacenterId == row.DatacenterId && c.VmId == row.VmId)
            .ToDictionaryAsync(c => c.Stack, c => c.Hash, StringComparer.Ordinal, ct);
        return kept.Count == 0 ? stacks : [.. stacks.Select(s => s with { ComposeChanged = DockerComposeRules.Changed(s, sums, kept.GetValueOrDefault(s.Name)) })];
    }
}
