using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components.Routing;
using Wilco.Shared.Components.Dialog;
using static Entities.Localization.Text;

namespace Wilco.Pages.Settings;

/// <summary>Report mail page: sending, mail objects, keywords, preview and test (the markup and object fragments stay in ReportMailPage.razor, the calculations in ReportMailPageRules).</summary>
public sealed partial class ReportMailPage
{
    private ReportMailConfigDto? _Config;
    private ErrorDetail? _Error;
    private bool _Busy;
    private bool _KeywordsTab;
    private List<ReportBlockDto> _Blocks = [];
    private List<ReportKeywordDto> _Keywords = [];
    private IReadOnlyList<ReportKeywordValueDto> _Values = [];
    private string _SavedJson = "";
    private Dictionary<string, string> _Settings = new(StringComparer.Ordinal);
    private Dictionary<string, string> _SavedSettings = new(StringComparer.Ordinal);
    private (int Index, bool? Side)? _Selected;
    private int _KeywordIndex = -1;
    private string? _KeywordValidName;
    private bool _AllProvided;
    private ReportBlockKind? _DragKind;
    private int? _DragIndex;
    private int? _DragOver;
    private ReportPreviewDto? _Preview;
    private DetailDialog? _PreviewDialog;
    private DetailDialog? _TestDialog;
    private string _TestTo = "";
    private string? _TestMessage;

    private static readonly ReportBlockKind[] _Palette =
    [
        ReportBlockKind.Title, ReportBlockKind.Rings, ReportBlockKind.Recommendation, ReportBlockKind.AboveThreshold, ReportBlockKind.ToSee,
        ReportBlockKind.Hungry, ReportBlockKind.Backups, ReportBlockKind.ToDo, ReportBlockKind.UsageByDatacenter, ReportBlockKind.Capacity, ReportBlockKind.Changes,
        ReportBlockKind.Text, ReportBlockKind.Html, ReportBlockKind.Button, ReportBlockKind.TwoColumns
    ];

    private static (ReportMeasure, string)[] _Measures =>
    [
        (ReportMeasure.Cpu, T("CPU des nœuds")), (ReportMeasure.Ram, T("RAM des nœuds")), (ReportMeasure.Storage, T("Stockages")), (ReportMeasure.Ceph, "Ceph"),
        (ReportMeasure.Pbs, T("Datastores PBS")), (ReportMeasure.Backups, T("Sauvegardes")), (ReportMeasure.Alerts, T("Alertes de la Santé")),
        (ReportMeasure.Operations, T("Opérations du journal")), (ReportMeasure.Packages, T("Paquets en attente"))
    ];

    private static (ReportCalc, string)[] _Calcs =>
        [(ReportCalc.Average, T("moyenne@@calcul")), (ReportCalc.Peak, T("pic")), (ReportCalc.Change, T("écart")), (ReportCalc.DaysToFull, T("jours avant plein"))];

    private static (ReportPeriod, string)[] _Periods =>
        [.. new[] { ReportPeriod.Day, ReportPeriod.Week, ReportPeriod.Month }.Select(p => (p, ReportMailPageRules.PeriodLabel(p)))];

    private static readonly (ReportDisplay, string)[] _Displays = [(ReportDisplay.Percent, "%"), (ReportDisplay.Gigabytes, "Go"), (ReportDisplay.Number, "nombre")];

    private static readonly SettingDefinition[] _SendSettings =
        [RapportMailSettings.Enabled, RapportMailSettings.Day, RapportMailSettings.Hour, RapportMailSettings.Recipients, RapportMailSettings.Datacenters, RapportMailSettings.Short];

    private ReportLayoutDto Layout => new() { Blocks = _Blocks, Keywords = _Keywords };

    private IReadOnlyList<ReportPlaceDto> Places => _Config?.Places ?? [];

    private bool Dirty => Json(Layout) != _SavedJson || _SendSettings.Any(s => Setting(s) != _SavedSettings.GetValueOrDefault(s.Key, s.Default));

    private string? Refusal => ReportMailRender.Refusal(Layout);

    private string? KeywordRefusal => _KeywordIndex < 0 || _KeywordIndex >= _Keywords.Count
        ? null
        : ReportKeywordRules.Refusal(_Keywords[_KeywordIndex], _Keywords.Where((_, i) => i != _KeywordIndex).Select(k => k.Name));

    private ReportKeywordDto? SelectedKeyword => _KeywordIndex >= 0 && _KeywordIndex < _Keywords.Count ? _Keywords[_KeywordIndex] : null;

    private static IReadOnlyList<SelectOption<string>> DayOptions =>
        [.. (RapportMailSettings.Day.Choices ?? []).Select(c => new SelectOption<string>(c.Value, ReportMailPageRules.EveryDay(c.Label)))];

