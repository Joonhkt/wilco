using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components.Dialog;
using static Entities.Localization.Text;

namespace Wilco.Pages.Isos;

/// <summary>"Prepare a ready-to-use template" wizard: entry points ISO and images › Templates and VM page › More.</summary>
public sealed partial class ReadyTemplateDialog
{
    private DetailDialog? _Dialog;
    private OperationTargetCard? _TargetCard;
    private DatacenterRef? _Datacenter;
    private ReadyTemplateOptionsDto? _Options;
    private ReadyTemplateReviewDto? _Review;
    private JobDto? _Job;
    private ReadyTemplateSource _Source;
    private string _Image = "";
    private int _SourceVm;
    private bool _Copy = true;
    private string _Confirm = "";
    private string _Iso = "";
    private int _Edition = 1;
    private string _Password = "";
    private string _Key = "";

    /// <summary>Window closed (Cancel, cross, Esc): typed administrator password and product key forgotten.</summary>
    private void ForgetSecrets() => (_Password, _Key) = ("", "");
    private bool _NoAgent;
    private string _Node = "";
    private string _Storage = "";
    private string _Name = "";

    /// <summary>Name that the wizard itself put in the field (that of the last review); null if the user typed it: only the proposed one is cleared when the source changes.</summary>
    private string? _ProposedName;
    private int _VmId;
    private int _Step = 1;
    private bool _Ready;
    private bool _Busy;
    private string _UndoConfirm = "";
    private bool _Undone;
    private string? _SshKey;
    private bool _KeyOpen;
    private IReadOnlyList<SelectOption<string>> _KeyOptions = [];

    // Each opening takes a number: what was asked for the previous one is dropped.
    private readonly RequestSequence _Openings = new();
    private readonly RequestSequence _Reviews = new();

    /// <summary>Opens the wizard: from Templates (source to choose) or from a VM (<paramref name="vmId" />, opened at step ②).</summary>
    public async Task OpenAsync(DatacenterRef datacenter, int? vmId = null)
    {
        var opening = _Openings.Next();
        _Busy = false;
        _Datacenter = datacenter;
        (_Options, _Review, _Job, _Step, _Name, _Confirm, _Password, _Key, _NoAgent, _Copy) = (null, null, null, 1, "", "", "", "", false, true);
        _ProposedName = null;
        _Source = vmId is null ? ReadyTemplateSource.CloudImage : ReadyTemplateSource.Vm;
        if (_Dialog is not null)
            await _Dialog.ShowAsync();
        var response = await _Api.GetReadyTemplateOptionsAsync(datacenter.Id);
        if (!_Openings.IsCurrent(opening))
            return;
        if (response.Data is not { } options)
        {
            // Refusal (account limited to its groups, API): said in a toast, the window does not stay on "Reading the choices".
            _Toasts.ShowError(response.Error?.Message ?? T("Choix illisibles"));
            if (_Dialog is not null)
                await _Dialog.CloseAsync();
            return;
        }

        _Options = options;
        _VmId = options.NextVmId;
        (_UndoConfirm, _Undone, _KeyOpen) = ("", false, false);
        await LoadKeysAsync();
        if (!_Openings.IsCurrent(opening))
            return;
        _Image = ReadyTemplateRules.DefaultImage(options.Images)?.Id ?? "";
        _Node = options.Nodes.FirstOrDefault(n => n.Recommended)?.Name ?? (options.Nodes is [var firstNode, ..] ? firstNode.Name : "");
        // The source VM before the storage: the latter is chosen among those of the VM's node.
        _SourceVm = vmId ?? (options.Vms is [var firstVm, ..] ? firstVm.VmId : 0);
        _Storage = FirstStorage();
        _Iso = options.WindowsIsos is [var firstIso, ..] ? firstIso : "";
        if (_TargetCard is not null)
            await _TargetCard.ResetAsync();
        if (vmId is not null)
            await NextFromSourceAsync();
        StateHasChanged();
    }

    private string Subtitle => _Source switch
    {
        ReadyTemplateSource.Vm when SourceVm is { } vm => _Copy ? T("VM {0} (n° {1})", vm.Name, vm.VmId) : T("VM {0} (n° {1}), sans copie", vm.Name, vm.VmId),
        ReadyTemplateSource.WindowsIso => T("ISO {0}", IsoName(_Iso)),
        _ => _Options?.Images.FirstOrDefault(i => i.Id == _Image) is { } image ? T("Image {0}", image.Label) : ""
    };

