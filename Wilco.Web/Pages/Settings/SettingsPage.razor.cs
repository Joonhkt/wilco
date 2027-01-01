using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Wilco.Services;
using Wilco.Shared.Components.Layout;
using static Entities.Localization.Text;

namespace Wilco.Pages.Settings;

/// <summary>Settings page: themes, search, drafts and saving (the markup of the rows and themes stays in SettingsPage.razor, the calculations in SettingsPageRules).</summary>
public sealed partial class SettingsPage
{
    private List<SettingDto>? _Settings;
    private IReadOnlyList<CloudImageLatestDto>? _Latest;
    private readonly Dictionary<string, string> _Drafts = new(StringComparer.Ordinal);
    private ErrorDetail? _Error;
    private bool _Loading;
    private bool _Saving;
    private string _Search = "";
    private bool _OnlyChanged;
    private bool _OnlyIgnored;
    private IJSObjectReference? _Module;
    private string? _Reveal;

    // "Set the costs" without "Change the settings": the page is reduced to the Monitoring group, read and written through its dedicated route.
    private bool _PilotageOnly;

    /// <summary>The "History" link leads to /audit, reserved for <see cref="UserRoles.ReadAudit" />.</summary>
    private bool _CanReadAudit;

    [CascadingParameter]
    private Task<AuthenticationState>? _AuthenticationState { get; set; }

    /// <summary>Initial search (link "/settings?q=ram").</summary>
    [SupplyParameterFromQuery(Name = "q")]
    public string? Query { get; set; }

    /// <summary>Setting opened from the start (link "/settings?p=operations.migrations.reserve-ram"): its theme, the row shown.</summary>
    [SupplyParameterFromQuery(Name = "p")]
    public string? Key { get; set; }

    /// <summary>Open theme ("/settings?g=sante", or its title "Santé" from old links).</summary>
    [SupplyParameterFromQuery(Name = "g")]
    public string? Group { get; set; }

    private int ChangedCount => AdministrationOverview.ModifiedSettings(_Settings ?? []);
    private int IgnoredCount => SettingRules.Ignored(_Settings ?? []).Count;

    /// <summary>Themes present, in catalog order.</summary>
    private IReadOnlyList<string> Groups => SettingsPageRules.Groups(_Settings);

    /// <summary>Displayed theme: that of the address, or that of the requested setting; the only allowed theme (Management only).</summary>
    private string? CurrentGroup => SettingsPageRules.CurrentGroup(Group, Key, _Settings, _PilotageOnly);

    /// <summary>Drafts that change the value in use.</summary>
    private List<(SettingDto Setting, string Draft)> Pending => SettingsPageRules.Pending(_Settings, _Drafts);

