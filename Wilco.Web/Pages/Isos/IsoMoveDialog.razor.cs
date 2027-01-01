using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Wilco.Services;
using Wilco.Shared.Components.Dialog;
using static Entities.Localization.Text;

namespace Wilco.Pages.Isos;

/// <summary>"Move to" window of the ISO page: plan computed by <see cref="IsoMoveRules" />, computed again by the API.</summary>
public sealed partial class IsoMoveDialog
{
    /// <summary>ISOs shown one by one in the list; the following ones on an "and N more" line.</summary>
    private const int MaxShown = 5;

    private DetailDialog? _Dialog;
    private OperationTargetCard? _Card;
    private IReadOnlyList<IsoFileDto> _Files = [];
    private bool _Copy;
    private string? _TargetKey;
    private string _Confirm = "";
    private bool _Ready;
    private bool _Busy;
    private ErrorDetail? _Failure;

    [Parameter]
    public IsoLibraryDto? Library { get; set; }

    [Parameter]
    public DatacenterDto? Datacenter { get; set; }

    /// <summary>Job started (the page is read again when it ends).</summary>
    [Parameter]
    public EventCallback OnStarted { get; set; }

    private int TotalIsos => Library?.Files.Select(f => f.VolId).Distinct().Count() ?? 0;

    private bool NeedsRetype => IsoMoveRules.NeedsRetype(_Files.Select(f => f.VolId).Distinct().Count(), TotalIsos);

    private string Title
    {
        get
        {
            var count = _Files.Select(f => f.VolId).Distinct().Count();
            return NeedsRetype
                ? _Copy ? T("Copier toutes les ISO") : T("Déplacer toutes les ISO")
                : _Copy ? T("Copier {0}@@ISO", Isos(count)) : T("Déplacer {0}@@ISO", Isos(count));
        }
    }

    private IReadOnlyList<IsoMoveTarget> Targets => Library is { } lib ? IsoMoveRules.Targets(lib.Storages) : [];

    private static string Key(IsoMoveTarget target) => target.Node is null ? target.Storage : $"{target.Storage}@{target.Node}";

    private IReadOnlyList<SelectOption<string>> TargetOptions =>
    [
        .. Targets.Select(t => new SelectOption<string>(Key(t), t.Storage)
        {
            Hint = (t.Shared ? T("partagé") : T("local à {0}", t.Node!)) + (t.Total > 0 ? " · " + T("{0} libres", DisplayFormat.Bytes(t.Free)) : ""),
            Icon = t.Shared ? "bi-hdd-network" : "bi-hdd"
        })
    ];

    private IsoMoveTarget? Target => Targets.FirstOrDefault(t => Key(t) == _TargetKey);

    private IsoMovePlan? Plan => Target is { } target && Library is { } lib
        ? IsoMoveRules.Plan(_Files, lib.Files, lib.Storages, target, _Copy, lib.MoveMarginPercent)
        : null;

    /// <summary>"1 ISO", "3 ISO" in French; "1 ISO", "3 ISOs" in English (and not "Move 1 ISOs").</summary>
    private static string Isos(int count) => Words.N(count, T("ISO"), T("ISO@@pluriel"));

    private bool Blocked(IsoMovePlan plan) =>
        plan.Running.Count == 0 || !plan.Fits || (NeedsRetype && !IsoMoveRules.Retyped(_Confirm, plan.Target));

    private string Summary(IsoMovePlan plan)
    {
        var left = plan.Steps.Count - plan.Running.Count;
        var runs = _Copy ? T("{0} à copier@@ISO", Isos(plan.Running.Count)) : T("{0} à déplacer@@ISO", Isos(plan.Running.Count));
        return left == 0 ? runs : T("{0}, {1} qui restent", runs, left);
    }

    private static string Why(IsoMoveStep step, IsoMoveTarget target) => step.Reason switch
    {
        IsoMoveReason.NameTaken => T("Existe déjà sur {0} : ignorée, jamais écrasée.", target.Storage),
        IsoMoveReason.SameStorage => T("Déjà sur {0} : ignorée.", target.Storage),
        IsoMoveReason.SameBatch => T("Même ISO déjà prévue depuis {0} : ignorée.", step.PlannedFrom),
        _ => step.File.SourceUrl is null
            ? T("Seulement sur {0}, adresse d'origine inconnue : impossible de la copier d'un nœud à l'autre ou de la retélécharger. Refusée.", step.File.Node)
            : T("Seulement sur {0} et sans somme sha256 gardée : rien ne prouverait la copie. Refusée en « Déplacer », possible en « Copier ».", step.File.Node)
    };

    /// <summary>Target node for the command to copy: its own for a local storage, otherwise the first one that sees it.</summary>
    private string ManualNode(IsoMoveTarget target) =>
        target.Node ?? Library?.Storages.Where(s => s.Storage == target.Storage).Select(s => s.Node).Order(StringComparer.Ordinal).FirstOrDefault() ?? "";

    private OperationTarget? CardTarget(IsoMovePlan plan) =>
        Datacenter is { } d
            ? new OperationTarget(new DatacenterRef(d.Id, d.Name, d.Protection), T("{0} vers {1}@@ISO", Isos(plan.Running.Count), plan.Target.Storage),
                Passkey: _Copy ? PasskeyPlan.ForAudit(AuditActions.IsoCopy) : PasskeyPlan.ForTool(ToolIds.IsoMove))
            : null;

    /// <summary>Opens the window for these ISO copies (a row of the page, or the selection); proposed target: a shared storage other than theirs.</summary>
    public async Task OpenAsync(IReadOnlyList<IsoFileDto> files)
    {
        _Busy = false;
        (_Files, _Copy, _Confirm, _Failure, _Ready) = (files, false, "", null, false);
        var from = files.Select(f => f.Storage).ToHashSet(StringComparer.Ordinal);
        _TargetKey = Targets.Where(t => !from.Contains(t.Storage)).OrderByDescending(t => t.Shared).ThenByDescending(t => t.Free).Select(Key).FirstOrDefault();
        StateHasChanged();
        if (_Dialog is not null)
            await _Dialog.ShowAsync();
        if (_Card is not null)
            await _Card.ResetAsync();
    }

    private async Task StartAsync()
    {
        if (_Busy)
            return;

        if (Plan is not { } plan || Datacenter is not { } d || Blocked(plan))
            return;
        _Busy = true;
        _Failure = null;
        var request = new IsoMoveRequest
        {
            Items = [.. _Files.Select(f => new IsoMoveItem(f.VolId, f.Node))], TargetStorage = plan.Target.Storage, TargetNode = plan.Target.Node, Copy = _Copy,
            Confirm = NeedsRetype ? _Confirm : null
        };
        var label = _Copy ? T("Copie de {0}@@ISO", Isos(plan.Running.Count)) : T("Déplacement de {0}@@ISO", Isos(plan.Running.Count));
        var job = await _Runner.RunValueInFormAsync(() => _Api.MoveIsosAsync(d.Id, request), label, T("Lancé : une ligne par ISO dans Tâches"), error => _Failure = error);
        _Busy = false;
        if (job is null)
            return;
        if (_Dialog is not null)
            await _Dialog.CloseAsync();
        await OnStarted.InvokeAsync();
    }
}