    private static IReadOnlyList<(int, string)> StepLabels => [(1, T("Source")), (2, T("Contrôles")), (3, T("Ce que {app} fait")), (4, T("Lancement"))];

    private ReadyVmDto? SourceVm => _Options?.Vms.FirstOrDefault(v => v.VmId == _SourceVm);

    private IReadOnlyList<SelectOption<int>> VmOptions =>
    [
        .. (_Options?.Vms ?? []).Select(v => new SelectOption<int>(v.VmId,
            T("{0} · n° {1} · {2} · {3} · {4}", v.Name, v.VmId, v.Node, v.Windows ? "Windows" : "Linux", v.Running ? T("en marche") : T("arrêtée"))))
    ];

    private IReadOnlyList<SelectOption<string>> NodeOptions => [.. (_Options?.Nodes ?? []).Select(n => new SelectOption<string>(n.Name, n.Recommended ? T("{0} · conseillé", n.Name) : n.Name))];

    private IReadOnlyList<SelectOption<string>> StorageOptions =>
    [
        .. (_Options?.Storages ?? []).Where(s => s.Node == (_Source == ReadyTemplateSource.Vm ? SourceVm?.Node : _Node))
            .Select(s => new SelectOption<string>(s.Storage, T("{0} · {1} libres", s.Storage, DisplayFormat.Bytes(s.Total - s.Used))))
    ];

    private IReadOnlyList<SelectOption<string>> IsoOptions => [.. (_Options?.WindowsIsos ?? []).Select(i => new SelectOption<string>(i, IsoName(i)))];

    private static IReadOnlyList<SelectOption<int>> EditionOptions =>
    [
        new(1, T("Standard, sans bureau")), new(2, T("Standard, expérience de bureau")), new(3, T("Datacenter, sans bureau")),
        new(4, T("Datacenter, expérience de bureau"))
    ];

    private bool CanReview => _Source switch
    {
        ReadyTemplateSource.CloudImage => _Image.Length > 0 && _Node.Length > 0 && _Storage.Length > 0,
        ReadyTemplateSource.Vm => SourceVm is not null && (_Copy ? _Storage.Length > 0 : _Confirm.Trim() == SourceVm.Name),
        _ => _Iso.Length > 0 && _Node.Length > 0 && _Storage.Length > 0 && ReadyTemplateRules.StrongPassword(_Password) && ReadyTemplateRules.ValidProductKey(_Key)
    };

    private OperationTarget? Target =>
        _Datacenter is { } d ? new OperationTarget(d, T("Modèle {0}", _Review?.Name ?? (_Name.Length > 0 ? _Name : "tpl-")),
            Passkey: PasskeyPlan.ForReadyTemplate(_Source == ReadyTemplateSource.Vm && !_Copy ? _SourceVm : null, Undoing ? _Review?.VmId : null)) : null;

    private JobStepDto? FailedStep => _Job?.Steps.OrderBy(s => s.Index).FirstOrDefault(s => s.State == JobState.Error);

    private ReadyTemplateRequest Request() => new()
    {
        Source = _Source, Image = _Image, SourceVmId = _SourceVm, Copy = _Copy, ConfirmName = _Confirm, WindowsIso = _Iso, WindowsEdition = _Edition,
        AdminPassword = _Source == ReadyTemplateSource.WindowsIso ? _Password : null, ProductKey = _Key, NoAgent = _NoAgent,
        Node = _Source == ReadyTemplateSource.Vm ? SourceVm?.Node ?? "" : _Node, Storage = _Storage, VmId = _VmId, Name = _Name.Trim(),
        SshKey = _SshKey
    };

    // Public keys offered: the team's (default key first), then mine; no private key is read.
    private async Task LoadKeysAsync()
    {
        var team = (await _Api.GetCloudInitKeysAsync()).Data ?? [];
        var mine = (await _Api.GetMySshKeysAsync()).Data ?? [];
        _KeyOptions =
        [
            .. team.OrderByDescending(k => k.Default).Select(k => new SelectOption<string>(k.Line, T("{0} · {1}", k.Type, k.Name))),
            .. mine.Where(m => team.All(t => t.Line != m.Line)).Select(m => new SelectOption<string>(m.Line, T("{0} · {1} (la mienne)", m.Type, m.Name))),
            new SelectOption<string>("", T("Aucune"))
        ];
        _SshKey = ReadyTemplateRules.DefaultKey(team.Select(t => (t.Line, t.Default)), mine.Select(m => m.Line));
    }