    private IReadOnlyList<SelectOption<string>> KeywordOptions => [.. KeywordNames.Select(n => new SelectOption<string>(n, "{{" + n + "}}"))];

    private static IReadOnlyList<SelectOption<ReportMeasure>> MeasureOptions => [.. _Measures.Select(m => new SelectOption<ReportMeasure>(m.Item1, m.Item2))];

    private IReadOnlyList<SelectOption<string>> PlaceOptions(ReportMeasure measure) =>
        [new("", T("Tout le parc")), .. Places.Where(p => p.Pbs == (measure == ReportMeasure.Pbs)).Select(p => new SelectOption<string>(p.Id, p.Name))];

    private IEnumerable<string> KeywordNames => ReportMailPageRules.KeywordNames(_Keywords);

    /// <summary>Values to show: those read, and a created keyword not yet read again without a value.</summary>
    // The keywords as listed (the provided ones in full, even when collapsed), with their value for the week.
    private string BuildKeywordsCsv() => CsvExport.Build(ShownValues.ToList(),
    [
        new CsvColumn<ReportKeywordValueDto>(T("Mot-clé"), v => "{{" + v.Name + "}}"), new(T("Ce qu'il donne"), v => v.Description), new(T("Cette semaine"), v => v.Text),
        new(T("Origine"), v => v.Provided ? T("fourni") : T("créé"))
    ]);

    private IEnumerable<ReportKeywordValueDto> ShownValues => ReportMailPageRules.ShownValues(_Values, _Keywords);

    private IReadOnlyList<string> MailDatacenters => ReportMailPageRules.SplitIds(Setting(RapportMailSettings.Datacenters));

    private string PreviewHtml => _Preview is null ? "" : _Preview.Html.Replace("<head>", "<head><base target=\"_blank\">", StringComparison.Ordinal);

    private ReportBlockDto? SelectedBlock => _Selected is not { } s || s.Index >= _Blocks.Count
        ? null
        : s.Side switch { true => _Blocks[s.Index].Left, false => _Blocks[s.Index].Right, _ => _Blocks[s.Index] };

    protected override async Task OnInitializedAsync()
    {
        // Prerender (F5, typed address): the page and the spinner of each part right away, the reads once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _Error = null;
        var config = await _Api.GetReportMailAsync();
        var settings = await _Api.GetSettingsAsync();
        if (!config.Success || config.Data is null)
        {
            _Error = config.Error;
            return;
        }

        // Unreadable settings: the error, never the default day, time and recipients shown as configured.
        if (!settings.Success)
        {
            _Error = settings.Error;
            return;
        }

        _Config = config.Data;
        _Blocks = [.. config.Data.Layout.Blocks];
        _Keywords = [.. config.Data.Layout.Keywords];
        _Values = config.Data.Values;
        _SavedJson = Json(Layout);
        _SavedSettings = (settings.Data ?? []).Where(s => _SendSettings.Any(d => d.Key == s.Key)).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
        _Settings = new Dictionary<string, string>(_SavedSettings, StringComparer.Ordinal);
    }

    private static string Json(ReportLayoutDto layout) => System.Text.Json.JsonSerializer.Serialize(layout);

    private string Setting(SettingDefinition definition) => _Settings.GetValueOrDefault(definition.Key, definition.Default);

    private void SetSetting(SettingDefinition definition, string? value) => _Settings[definition.Key] = value ?? "";

    private void ToggleMailDatacenter(string id)
    {
        SetSetting(RapportMailSettings.Datacenters, string.Join(',', ReportMailPageRules.Toggled(MailDatacenters, id)));
    }

    private string DatacentersText(IReadOnlyList<string> chosen) => ReportMailPageRules.DatacentersText(chosen, Places);

    // ============================================================================ mail objects

    private static string? PaletteHint(ReportBlockKind kind) => ReportMailPageRules.PaletteHint(kind);

    private static ReportBlockDto New(ReportBlockKind kind) => ReportMailPageRules.NewBlock(kind, ReportMailPageRules.NewId());

    private static string Label(ReportBlockDto block) => ReportMailPageRules.Label(block);

    private static string DefaultTitle(ReportBlockDto block) => ReportMailPageRules.DefaultTitle(block);

    private string Describe(ReportBlockDto block) => ReportMailPageRules.Describe(block, _Config?.HasPublicUrl);

    private string RingCss(string keyword) => ReportMailPageRules.RingCss(_Values, keyword);

    private bool IsSelected(int index, bool? side) => _Selected is { } s && s.Index == index && s.Side == side;