    protected override async Task OnInitializedAsync()
    {
        _Search = Query ?? "";
        _Reveal = Key;
        var user = _AuthenticationState is null ? new System.Security.Claims.ClaimsPrincipal() : (await _AuthenticationState).User;
        _PilotageOnly = !UserRoles.AnyOf(user, UserRoles.ManageSettings);
        _CanReadAudit = UserRoles.AnyOf(user, UserRoles.ReadAudit);
        // Prerender (F5, typed address): the page and the spinner of each part right away, the reads once the page is interactive.
        if (!RendererInfo.IsInteractive)
            return;
        await LoadAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_Reveal is null || _Settings is null)
            return;
        var key = _Reveal;
        _Reveal = null;
        try
        {
            _Module ??= await _Js.InvokeAsync<IJSObjectReference>("import", "./js/settings-page.js");
            await _Module.InvokeVoidAsync("reveal", Id(key) + "-row");
        }
        catch (JSDisconnectedException)
        {
            // Circuit closed: nothing left to scroll.
        }
    }

    private async Task LoadAsync()
    {
        _Loading = true;
        var response = _PilotageOnly ? await _Api.GetPilotageSettingsAsync() : await _Api.GetSettingsAsync();
        _Loading = false;
        if (response.Success && response.Data is not null)
        {
            // Sending of the report mail (day, time, recipients, datacenters…): set only at the top of its page.
            _Settings = [.. response.Data.Where(s => !RapportMailSettings.OnItsPage.Contains(s.Key) && s.Key != SecuritySettings.PublicAddress.Key).Select(Entities.Localization.SettingText.Translate)];
            _Error = null;
            // Latest image of the templates: read from the datacenters, without holding up the page ("—" meanwhile or if it fails).
            if (_Settings.Any(IsImages))
                _ = LoadLatestAsync();
            if (!_PilotageOnly)
            {
                _Themes = (await _Api.GetThemesAsync()).Data ?? _Themes; // a failed re-read keeps the list (it used to empty the theme choice)
                _ThemeFolder = (await _Api.GetThemeFolderAsync()).Data ?? _ThemeFolder;
            }
        }
        else
            _Error = response.Error;
    }

    /// <summary>Latest image of each tracked image on the nodes ("Latest image" column), read after the page.</summary>
    private async Task LoadLatestAsync()
    {
        try
        {
            var latest = await _Api.GetCloudImagesLatestAsync();
            if (!latest.Success)
                return;
            _Latest = latest.Data;
            await InvokeAsync(StateHasChanged);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            // Datacenters unreachable or page left: the column keeps "—".
        }
    }

    /// <summary>
    ///     A theme or "All themes" chosen during a search (or "Changed"): the search is cleared, otherwise its results
    ///     would stay displayed and the link would change nothing.
    /// </summary>
    private void LeaveSearch()
    {
        _Search = "";
        _OnlyChanged = false;
        _OnlyIgnored = false;
    }

    private static string GroupLink(string group) => SettingsPageRules.GroupLink(group);

    /// <summary>Subheadings of a theme, in list order (beginning of each setting's label).</summary>
    private IEnumerable<string> Sections(string group) => SettingsPageRules.Sections(_Settings, group);

    /// <summary>Anchor of a subheading in the list ("sp-sec-ceph").</summary>
    private static string SectionAnchor(string section) => SettingsPageRules.SectionAnchor(section);

    private string Draft(SettingDto setting) => _Drafts.TryGetValue(setting.Key, out var draft) ? draft : setting.Value;

    private void SetDraft(SettingDto setting, string? value) => _Drafts[setting.Key] = value ?? "";

    private void SetBoolean(SettingDto setting, ChangeEventArgs e) => SetDraft(setting, e.Value is true ? "true" : "false");

    private static bool IsImages(SettingDto setting) => setting.Key == ModelesSettings.Images.Key;

    /// <summary>Template refresh settings shown by "Set up" only.</summary>
    private static readonly HashSet<string> _RefreshDetails =
    [
        ModelesSettings.Day.Key, ModelesSettings.Hour.Key, ModelesSettings.CatchUpHours.Key, ModelesSettings.KeepDays.Key,
        ModelesSettings.FeedHours.Key, ModelesSettings.FeedTimeoutSeconds.Key
    ];

    private bool _RefreshOpen;

    /// <summary>Setting collapsed under "Set up": neither requested by the link, nor changed and not saved yet.</summary>
    private bool Folded(SettingDto setting) =>
        !_RefreshOpen && _RefreshDetails.Contains(setting.Key) && setting.Key != Key && !Pending.Any(p => p.Setting.Key == setting.Key);

    /// <summary>"Sunday at 4 am, test datacenters only."; unticked: refreshed with one click.</summary>
    private string RefreshSummary(string autoRefresh)
    {
        var day = _Settings?.FirstOrDefault(s => s.Key == ModelesSettings.Day.Key) is { } d ? d.Choices.FirstOrDefault(c => c.Value == Draft(d))?.Label : null;
        var hour = _Settings?.FirstOrDefault(s => s.Key == ModelesSettings.Hour.Key) is { } h ? Draft(h) : null;
        return SettingsPageRules.RefreshSummary(autoRefresh, day, hour);
    }

    private static bool IsChannels(SettingDto setting) => setting.Key == ClientsSettings.Channels.Key;

    /// <summary>Image checked or unchecked: next number given automatically (the first: that of the default setting), the draft goes to the bar.</summary>
    private void ToggleImage(SettingDto setting, string imageId, bool on) =>
        SetDraft(setting, CloudModelRules.ToggleCatalog(Draft(setting), imageId, on, SettingsPageRules.FirstImageVmId(setting.Default)));

    private void Step(SettingDto setting, int direction)
    {
        if (SettingSearch.Step(setting, Draft(setting), direction) is { } next)
            SetDraft(setting, next);
    }

    /// <summary>Same validation as the API (shared core), to report the error before sending.</summary>
    private static string? Validate(SettingDto setting, string draft) => SettingsPageRules.Validate(setting, draft);

    /// <summary>"Save" of the bar: each change, one after the other; those refused stay in the bar.</summary>
    private async Task SaveAllAsync()
    {
        // Double click: the second goes out before the button is greyed out on screen.
        if (_Saving)
            return;
        _Saving = true;
        var saved = 0;
        var savedRestart = 0;
        // Writes one by one: a "from / to" pair whose new interval does not overlap the old one is refused in one of the two orders.
        // The refused ones are therefore retried after the others, as long as a pass saves at least one.
        var queue = Pending.ToList();
        while (queue.Count > 0)
        {
            var failed = new List<(SettingDto Setting, string Draft, ErrorDetail? Error)>();
            foreach (var (setting, draft) in queue)
            {
                PasskeyResponseRequest? signature = null;
                if (TurnsOffPasskeyArming(setting, draft))
                {
                    // Not signed: said at once, not retried with the others (the browser would ask for the passkey again); the draft stays in the bar.
                    (signature, var unsigned) = await PasskeyBrowser.SignArmingOffAsync(_Api, _Js);
                    if (signature is null)
                    {
                        _Toasts.ShowError(unsigned, T("« {0} » non enregistré.", setting.Label));
                        continue;
                    }
                }

                // Refused: nothing is sent, the draft stays in the bar.
                if (TurnsOnPasskeyArming(setting, draft) && !await ConfirmPasskeyArmingAsync())
                    continue;

                var response = _PilotageOnly
                    ? await _Api.SavePilotageSettingAsync(setting.Key, draft, setting.Value)
                    : await _Api.SaveSettingAsync(setting.Key, draft, setting.Value, signature);
                if (response.Success && response.Data is not null)
                {
                    Replace(response.Data);
                    saved++;
                    if (response.Data.RequiresRestart)
                        savedRestart++;
                }
                else
                    failed.Add((setting, draft, response.Error));
            }

            if (failed.Count == queue.Count || failed.Count == 0)
            {
                foreach (var (setting, _, error) in failed)
                    _Toasts.ShowError(error, T("« {0} » non enregistré.", setting.Label));
                break;
            }

            queue = [.. failed.Select(f => (f.Setting, f.Draft))];
        }

        _Saving = false;
        if (saved > 0)
        {
            // A setting that requires a restart says that its value awaits the API.
            _Toasts.ShowSuccess(SettingsPageRules.SavedMessage(saved, savedRestart));
        }
    }

    private async Task ResetAsync(SettingDto setting)
    {
        if (_Saving)
            return;

        _Saving = true;
        var response = await SendResetAsync(setting);
        _Saving = false;
        if (response.Success && response.Data is not null)
        {
            Replace(response.Data);
        }
        else
            _Toasts.ShowError(response.Error, T("Réinitialisation impossible."));
    }

    /// <summary>Back to the default; production arming by passkey: saved off (its default) with the signature of an administrator passkey.</summary>
    private async Task<ApiResponse<SettingDto>> SendResetAsync(SettingDto setting)
    {
        if (_PilotageOnly)
            return await _Api.ResetPilotageSettingAsync(setting.Key);
        if (!TurnsOffPasskeyArming(setting, setting.Default))
            return await _Api.ResetSettingAsync(setting.Key);
        var (signature, unsigned) = await PasskeyBrowser.SignArmingOffAsync(_Api, _Js);
        return signature is null
            ? new ApiResponse<SettingDto> { Error = unsigned }
            : await _Api.SaveSettingAsync(setting.Key, setting.Default, setting.Value, signature);
    }

    /// <summary>Production arming by passkey, on until now, would be off with this value: the API requires a signature.</summary>
    private static bool TurnsOffPasskeyArming(SettingDto setting, string value) =>
        setting.Key == ZoneSettings.ProductionPasskey.Key && SettingRules.AsBoolean(setting.Value) && !SettingRules.AsBoolean(value);

    private static bool TurnsOnPasskeyArming(SettingDto setting, string value) =>
        setting.Key == ZoneSettings.ProductionPasskey.Key && !SettingRules.AsBoolean(setting.Value) && SettingRules.AsBoolean(value);

    /// <summary>Says what happens to the schedules already approved; without any (or if they cannot be read), nothing is asked.</summary>
    private async Task<bool> ConfirmPasskeyArmingAsync() =>
        (await _Api.ProductionPasskeySchedulesAsync()).Data is not { } schedules || SettingsPageRules.PasskeySchedules(schedules) is not { } message
        || await _Dialogs.ConfirmAsync(T("Armer la production par passkey ?"), message, T("Enregistrer"));

    private MailTemplateDialog? _MailTemplate;

    // --- Themes: the list under "Default theme", then "Add a theme". ---

    private IReadOnlyList<ThemeDto>? _Themes;
    private ThemeImportDialog? _ThemeImport;
    private readonly SendGuard _ThemeSend = new();
    private bool _ThemeBusy => _ThemeSend.IsRunning;

    private long ThemeMaxBytes => SettingsPageRules.ThemeMaxBytes(_Settings);

    private IReadOnlyList<SelectOption<string>> ThemeOptions(string current) => SettingsPageRules.ThemeOptions(_Themes, current);

    private string? _PreviewTheme;
    private ThemeFolderStatusDto? _ThemeFolder;

    private static string ThemeFolderSummary(ThemeFolderStatusDto folder) => SettingsPageRules.ThemeFolderSummary(folder);

    private async Task ScanThemeFolderAsync()
    {
        if (!_ThemeSend.TryEnter())
            return;

        var response = await _Api.ScanThemeFolderAsync();
        _ThemeSend.Exit();
        if (!response.Success || response.Data is null)
        {
            _Toasts.ShowError(response.Error, T("Dossier non relu"));
            return;
        }

        _ThemeFolder = response.Data;
        _ThemeCatalog.Invalidate();
        _Themes = (await _Api.GetThemesAsync()).Data ?? _Themes; // a failed re-read keeps the list (it used to empty the theme choice)
        if (response.Data.Refused > 0)
            _Toasts.ShowError(T("{0} refusés : voir la raison dans le dossier des thèmes.", response.Data.Refused), T("Dossier relu"));
        else
            _Toasts.ShowSuccess(response.Data.Imported == 0 ? T("Rien de nouveau dans le dossier.") : T("{0} importés depuis le dossier.", response.Data.Imported), T("Dossier relu"));
    }

    /// <summary>Default theme chosen in the list (draft), otherwise the saved one.</summary>
    private string? ThemeDraft => _Settings?.FirstOrDefault(s => s.Key == InterfaceSettings.Theme.Key) is { } setting ? Draft(setting) : null;

    private static string ThemeOrigin(ThemeDto theme) => SettingsPageRules.ThemeOrigin(theme, Sidebar.DisplayName);

    private async Task PickThemeAsync((string Name, long Size, byte[]? Content) file, ThemeDto? replace)
    {
        if (_ThemeImport is not null)
            await _ThemeImport.ShowAsync(file.Name, file.Size, file.Content, replace);
    }

    private async Task ThemeSavedAsync(ThemeDto theme)
    {
        _ThemeCatalog.Invalidate();
        _Themes = (await _Api.GetThemesAsync()).Data ?? _Themes; // a failed re-read keeps the list (it used to empty the theme choice)
    }

    private async Task DownloadThemeAsync(ThemeDto theme)
    {
        if (!_ThemeSend.TryEnter())
            return;

        var response = await _Api.DownloadThemeAsync(theme.Id);
        _ThemeSend.Exit();
        if (!response.Success || response.Data is null)
        {
            _Toasts.ShowError(response.Error, T("Téléchargement impossible"));
            return;
        }

        try
        {
            await _Js.InvokeVoidAsync("downloadFileFromBytes", $"{theme.Id}-theme.zip", response.Data.ContentType, Convert.ToBase64String(response.Data.Content));
        }
        catch (JSDisconnectedException)
        {
            // Page left: nothing to download.
        }
    }

    private async Task DeleteThemeAsync(ThemeDto theme)
    {
        if (_ThemeBusy)
            return;

        if (!await _Dialogs.ConfirmAsync(T("Supprimer {0} ?", theme.Name),
                T("Le thème part dans la corbeille ; qui l'avait choisi revient au thème par défaut."), T("Mettre à la corbeille"), true))
            return;
        if (!_ThemeSend.TryEnter())
            return;
        var response = await _Api.DeleteThemeAsync(theme.Id);
        _ThemeSend.Exit();
        if (!response.Success)
        {
            _Toasts.ShowError(response.Error, T("Thème non supprimé"));
            return;
        }

        _ThemeCatalog.Invalidate();
        _Themes = (await _Api.GetThemesAsync()).Data ?? _Themes; // a failed re-read keeps the list (it used to empty the theme choice)
    }

    private void Replace(SettingDto updated)
    {
        // The drop-down lists of this session re-read the public settings (search threshold…) at their next opening.
        _PublicSettings.Invalidate();
        if (updated.Key == IdentitySettings.AppName.Key)
            AppIdentity.Set(updated.Value);
        // Brand (name, support link): the sign-in page re-reads it at once.
        if (updated.Group == SettingGroups.Brand)
            _Brand.Invalidate();
        // Default theme changed: the sign-in page and those who have not chosen their own get it at the next page.
        if (updated.Key == InterfaceSettings.Theme.Key)
            _ThemeCatalog.Invalidate();
        _Drafts.Remove(updated.Key);
        var index = _Settings!.FindIndex(s => s.Key == updated.Key);
        // In the person's language, as when the page is read (the API returns the French label).
        if (index >= 0)
            _Settings[index] = Entities.Localization.SettingText.Translate(updated);
    }

    private static string Id(string key) => SettingsPageRules.Id(key);

    /// <summary>What this version accepts: "this version accepts 1 to 720 h", or "this version cannot read it" (unreadable, without bounds).</summary>
    private string Accepted(SettingDto setting) => SettingsPageRules.Accepted(setting, Show);

    private string Show(SettingDto setting, string value) => setting.Type switch
    {
        SettingType.Text when setting.Key == InterfaceSettings.Theme.Key => _Themes?.FirstOrDefault(t => t.Id == value)?.Name ?? value,
        SettingType.Text when IsImages(setting) => CloudModelRules.ParseCatalog(value) is { Count: > 0 } images
            ? ObjectList.Values(images.Select(i => i.Image.Label))
            : T("aucune"),
        SettingType.Text when IsChannels(setting) => AppChannels.Parse(value).All is { Count: > 0 } channels
            ? ObjectList.Values(channels.Select(c => $"{AppChannels.Label(c)} {c.Major.ToString(CultureInfo.InvariantCulture)}"))
            : T("aucun"),
        SettingType.Boolean => value == "true" ? T("oui") : T("non"),
        SettingType.Choice => setting.Choices.FirstOrDefault(c => c.Value == value)?.Label ?? value,
        SettingType.MultiChoice => SettingRules.MultiLabels(setting.Choices, value) is { Count: > 0 } labels ? ObjectList.Values(labels.Select(T)) : T("aucun"),
        SettingType.Integer or SettingType.Decimal when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) =>
            SettingsPageRules.NumberWithUnit(number, setting.Unit),
        _ when string.IsNullOrEmpty(value) => T("vide"),
        _ => string.IsNullOrEmpty(setting.Unit) ? value : $"{value} {setting.Unit}"
    };

    /// <summary>Audit log filtered on the exact key of the setting.</summary>
    private static string HistoryHref(SettingDto setting) => SettingsPageRules.HistoryHref(setting.Key);

    /// <summary>Full address of the setting's row: the page opens it already on the right row.</summary>
    private string LinkTo(SettingDto setting) => _Navigation.ToAbsoluteUri($"/settings?p={Uri.EscapeDataString(setting.Key)}").ToString();

    private static string OriginTitle(SettingDto setting) => SettingsPageRules.OriginTitle(setting, Sidebar.DisplayName);

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_Module is not null)
                await _Module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // Circuit closed: the module went away with the page.
        }
    }
}