    private string KeyLabel => _KeyOptions.FirstOrDefault(o => o.Value == (_SshKey ?? ""))?.Label ?? T("Aucune");

    private async Task PickKeyAsync(string line)
    {
        _SshKey = line.Length == 0 ? null : line;
        _KeyOpen = false;
        await ReviewAsync();
    }

    /// <summary>"Undo": only after a failure, for a copy made by the wizard (not deleted yet).</summary>
    private bool CanUndo => !_Undone && _Source == ReadyTemplateSource.Vm && _Copy && _Job is { IsFinished: true } job && job.State != JobState.Ok
                            && job.Tool == ToolIds.ReadyTemplate && _Review is not null;

    /// <summary>Name of the copy retyped: "Undo" is the next action, no longer "Retry".</summary>
    private bool Undoing => CanUndo && _UndoConfirm.Trim() == _Review?.Name;

    private async Task UndoAsync()
    {
        if (_Busy)
            return;

        if (_Datacenter is null || _Review is null)
            return;
        _Busy = true;
        var job = await _Runner.RunClientInFormAsync(() => _Api.UndoReadyTemplateAsync(_Datacenter.Id,
            new ReadyTemplateUndoRequest { VmId = _Review.VmId, ConfirmName = _UndoConfirm }), T("Défaire — {0}", _Review.Name));
        _Busy = false;
        if (job is null)
            return;
        (_Job, _Undone) = (job, true);
    }

    private RenderFragment SourceCard(ReadyTemplateSource source, string icon, string title, string hint) => builder =>
    {
        builder.OpenElement(0, "button");
        builder.AddAttribute(1, "type", "button");
        builder.AddAttribute(2, "role", "radio");
        builder.AddAttribute(3, "aria-checked", _Source == source ? "true" : "false");
        builder.AddAttribute(4, "class", _Source == source ? "rtd-source rtd-picked" : "rtd-source");
        builder.AddAttribute(5, "onclick", EventCallback.Factory.Create(this, () => PickSource(source)));
        builder.OpenElement(6, "i");
        builder.AddAttribute(7, "class", $"bi {icon}");
        builder.AddAttribute(8, "aria-hidden", "true");
        builder.CloseElement();
        builder.OpenElement(9, "strong");
        builder.AddContent(10, title);
        builder.CloseElement();
        builder.OpenElement(11, "small");
        builder.AddContent(12, hint);
        builder.CloseElement();
        builder.CloseElement();
    };

    private void PickSource(ReadyTemplateSource source)
    {
        _Source = source;
        _Name = ReadyTemplateRules.ClearProposedName(_Name, _ProposedName);
        _ProposedName = null;
        _Review = null;
        _Storage = FirstStorage();
    }

    private void PickImage(ReadyImageDto image)
    {
        _Image = image.Id;
        _Name = ReadyTemplateRules.ClearProposedName(_Name, _ProposedName);
        _ProposedName = null;
        _Review = null;
    }

    private void PickVm(int vmId)
    {
        _SourceVm = vmId;
        _Name = ReadyTemplateRules.ClearProposedName(_Name, _ProposedName);
        _ProposedName = null;
        _Review = null;
        _Confirm = "";
        _Storage = FirstStorage();
    }

    /// <summary>Node chosen: the disk storage stays if it is also on this node, otherwise the first of its list.</summary>
    private void SelectNode(string node)
    {
        _Node = node;
        _Review = null;
        _Storage = ReadyTemplateRules.PickStorage(StorageOptions.Select(o => o.Value), _Storage);
    }

    private async Task NextFromSourceAsync()
    {
        if (await ReviewAsync() && _Review is not null)
            _Step = 2;
    }