    private void Select(int index, bool? side) => _Selected = (index, side);

    // Keyboard: Enter or Space on an object selects it (its properties open); Move up / Move down move it without dragging.
    private void SelectByKey(Microsoft.AspNetCore.Components.Web.KeyboardEventArgs e, int index, bool? side)
    {
        if (e.Key is "Enter" or " ")
            Select(index, side);
    }

    private bool CanMove(int delta) => _Selected is { Side: null } s && s.Index + delta >= 0 && s.Index + delta < _Blocks.Count;

    private void MoveSelected(int delta)
    {
        if (_Selected is { Side: null } s && ReportMailPageRules.Move(_Blocks, s.Index, delta) is { } to)
            _Selected = (to, null);
    }

    private void StartNew(ReportBlockKind kind) => (_DragKind, _DragIndex) = (kind, null);

    private void StartMove(int index) => (_DragKind, _DragIndex) = (null, index);

    private void EndDrag() => (_DragKind, _DragIndex, _DragOver) = (null, null, null);

    private void Add(ReportBlockKind kind, int position)
    {
        _Blocks.Insert(position, New(kind));
        _Selected = (position, null);
    }

    private void DropAt(int position)
    {
        if (ReportMailPageRules.DropAt(_Blocks, _DragKind, _DragIndex, position) is { } selected)
            _Selected = (selected, null);
        EndDrag();
    }

    private void DropInto(int index, bool left)
    {
        if (ReportMailPageRules.DropInto(_Blocks, _DragKind, _DragIndex, index, left) is { } container)
            _Selected = (container, left);
        EndDrag();
    }

    private void Remove(int index, bool? side)
    {
        if (index >= _Blocks.Count)
            return;
        ReportMailPageRules.Remove(_Blocks, index, side);
        _Selected = null;
    }

    private void Duplicate()
    {
        if (_Selected is not { Side: null } s || ReportMailPageRules.Duplicate(_Blocks, s.Index) is not { } copy)
            return;
        _Selected = (copy, null);
    }

    private void Update(Func<ReportBlockDto, ReportBlockDto> change)
    {
        if (_Selected is { } s)
            ReportMailPageRules.Update(_Blocks, s.Index, s.Side, change);
    }

    private void SetRing(int index, ReportRingDto ring) => Update(b => b with { Rings = [.. b.Rings.Select((r, i) => i == index ? ring : r)] });

    private void RemoveRing(int index) => Update(b => b with { Rings = [.. b.Rings.Where((_, i) => i != index)] });

    private void AddRing() => Update(b => b with { Rings = [.. b.Rings, new ReportRingDto { Keyword = ReportKeywordRules.Cpu, Label = T("CPU moyen") }] });

    private void AppendKeyword(string name) => Update(b => b with { Text = (b.Text ?? "") + $"{{{{{name}}}}}" });

    private void ToggleDatacenter(string id) => Update(b => b with
    {
        Datacenters = b.Datacenters.Contains(id) ? [.. b.Datacenters.Where(d => d != id)] : [.. b.Datacenters, id]
    });

    private static string Flag(object? value) => value is true ? "true" : "false";

    private static string Text(object? value) => value?.ToString() ?? "";

    private static int Int(object? value, int fallback) => int.TryParse(value?.ToString(), out var n) ? n : fallback;

    // ============================================================================ keywords

    private async Task OpenKeywordsAsync()
    {
        _KeywordsTab = true;
        await RefreshValuesAsync();
    }

    private void SelectKeyword(int index)
    {
        if (index < 0)
            return;
        _KeywordIndex = index;
        _KeywordValidName = _Keywords[index].Name;
    }

    private async Task NewKeywordAsync()
    {
        _Keywords.Add(new ReportKeywordDto { Name = ReportMailPageRules.NextKeywordName(KeywordNames), Measure = ReportMeasure.Ram, Calc = ReportCalc.Peak });
        _KeywordIndex = _Keywords.Count - 1;
        _KeywordValidName = _Keywords[^1].Name;
        await RefreshValuesAsync();
    }

    private async Task UpdateKeywordAsync(Func<ReportKeywordDto, ReportKeywordDto> change)
    {
        if (SelectedKeyword is not { } keyword)
            return;
        var after = change(keyword);
        // A PBS only applies to PBS datastores, a datacenter to the rest.
        if (after.Measure != keyword.Measure && after.Where is not null
            && (!ReportKeywordRules.UsesPlace(after.Measure) || Places.FirstOrDefault(p => p.Id == after.Where)?.Pbs != (after.Measure == ReportMeasure.Pbs)))
            after = after with { Where = null };
        _Keywords[_KeywordIndex] = after;
        // Renamed to a valid name: the circles and texts that cited its last valid name follow (a refused name moves nothing).
        if (KeywordRefusal is null && _KeywordValidName is { } valid && after.Name != valid)
        {
            RenameKeyword(valid, after.Name);
            _KeywordValidName = after.Name;
        }
        await RefreshValuesAsync();
    }

