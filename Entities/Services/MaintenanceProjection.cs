using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     What a node member sees of the maintenance of their node (pure core): preview, simulation, job, log and output, where the VMs
///     they do not see are counted ("3 other VMs") or masked ("another VM"), never named. Nothing is added, no target or
///     state changed: with an empty mask, each projection returns its input as is (the view of the whole datacenter).
/// </summary>
public static class MaintenanceProjection
{
    /// <summary>
    ///     Preview: their VMs only (the others counted), their nodes only in "Where the VMs go", masked texts; never the Proxmox token
    ///     account (<paramref name="account" />) nor the address of another node.
    /// </summary>
    public static MaintenancePreviewDto Preview(MaintenancePreviewDto preview, NodeMaintenanceLimit? limit, string? account = null)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (limit is null)
            return preview;
        var mask = limit.Mask;
        bool Shown(string node) => limit.Targets is not { } targets || targets.Contains(node) || node == preview.Node;
        return preview with
        {
            Guests = [.. preview.Guests.Where(g => !mask.Hides(g.VmId)).Select(g => g with
            {
                Reason = WithoutNodes(mask.TextOrNull(g.Reason), limit.Excluded), BlockerDetail = WithoutNodes(mask.TextOrNull(g.BlockerDetail), limit.Excluded)
            })],
            HiddenGuests = preview.HiddenGuests + preview.Guests.Count(g => mask.Hides(g.VmId)),
            HiddenMoving = preview.HiddenMoving + MaintenancePlanner.MovingCount([.. preview.Guests.Where(g => mask.Hides(g.VmId))]),
            // Those that remain, counted ("cannot migrate" chip, "To decide"), never named.
            HiddenStuck = preview.HiddenStuck + MaintenanceWizardStepRules.StuckRunning(preview with { Guests = [.. preview.Guests.Where(g => mask.Hides(g.VmId))], HiddenStuck = 0 }),
            PendingReturn = [.. preview.PendingReturn.Where(r => !mask.Hides(r.VmId)).Select(r => r with { Refusal = mask.TextOrNull(r.Refusal) })],
            HiddenReturns = preview.HiddenReturns + preview.PendingReturn.Count(r => mask.Hides(r.VmId)),
            StaleLocks = [.. preview.StaleLocks.Where(l => !mask.Hides(l.VmId))],
            ShutdownSuggestion = [.. preview.ShutdownSuggestion.Where(id => !mask.Hides(id))],
            Checks = [.. preview.Checks.Select(c => Check(c, mask))],
            Blocked = mask.TextOrNull(preview.Blocked),
            UpdateModes = [.. preview.UpdateModes.Select(m => account is { Length: > 0 } && m.Description.Contains(account, StringComparison.Ordinal)
                ? m with { Description = Messages.Maintenance_Mode_ConsoleRootOnlyMasked } : m)],
            EntryDoor = preview.EntryDoor is null ? null : preview.EntryDoor with { SuggestedUrl = null },
            Adjustments = [.. preview.Adjustments.Select(mask.Text)],
            Plan = [.. preview.Plan.Select(p => p with { Label = mask.Text(p.Label), Actions = [.. p.Actions.Select(mask.Text)] })],
            Targets = [.. preview.Targets.Where(t => Shown(t.Node)).Select(t => t with { IdleReason = mask.TextOrNull(t.IdleReason) })],
            ArrivalChoices = [.. preview.ArrivalChoices.Where(a => Shown(a.Node)).Select(a => a with { VmIds = [.. a.VmIds.Where(id => !mask.Hides(id))] })],
            // Cluster backups: their VMs and name are those of other people; the time chosen with "Later" is no longer checked against them.
            BackupJobs = mask.IsEmpty ? preview.BackupJobs : []
        };
    }

    /// <summary>Reason for a VM without the "nœud : …" reasons of nodes outside their groups: these are never named.</summary>
    public static string? WithoutNodes(string? text, IReadOnlyList<string> hidden)
    {
        ArgumentNullException.ThrowIfNull(hidden);
        if (text is null || hidden.Count == 0)
            return text;
        var prefixes = hidden.Select(n => Words.Labeled(n, "")).ToList();
        return string.Join(Words.Semicolon, text.Split(Words.Semicolon).Where(part => !prefixes.Any(p => part.StartsWith(p, StringComparison.Ordinal))));
    }

    /// <summary>
    ///     Evacuation reading of a node member: the reason of each VM without the nodes outside their groups, before being picked up by the
    ///     checks, the test and the MCP ("pve-demo3 : KVM indisponible" never said). Empty: null, the raw Proxmox reason takes over.
    /// </summary>
    public static ToolPreviewDto? Evacuation(ToolPreviewDto? evacuation, NodeMaintenanceLimit? limit)
    {
        if (evacuation is null || limit is not { Excluded.Count: > 0 })
            return evacuation;
        return evacuation with
        {
            Items = [.. evacuation.Items.Select(i => i with { Reason = WithoutNodes(i.Reason, limit.Excluded) is { Length: > 0 } reason ? reason : null })]
        };
    }

    /// <summary>Check: chips and "Why?" of their VMs only (the others counted), message masked.</summary>
    public static MaintenanceCheckDto Check(MaintenanceCheckDto check, GuestMask mask)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.IsEmpty)
            return check;
        return check with
        {
            Label = mask.Text(check.Label), Message = mask.Text(check.Message), Guests = Names(check.Guests, mask), Details = [.. check.Details.Where(d => !mask.Names(d))],
            Mentions = [.. check.Mentions.Where(m => !mask.HidesName(m))]
        };
    }

    /// <summary>Simulation ("Confirm"): like the preview checks.</summary>
    public static ClusterSimulationDto Simulation(ClusterSimulationDto simulation, GuestMask mask)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.IsEmpty)
            return simulation;
        return simulation with
        {
            Summary = mask.Text(simulation.Summary),
            Lines = [.. simulation.Lines.Select(l => l with
            {
                Label = mask.Text(l.Label), Reason = mask.Text(l.Reason), Guests = Names(l.Guests, mask), Details = [.. l.Details.Where(d => !mask.Names(d))]
            })]
        };
    }

    /// <summary>
    ///     Maintenance job (progress, bell, operation page): titles, messages, manual actions and waits masked; a step that
    ///     names a masked VM also loses its Proxmox task, its link and its output.
    /// </summary>
    public static JobDto Job(JobDto job, GuestMask mask)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.IsEmpty)
            return job;
        return job with
        {
            Title = mask.Text(job.Title), TitleTexts = mask.Texts(job.TitleTexts), ResumeRefused = mask.TextOrNull(job.ResumeRefused),
            Origin = job.Origin is { } origin && (mask.MentionsNumber(origin) || mask.Names(Uri.UnescapeDataString(origin))) ? null : job.Origin,
            Phases = [.. job.Phases.Select(p => p with
            {
                Label = mask.Text(p.Label), LabelTexts = mask.Texts(p.LabelTexts), Description = mask.TextOrNull(p.Description),
                DescriptionTexts = mask.Texts(p.DescriptionTexts), Message = mask.TextOrNull(p.Message), MessageTexts = mask.Texts(p.MessageTexts)
            })],
            Steps = [.. job.Steps.Select(s => Step(s, mask))]
        };
    }

    /// <summary>Masked step: does it name a masked VM (label, message, targeted VM)?</summary>
    public static bool Hides(JobStepDto step, GuestMask mask)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(mask);
        return !mask.IsEmpty && ((step.Guest is { } guest && mask.Hides(guest.VmId)) || mask.Names(step.Label) || (step.LabelTexts?.Values.Any(mask.Names) ?? false)
                                  || mask.Names(step.Message) || (step.MessageTexts?.Values.Any(mask.Names) ?? false));
    }

    private static JobStepDto Step(JobStepDto step, GuestMask mask)
    {
        var hidden = Hides(step, mask);
        return step with
        {
            Label = mask.Text(step.Label), LabelTexts = mask.Texts(step.LabelTexts), Message = mask.TextOrNull(step.Message), MessageTexts = mask.Texts(step.MessageTexts),
            Guest = hidden ? null : step.Guest, Upid = hidden ? null : step.Upid, ProgressUpid = hidden ? null : step.ProgressUpid, Link = hidden ? null : step.Link, HasOutput = !hidden && step.HasOutput,
            Manual = step.Manual is { } manual
                ? manual with
                {
                    Instruction = hidden ? mask.TextWithoutNumbers(manual.Instruction) : mask.Text(manual.Instruction),
                    Command = hidden ? null : mask.TextOrNull(manual.Command),
                    Context = hidden && manual.Context is { } context ? mask.TextWithoutNumbers(context) : mask.TextOrNull(manual.Context),
                    Choices = [.. manual.Choices.Select(c => c with { Label = mask.Text(c.Label), Hint = mask.TextOrNull(c.Hint) })]
                }
                : null,
            Watch = step.Watch is { } watch
                ? watch with
                {
                    Reason = mask.Text(watch.Reason), Measure = mask.Text(watch.Measure), StaleLock = watch.StaleLock is { } stale && mask.Hides(stale.VmId) ? null : watch.StaleLock
                }
                : null
        };
    }

    /// <summary>
    ///     Log of a job: each line masked; a line that named a masked VM, or of a masked step among <paramref name="steps" />, loses its Proxmox
    ///     task; the technical output of a masked step is not shown.
    /// </summary>
    public static JobJournalDto Journal(JobJournalDto journal, IReadOnlyList<JobStepDto> steps, GuestMask mask)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.IsEmpty)
            return journal;
        var hidden = steps.Where(s => Hides(s, mask)).Select(s => s.Index).ToHashSet();
        return journal with
        {
            Lines = [.. journal.Lines.Where(l => l.Kind != JobJournalKind.Output || !hidden.Contains(l.Step)).Select(l => l with
            {
                Text = hidden.Contains(l.Step) ? mask.TextWithoutNumbers(l.Text) : mask.Text(l.Text), StepLabel = mask.Text(l.StepLabel),
                Upid = hidden.Contains(l.Step) || mask.Names(l.Text) || mask.Names(l.StepLabel) ? null : l.Upid
            })]
        };
    }

    /// <summary>Technical output of a step: nothing for a masked step, otherwise each line masked.</summary>
    public static JobStepOutputDto Output(JobStepOutputDto output, GuestMask mask, bool hiddenStep)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.IsEmpty)
            return output;
        return output with { Lines = hiddenStep ? [] : [.. output.Lines.Select(mask.Text)] };
    }

    /// <summary>Names (chips): those of masked VMs replaced by a single count at the end of the list.</summary>
    private static IReadOnlyList<string> Names(IReadOnlyList<string> names, GuestMask mask)
    {
        var hidden = names.Count(n => mask.HidesName(n) || mask.Names(n));
        return hidden == 0 ? names : [.. names.Where(n => !mask.HidesName(n) && !mask.Names(n)), GuestMask.Others(hidden)];
    }
}