    /// <summary>Reads the checks of the current choices; false if the choices or the window have changed meanwhile (answer dropped).</summary>
    private async Task<bool> ReviewAsync()
    {
        if (_Datacenter is null)
            return false;
        _Busy = true;
        var (opening, reading, request) = (_Openings.Current, _Reviews.Next(), Request());
        var response = await _Api.ReviewReadyTemplateAsync(_Datacenter.Id, request);
        if (!_Openings.IsCurrent(opening) || !_Reviews.IsCurrent(reading))
            return false;
        _Busy = false;
        if (request != Request())
            return false;
        if (response.Data is { } review)
        {
            _Review = review;
            if (_Name.Length == 0)
            {
                _Name = review.Name;
                _ProposedName = review.Name;
            }
        }
        else
            _Toasts.ShowError(response.Error?.Message ?? T("Contrôles illisibles"));
        return true;
    }

    /// <summary>Storage where "Allow snippets" would add them for the chosen node (null: nothing to offer).</summary>
    private string? SnippetFix => _Options?.SnippetFixes.GetValueOrDefault(_Node);

    // "Allow snippets": storage write through the window (target and arming of the card), choices read again, then checks run again.
    private async Task AllowSnippetsAsync()
    {
        if (_Busy)
            return;

        if (_Datacenter is null)
            return;
        _Busy = true;
        var options = await _Runner.RunClientInFormAsync(() => _Api.AllowReadySnippetsAsync(_Datacenter.Id, new ReadySnippetsRequest { Node = _Node }),
            T("Snippets autorisés — {0}", _Node));
        _Busy = false;
        if (options is null)
            return;
        _Options = options;
        await ReviewAsync();
    }

    private async Task WithoutAgentAsync()
    {
        _NoAgent = true;
        await ReviewAsync();
    }

    private async Task TakeImageAsync(ReadyImageDto image)
    {
        _Image = image.Id;
        _Name = "";
        await ReviewAsync();
    }

    private async Task StartAsync()
    {
        if (_Busy)
            return;

        if (_Datacenter is null || _Review is null)
            return;
        _Busy = true;
        var opening = _Openings.Current;
        var job = await _Runner.RunClientInFormAsync(() => _Api.StartReadyTemplateAsync(_Datacenter.Id, Request()), T("Modèle — {0} ({1})", _Review.Name, _Datacenter.Name));
        if (!_Openings.IsCurrent(opening))
            return;
        _Busy = false;
        _Password = "";
        if (job is null)
            return;
        _Job = job;
        _Step = 4;
    }

    private void OnFinished(JobDto job) => _Job = job;

    private async Task RetryAsync(int stepIndex)
    {
        if (_Busy)
            return;

        if (_Job is null)
            return;
        _Busy = true;
        var response = await _Api.RetryJobPhaseAsync(_Job.Id);
        _Busy = false;
        if (response.Data is { } job)
            _Job = job;
        else
            _Toasts.ShowError(response.Error?.Message ?? T("Étape {0} non relancée", stepIndex + 1));
    }

    private void OpenNewVm() => _Nav.NavigateTo(AppLinks.NewVm(_Datacenter?.Id ?? "", _Review?.VmId));

    /// <summary>Copy through the common helper (http address without clipboard, page closed: a warning, never a page error).</summary>
    private async Task CopyAsync(string text)
    {
        bool copied;
        try
        {
            copied = await _Js.InvokeAsync<bool>("clipboardHelper.copy", text);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException)
        {
            copied = false;
        }

        if (!copied)
            _Toasts.ShowWarning(T("Copie impossible : sélectionnez le texte"));
    }

    private string FirstStorage() => StorageOptions is [var first, ..] ? first.Value : "";

    private static string IsoName(string volume) => volume[(volume.LastIndexOf('/') + 1)..];

    private static string Tone(ReadyCheckVerdict verdict) => verdict switch
    {
        ReadyCheckVerdict.Ok => "rtd-ok",
        ReadyCheckVerdict.Wilco => "rtd-wilco",
        ReadyCheckVerdict.Manual => "rtd-manual",
        _ => "rtd-impossible"
    };

    private static string Verdict(ReadyCheckVerdict verdict) => verdict switch
    {
        ReadyCheckVerdict.Ok => T("OK"),
        ReadyCheckVerdict.Wilco => T("Par {app}"),
        ReadyCheckVerdict.Manual => T("À la main"),
        _ => T("Impossible")
    };

    private static string VerdictCount(ReadyCheckVerdict verdict) => verdict switch
    {
        ReadyCheckVerdict.Ok => T("OK"),
        ReadyCheckVerdict.Wilco => T("par {app}"),
        ReadyCheckVerdict.Manual => T("à la main"),
        _ => T("impossible")
    };
}
