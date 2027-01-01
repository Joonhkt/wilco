using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Services;

/// <summary>What the window of a server shows instead of its fields.</summary>
public enum PlaceStep
{
    Form,

    /// <summary>To compare before anything is saved.</summary>
    Print,

    /// <summary>The line to paste: until then the server does not serve.</summary>
    Key,

    /// <summary>The next key, while the present one serves.</summary>
    NewKey,

    /// <summary>Lines that open nothing any more.</summary>
    OldLines
}

/// <summary>What a server shows, against what the person already knows.</summary>
public enum PlaceLook
{
    /// <summary>Said in the window.</summary>
    Refused,

    /// <summary>A certificate recognised like that of any site.</summary>
    Trusted,

    /// <summary>The one already pinned.</summary>
    Same,

    /// <summary>The window asks.</summary>
    ToCompare
}

/// <summary>
///     The server of a form, kept by its module: its fingerprint to compare, its key to paste. A product is its <see cref="PlaceForm" /> and the fields of
///     its own form; everything else is here and in <c>Shared/Components/Places</c>. Nothing typed is kept: a secret only leaves its form with its save.
/// </summary>
public sealed class PlaceSession
{
    private readonly IProxmoxApiClient _Api;
    private readonly IDialogService _Dialogs;
    private readonly Action _Changed;

    // An answer meant for an older opening is dropped.
    private int _Opening;
    private PlaceForm? _Form;
    private string? _Record;

    /// <summary>Name of its server when the window opened.</summary>
    private string _Host = "";

    /// <summary>Lines of another server or account, to take off once the new key works.</summary>
    private PlaceOldLines? _Before;

    internal PlaceSession(IProxmoxApiClient api, IDialogService dialogs, Action changed) => (_Api, _Dialogs, _Changed) = (api, dialogs, changed);

    public PlaceOfferDto Offer { get; private set; } = new();
    public PlaceStep Step { get; private set; }
    public PlacePrintDto Print { get; private set; } = new();

    /// <summary>Last one looked at.</summary>
    public string Address { get; private set; } = "";

    public PlaceKeyDto Key { get; private set; } = new();
    public PlaceOldLines Old { get; private set; } = new("", []);
    public string? Trouble { get; private set; }

    /// <summary>The key it had when a new one was asked for was not refused.</summary>
    public bool HasGoodOldKey { get; private set; }

    public bool IsBusy { get; private set; }
    public ErrorDetail? Error { get; private set; }

    /// <summary>Chosen among several, for the save of a new server.</summary>
    public string? Module { get; private set; }

    /// <summary>Its module keeps this server, or will: otherwise the form works as without modules.</summary>
    public bool IsKept => Offer.Modules.Count > 0 || Offer.Served is { IsAdded: true };

    /// <summary>A module serves it, and does not change it from here.</summary>
    public bool IsThere => Offer.Served is { IsAdded: false };

    /// <summary>Several modules, none chosen: nothing may leave, a secret would go to the wrong one.</summary>
    public string? Refusal => Offer.MustChoose && Module is null ? Messages.Module_Place_Choose : null;

    /// <summary>With the window.</summary>
    /// <param name="form">Its product.</param>
    /// <param name="record">The saved server; null: a new one.</param>
    /// <param name="host">The name of its server.</param>
    public async Task OpenAsync(PlaceForm form, string? record, string host)
    {
        Close();
        (_Form, _Record, _Host) = (form, record, host);
        await ReadAsync(_Opening);
    }

    /// <summary>Any closing of the window.</summary>
    public void Close()
    {
        _Opening++;
        (_Form, _Record, _Host, _Before, Module, Trouble, Error, IsBusy) = (null, null, "", null, null, null, null, false);
        (Offer, Step, Print, Address, Key, Old) = (new(), PlaceStep.Form, new(), "", new(), new("", []));
    }

    public void Choose(string module) => Module = module;

    /// <summary>Back to the fields, with what was typed.</summary>
    public void Back() => Step = PlaceStep.Form;