    private void RenameKeyword(string from, string to) => _Blocks = ReportMailPageRules.RenameKeyword(_Blocks, from, to);

    private void DeleteKeyword()
    {
        if (SelectedKeyword is not { } keyword)
            return;
        if (ReportMailRender.AllBlocks(Layout).Any(b => b.Rings.Any(r => r.Keyword == keyword.Name) || ReportKeywordRules.Used(b.Text).Contains(keyword.Name)))
        {
            _Toasts.ShowWarning(T("Ce mot-clé est dans le mail : le retirer d'abord des cercles et des textes."), T("Mot-clé utilisé"));
            return;
        }

        _Keywords.RemoveAt(_KeywordIndex);
        _KeywordIndex = -1;
    }

    private async Task RefreshValuesAsync()
    {
        var response = await _Api.GetReportMailValuesAsync(Layout);
        if (response is { Success: true, Data: { Count: > 0 } values })
            _Values = values;
    }

    // ============================================================================ preview, test, save

    private async Task PreviewAsync()
    {
        if (_Busy)
            return;

        _Busy = true;
        try
        {
            var response = await _Api.PreviewReportMailAsync(Layout, Setting(RapportMailSettings.Short) == "true");
            if (!response.Success || response.Data is null)
            {
                _Toasts.ShowError(response.Error, T("Aperçu impossible."));
                return;
            }

            _Preview = response.Data;
            StateHasChanged();
            await Task.Yield();
            if (_PreviewDialog is not null)
                await _PreviewDialog.ShowAsync();
        }
        finally
        {
            _Busy = false;
        }
    }

    // Test to the account's address; without an address (or refused address), the window asks for a test recipient.
    private async Task TestAsync() => await RunTestAsync(null);

    private async Task SendTestToAsync() => await RunTestAsync(_TestTo.Trim());

    private async Task RunTestAsync(string? recipient)
    {
        _Busy = true;
        try
        {
            var response = await _Api.TestReportMailAsync(Layout, Setting(RapportMailSettings.Short) == "true", recipient);
            if (response is { Success: true, Data: { Sent: true } sent })
            {
                _Toasts.ShowSuccess(sent.Message);
                if (_TestDialog is not null)
                    await _TestDialog.CloseAsync();
            }
            else if (response.Data is { NeedsRecipient: true } needs && _TestDialog is not null)
            {
                _TestMessage = needs.Message;
                await _TestDialog.ShowAsync();
            }
            else if (response.Data is { } failed)
                _Toasts.ShowWarning(failed.Message, T("Essai non envoyé"));
            else
                _Toasts.ShowError(response.Error, T("Essai non envoyé."));
        }
        finally
        {
            _Busy = false;
        }
    }

    private async Task ConfirmLeaveAsync(LocationChangingContext context)
    {
        if (Dirty && !await _Dialogs.ConfirmAsync(T("Quitter sans enregistrer"), T("Des changements du mail de rapport ne sont pas enregistrés. Quitter quand même ?"), T("Quitter"), danger: true))
            context.PreventNavigation();
    }

    private async Task SaveAsync()
    {
        if (_Busy)
            return;

        _Busy = true;
        try
        {
            foreach (var setting in _SendSettings.Where(s => Setting(s) != _SavedSettings.GetValueOrDefault(s.Key, s.Default)))
            {
                var saved = await _Api.SaveSettingAsync(setting.Key, Setting(setting));
                if (!saved.Success)
                {
                    _Toasts.ShowError(saved.Error, T("« {0} » non enregistré.", T(setting.Label)));
                    return;
                }

                _SavedSettings[setting.Key] = Setting(setting);
            }

            if (Json(Layout) != _SavedJson)
            {
                var response = await _Api.SaveReportMailAsync(Layout);
                if (!response.Success || response.Data is null)
                {
                    _Toasts.ShowError(response.Error, T("Mise en page non enregistrée."));
                    return;
                }

                _Config = response.Data;
                _Blocks = [.. response.Data.Layout.Blocks];
                _Keywords = [.. response.Data.Layout.Keywords];
                if (response.Data.Values.Count > 0)
                    _Values = response.Data.Values;
                _SavedJson = Json(Layout);
            }

            _Toasts.ShowSuccess(T("Mail de rapport enregistré."));
        }
        finally
        {
            _Busy = false;
        }
    }
}
