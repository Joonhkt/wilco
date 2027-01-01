using System.Globalization;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     Docker actions of the Docker, host and stack pages: a confirmation (VM and datacenter in the target card, arming offered
///     if it is locked, name to retype to delete), then the job, tracked in the banner and the Operations button; a single toast per
///     action. Goes through <see cref="GuestActionRunner" />.
/// </summary>
internal sealed class DockerActionRunner(GuestActionRunner runner, IProxmoxApiClient api, IToastService toasts, IDialogService dialogs)
{
    /// <summary>Job started, or null (cancelled, refused: error toast). The end-of-job toast is the only one of the action.</summary>
    public Task<JobDto?> RunAsync(DockerHostDto host, DockerTargetKind kind, string name, DockerAction action, bool emptyStack = false)
    {
        var label = DockerRules.ActionLabel(action);
        var remove = action == DockerAction.Remove;
        return runner.RunJobAsync(
            new ConfirmDialogRequest(DockerRules.ConfirmTitle(name, action), DockerRules.ConfirmMessage(kind, name, action, emptyStack), label,
                Danger: remove || action is DockerAction.Stop or DockerAction.Kill, HeavyTargetName: remove ? name : null,
                Target: new OperationTarget(Datacenter(host), $"{host.VmName} · {name}", Passkey: PasskeyPlan.ForTool(ToolIds.Docker)),
                Icon: DockerRules.ActionIcon(action), Tone: ActionTones.Of(action)),
            // Delete: what the person typed (the API compares it with the name), never the expected name copied by default.
            () => api.RunDockerActionAsync(host.DatacenterId, host.VmId,
                new DockerActionRequest
                {
                    Kind = kind, Name = name, Action = action, Confirm = remove ? dialogs.Typed : null,
                    WithFolder = remove && kind == DockerTargetKind.Stack ? emptyStack : null
                }),
            $"{label} {name}");
    }

    /// <summary>"Roll back to the previous version": a confirmation (target, arming) that lists the images, then the job.</summary>
    public Task<JobDto?> RevertAsync(DockerHostDto host, string stack, DockerPreviousDto previous) =>
        runner.RunJobAsync(
            new ConfirmDialogRequest(Text.T("Revenir à la version d'avant de {0} ?", stack),
                Text.T("Remet les images d'avant la dernière mise à jour ({0}) et relance les services. Le fichier compose n'est pas modifié.",
                    ObjectList.Values(previous.Services.Select(s => s.Service))),
                Text.T("Revenir à la version d'avant"), Target: new OperationTarget(Datacenter(host), $"{host.VmName} · {stack}", Passkey: PasskeyPlan.ForTool(ToolIds.DockerRevert)), Icon: "bi-arrow-counterclockwise"),
            () => api.RevertDockerStackAsync(host.DatacenterId, host.VmId, stack), Text.T("Revenir à la version d'avant de {0}", stack));

    /// <summary>"Clean up": a confirmation (target, arming), then the job; untagged images and build cache, never the volumes.</summary>
    public Task<JobDto?> CleanAsync(DockerHostDto host) =>
        runner.RunJobAsync(
            new ConfirmDialogRequest(Text.T("Nettoyer {0} ?", host.VmName),
                Text.T("Supprime les images sans étiquette et le cache de build. Les conteneurs, les images utilisées et les volumes ne sont pas touchés."),
                Text.T("Nettoyer"), Target: new OperationTarget(Datacenter(host), host.VmName, Passkey: PasskeyPlan.ForTool(ToolIds.DockerClean)), Icon: "bi-trash3"),
            () => api.CleanDockerHostAsync(host.DatacenterId, host.VmId), Text.T("Nettoyer {0}", host.VmName));

    /// <summary>
    ///     Bulk action on checked containers: only those that lend themselves to it are sent (the confirmation names the others). A single window,
    ///     one card per host VM (datacenter, protection, arming) with its containers; only deleting asks to retype the count (the
    ///     name for a single container). Then one job per host (one read of the host, one step per
    ///     container) and a single summary toast.
    /// </summary>
    /// <param name="selected">Checked containers.</param>
    /// <param name="action">Action.</param>
    /// <param name="isShown">Row shown by the list (search, filters): the hidden checked ones are named in the window.</param>
    /// <returns>Number of containers targeted by a started job (0: nothing started).</returns>
    public async Task<int> RunBulkAsync(IReadOnlyList<DockerRow> selected, DockerAction action, Func<DockerRow, bool>? isShown = null)
    {
        if (Plan(selected, action, isShown) is not { } plan)
        {
            toasts.ShowWarning(Messages.Ui_Bulk_NothingToDo);
            return 0;
        }

        var label = DockerRules.ActionLabel(action);
        var confirm = new ConfirmDialogRequest(DockerRules.ConfirmTitle(plan.Scope, action), string.Join("\n\n", plan.Notes), label,
            Danger: action is DockerAction.Remove or DockerAction.Stop or DockerAction.Kill, HeavyTargetName: plan.Retype, Icon: DockerRules.ActionIcon(action),
            Targets: plan.Targets, Tone: ActionTones.Of(action));
        return (await runner.RunJobsAsync(confirm, plan.Calls, $"{label} {plan.Scope}"))?.Succeeded ?? 0;
    }

    /// <summary>
    ///     What a bulk action would run, without running anything (the inventory mixes it with the checked VMs in a single window): targeted
    ///     containers, confirmation notes, one card per host VM, one call per host; null if no checked container lends itself to it.
    /// </summary>
    public DockerBulkPlan? Plan(IReadOnlyList<DockerRow> selected, DockerAction action, Func<DockerRow, bool>? isShown = null)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var rows = DockerViewRules.Runnable(action, selected);
        if (rows.Count == 0)
            return null;

        var remove = action == DockerAction.Remove;
        var notes = new List<string>();
        if ((rows.Count == 1 || action is DockerAction.Kill or DockerAction.ForceRestart)
            && DockerRules.ConfirmMessage(DockerTargetKind.Container, rows[0].Container.Name, action) is { Length: > 0 } message)
            notes.Add(message);
        var leftOut = selected.Where(r => !rows.Contains(r)).Select(r => r.Container.Name).ToList();
        if (leftOut.Count > 0)
            notes.Add(string.Format(CultureInfo.CurrentCulture, Messages.Docker_Bulk_LeftOut, ObjectList.Block(InventoryBulkRules.Names(leftOut))));
        if (isShown is not null
            && DockerViewRules.HiddenTargets([.. InventoryBulkRules.Hidden(rows, isShown).Select(r => r.Container.Name)]) is { } hidden)
            notes.Add(hidden);

        var groups = DockerViewRules.GroupByHost(rows);
        var targets = groups
            .Select(g => g.Items.Count == 1
                ? new OperationTarget(Datacenter(g.Host), $"{g.Host.VmName} · {g.Items[0].Container.Name}", Passkey: PasskeyPlan.ForTool(ToolIds.Docker))
                : new OperationTarget(Datacenter(g.Host), $"{g.Host.VmName} · {Scope(g.Items.Count)}",
                    Detail: InventoryBulkRules.Names([.. g.Items.Select(r => r.Container.Name)], 3), Passkey: PasskeyPlan.ForTool(ToolIds.Docker)))
            .ToList();
        var scope = rows.Count == 1 ? rows[0].Container.Name : Scope(rows.Count);
        // Typing only for deletion (the name, or the count); elsewhere arming is enough, even in production.
        var retype = remove ? rows.Count == 1 ? rows[0].Container.Name : rows.Count.ToString(CultureInfo.InvariantCulture) : null;

        var calls = groups.Select(g =>
        {
            var names = g.Items.Select(r => r.Container.Name).ToList();
            // Delete: what the person typed (the name, or the count for several containers), read once the window is validated.
            return (g.Host.VmName, names.Count, (Func<Task<ApiResponse<JobDto>>>)(() => api.RunDockerActionAsync(g.Host.DatacenterId, g.Host.VmId,
                new DockerActionRequest
                {
                    Kind = DockerTargetKind.Container, Name = names[0], Names = names, Action = action,
                    Confirm = remove ? TypedFor(names) : null
                })));
        }).ToList();

        // Several hosts: the correct input (the total count) counts for each one, which then receives its name or its count; wrong, it is sent
        // as is and the API refuses it.
        string TypedFor(IReadOnlyList<string> names)
        {
            var typed = dialogs.Typed;
            if (groups.Count == 1 || !string.Equals(typed, retype, StringComparison.Ordinal))
                return typed;
            return names.Count == 1 ? names[0] : names.Count.ToString(CultureInfo.InvariantCulture);
        }

        return new DockerBulkPlan(rows, notes, targets, calls, scope, retype);
    }

    private static DatacenterRef Datacenter(DockerHostDto host) => new(host.DatacenterId, host.DatacenterName, host.Protection);

    private static string Scope(int count) => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Bulk_Scope, count);
}

/// <summary>Docker bulk action ready to go: targeted containers, notes and cards of the confirmation, one call per host.</summary>
internal sealed record DockerBulkPlan(
    IReadOnlyList<DockerRow> Rows,
    IReadOnlyList<string> Notes,
    IReadOnlyList<OperationTarget> Targets,
    IReadOnlyList<(string Name, int Count, Func<Task<ApiResponse<JobDto>>> Call)> Calls,
    string Scope,
    string? Retype);