    /// <summary>What the server at this address shows, read by its module. <paramref name="known" />: the fingerprint already pinned.</summary>
    public async Task<PlaceLook> LookAsync(string address, string? known)
    {
        if (_Form is not { } form)
            return PlaceLook.Refused;
        var opening = _Opening;
        Wait();
        var shown = await _Api.ProbePlaceAsync(form, new PlaceProbeRequest { Address = address, Record = _Record, Module = Module });
        if (opening != _Opening)
            return PlaceLook.Refused;
        (IsBusy, Error) = (false, shown.Error);
        if (shown.Data is not { } print)
            return Said(PlaceLook.Refused);
        (Address, Print) = (address, print);
        var look = IsKnown(print.Certificate, known) || IsKnown(print.HostKey, known) ? PlaceLook.Same : print.Trusted ? PlaceLook.Trusted : PlaceLook.ToCompare;
        if (look == PlaceLook.ToCompare)
            Step = PlaceStep.Print;
        return Said(look);
    }

    /// <summary>After the save: true when a line is to be pasted, the window stays.</summary>
    public async Task<bool> SavedAsync(string record)
    {
        var (opening, before, host) = (_Opening, Key.Lines, _Host);
        _Record = record;
        await ReadAsync(opening);
        if (opening != _Opening)
            return false;
        var isNew = Key.Lines.Count > 0 && !Key.Lines.SequenceEqual(before);
        // Nobody pasted the new one yet: its refusal says nothing.
        (Step, Trouble) = (isNew ? PlaceStep.Key : PlaceStep.Form, null);
        _Before = isNew && before.Count > 0 ? new PlaceOldLines(host, before) : null;
        return Said(isNew);
    }

    /// <summary>Opens a session with the key: only on a click, some servers ban after a few refusals.</summary>
    public Task CheckAgainAsync() => ActOnKeyAsync(PlaceKeyStep.Try);

    public Task NewKeyAsync()
    {
        // One was already made: its line is shown again.
        if (Key.Next.Count == 0)
            return ActOnKeyAsync(PlaceKeyStep.New);
        Step = PlaceStep.NewKey;
        return Task.CompletedTask;
    }

    public Task UseKeyAsync() => ActOnKeyAsync(PlaceKeyStep.Use);

    private async Task ReadAsync(int opening)
    {
        if (_Form is not { } form)
            return;
        var offer = await _Api.GetPlaceAsync(form, _Record);
        if (opening != _Opening)
            return;
        (Offer, Error, Trouble) = (offer.Data ?? Offer, offer.Error, offer.Data?.Served?.Trouble);
        if (Offer.Served is { HasKey: true } && (await AskKeyAsync(PlaceKeyStep.Read)).Data is { } key && opening == _Opening)
            Key = key;
        _Changed();
    }

    private async Task<ApiResponse<PlaceKeyDto>> AskKeyAsync(PlaceKeyStep step)
    {
        var (form, request) = (_Form!, new PlaceKeyRequest(step, _Record ?? ""));
        return step is PlaceKeyStep.New or PlaceKeyStep.Use
            ? await PlaceChanges.SendAsync(_Api, _Dialogs, T("Changer une clé SSH"), () => _Api.AskPlaceKeyAsync(form, request))
            : await _Api.AskPlaceKeyAsync(form, request);
    }

    private async Task ActOnKeyAsync(PlaceKeyStep step)
    {
        if (IsBusy || _Form is null)
            return;
        var opening = _Opening;
        Wait();
        var answer = await AskKeyAsync(step);
        if (opening != _Opening)
            return;
        (IsBusy, Error) = (false, answer.Error);
        if (answer.Data is { } key)
            Tell(step, key);
        _Changed();
    }

    private void Tell(PlaceKeyStep step, PlaceKeyDto key)
    {
        if (step == PlaceKeyStep.New)
            HasGoodOldKey = Trouble is null;
        (Key, Trouble) = (key, key.Refusal);
        if (step == PlaceKeyStep.New)
        {
            Step = PlaceStep.NewKey;
        }
        else if (step == PlaceKeyStep.Use)
        {
            (Step, Old) = (PlaceStep.OldLines, new PlaceOldLines(_Host, key.Removable));
        }
        else if (key.Works != true)
        {
            Step = PlaceStep.Key;
        }
        else
        {
            Step = _Before is null ? PlaceStep.Form : PlaceStep.OldLines;
            (Old, _Before) = (_Before ?? Old, null);
        }
    }

    private void Wait()
    {
        (IsBusy, Error) = (true, null);
        _Changed();
    }

    private T Said<T>(T answer)
    {
        _Changed();
        return answer;
    }

    private static bool IsKnown(string? seen, string? known) =>
        seen is not null && !string.IsNullOrWhiteSpace(known) && string.Equals(seen, known.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Lines that open nothing any more, and their server.</summary>
public sealed record PlaceOldLines(string Host, IReadOnlyList<PlaceLineDto> Lines);
