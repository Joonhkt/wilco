using Wilco.Services;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Wilco.Shared.Components.Dialog;
using static Entities.Localization.Text;

namespace Wilco.Pages.Infrastructure;

/// <summary>Datacenter or PBS server form: wizard, token, certificate, protection (the markup stays in DatacenterFormDialog.razor).</summary>
public sealed partial class DatacenterFormDialog
{
    private enum TlsChoice
    {
        Ca,
        Pin,
        Verify
    }

    /// <summary>What waits for the person to compare the certificate of a PBS kept by its module.</summary>
    private enum Then
    {
        /// <summary>The last step of the wizard.</summary>
        Next,
        Test,
        Save
    }

    private const string CaPlaceholder = "-----BEGIN CERTIFICATE-----\nMIIFazCCA1OgAwIBAgIUExemple\n-----END CERTIFICATE-----";

    private static IReadOnlyList<string> _WizardSteps => [T("Adresse"), T("Jeton"), T("Certificat"), T("Protection")];

    private ElementReference _DialogRef;

    /// <summary>Wizard step (new datacenter or PBS).</summary>
    private int _Step;
    private DatacenterDto? _Existing;
    private string _Name = "";
    private string _Description = "";
    private string _ApiUrl = "";
    private List<string> _Fallbacks = [];
    private string _TokenId = "";
    private string _TokenSecret = "";
    private bool _ShowSecret;
    private TlsChoice _Tls = TlsChoice.Ca;
    private string _Fingerprint = "";
    private string _CaPem = "";
    private IReadOnlyList<CaCertificateInfo> _CaInfo = [];
    private string? _CaError;
    private DatacenterProtection _Protection = DatacenterProtection.Production;

    /// <summary>Duration of an arming (public setting "securite.armement.duree"), read again at each opening.</summary>
    private long _ArmingMinutes = SettingRules.DefaultInteger(SecuritySettings.ArmingMinutes);
    private ConnectionTestResult? _Test;

    // Own RAM thresholds (PVE datacenter): null = those from Settings (shown grayed out).
    private int? _RamWarning;
    private int? _RamCritical;
    private long _GlobalRamWarning = 80;

    /// <summary>"specific to the datacenter" selected (otherwise those from Settings, fields grayed out).</summary>
    private bool _OwnRam;

    /// <summary>RAM ceiling of a maintenance (public setting "maintenance.ram.plafond"), stated below the thresholds.</summary>
    private long _RamCeiling = 95;

    // Editing a datacenter: connection (URL, token, TLS, protection) at the top and open; default backup and
    // description collapsed; RAM thresholds at the very bottom, collapsed (opened if their input is refused).
    private bool _ConnectionOpen;
    private bool _MoreOpen;
    private bool _RamOpen;

    /// <summary>RAM thresholds inconsistent with those in use (Settings included), stated below the fields as they are typed.</summary>
    private string? RamError => IsPbs ? null
        : RamThresholdRules.Validate(RamThresholds(), (int)_GlobalRamWarning, (int)_GlobalRamCritical);
    private long _GlobalRamCritical = 95;

    /// <summary>Entered thresholds: null for "those from Settings".</summary>
    private HealthThresholdsDto RamThresholds() => _OwnRam
        ? new HealthThresholdsDto { RamWarningPercent = _RamWarning, RamCriticalPercent = _RamCritical }
        : new HealthThresholdsDto();

    private string RamOwner => string.IsNullOrWhiteSpace(_Name) ? _Existing?.Name ?? "" : _Name.Trim();

    private void UseGlobalRam() => _OwnRam = false;

    /// <summary>"specific to the datacenter": start from the values in use.</summary>
    private void UseOwnRam()
    {
        _OwnRam = true;
        _RamWarning ??= (int)_GlobalRamWarning;
        _RamCritical ??= (int)_GlobalRamCritical;
    }

    private static string Pct(int percent) => Math.Clamp(percent, 0, 100).ToString(CultureInfo.InvariantCulture) + "%";

    /// <summary>Editing a PVE datacenter: connection at the top and open, the rest collapsed, RAM thresholds at the bottom.</summary>
    private bool IsEditPve => !IsPbs && !IsWizard;

    /// <summary>Connection fields visible: always in the wizard and for a PBS, on request when editing a datacenter.</summary>
    private bool ShowConnection => !IsEditPve || _ConnectionOpen;

    // Default backup (existing PVE datacenter): "" = not enforced.
    private string _BackupStorage = "";
    private string _BackupMode = "";
    private string _BackupCompression = "";
    private IReadOnlyList<DatacenterBackupStorageDto>? _BackupStorages;
    private ErrorDetail? _BackupStoragesError;

    // List values: enumeration names, "" = not enforced.
    private static IReadOnlyList<SelectOption<string>> _BackupModeOptions =>
    [
        new("", T("Non imposé (snapshot)")), new(nameof(BackupMode.Snapshot), T("Snapshot (à chaud)")), new(nameof(BackupMode.Suspend), T("Suspend")),
        new(nameof(BackupMode.Stop), T("Stop (VM arrêtée pendant la copie)"))
    ];

    private static IReadOnlyList<SelectOption<string>> _BackupCompressionOptions =>
    [
        new("", T("Non imposée (zstd)")), new(nameof(BackupCompression.Zstd), "zstd"), new(nameof(BackupCompression.Gzip), "gzip"),
        new(nameof(BackupCompression.Lzo), "lzo"), new(nameof(BackupCompression.None), T("aucune"))
    ];

    // Fingerprint pinned at the time of the last test (null: none).
    private string? _TestedFingerprint;

    /// <summary>
    ///     Last test made without a fingerprint: first pinning (self-signed certificate refused, fingerprint to compare then pin; or
    ///     recognized certificate, "Check" offered first).
    /// </summary>
    private bool FirstPin => _TestedFingerprint is null;

    // Last test made with standard verification (no fingerprint and no CA): a recognized certificate passes the handshake there.
    private bool _TestedStandard;

    /// <summary>
    ///     Failure solely because of the certificate (fingerprint read): the TLS box explains it, no need for an additional error. A recognized
    ///     certificate tested with standard verification passed the handshake: the failure comes from elsewhere (token), the error stays displayed.
    /// </summary>
    private bool CertificateOnlyFailure => _Test is { Success: false, ObservedFingerprint: not null }
                                           && !(_TestedStandard && _Test.PubliclyTrusted)
                                           && !string.Equals(_Test.ObservedFingerprint, ProxmoxValidator.NormalizeFingerprint(_Fingerprint), StringComparison.OrdinalIgnoreCase);

    private int FallbackCount => _Fallbacks.Count(u => !string.IsNullOrWhiteSpace(u));
    private ErrorDetail? _SaveError;
    private string? _ValidationError;
    private bool _Busy;

    /// <summary>Of a PBS: the module that keeps it, if one does.</summary>
    private PlaceSession _Place = null!;
    private Then _Then;

    private bool IsBusy => _Busy || _Place.IsBusy;

    /// <summary>The name of its machine, as in its address.</summary>
    private string PlaceHost => Uri.TryCreate(_ApiUrl.Trim(), UriKind.Absolute, out var uri) ? uri.Host : _ApiUrl.Trim();

    protected override void OnInitialized() => _Place = new PlaceSession(_Api, _Dialogs, () => _ = InvokeAsync(StateHasChanged));

    /// <summary>Production to arm, while the last addition was refused for it.</summary>
    private OperationTarget? _ToArm;
    private string _ConfirmName = "";

    /// <summary>Code of the last refusal, to copy into <see cref="_ConfirmName" />.</summary>
    private string? CodeToCopy => _SaveError is { Code: ApiErrorCodes.ArmingCodeRequired } error ? error.Context : null;

    /// <summary>Refused for the other {app} of the warning already shown: the refusal takes its place, with what confirms.</summary>
    private bool IsWarned => (CodeToCopy is not null || _ToArm is not null) && ShownTest is { Success: true };

    /// <summary>The test, on its step; on the last one too when it warns of another {app}: the wizard leaves the step as soon as the test succeeds.</summary>
    private ConnectionTestResult? ShownTest => Show(2) || (_Step == 3 && _Test is { Warnings.Count: > 0, PbsAccess: null }) ? _Test : null;

    /// <summary>Changes at each opening and closing: an answer for a window closed since is not shown in the next one.</summary>
    private int _Opening;

    [Parameter]
    public EventCallback OnSaved { get; set; }

    /// <summary>Proxmox VE datacenter (default) or Proxmox Backup Server.</summary>
    [Parameter]
    public EndpointKind Kind { get; set; } = EndpointKind.Pve;

    private bool IsPbs => Kind == EndpointKind.Pbs;

    /// <summary>New access point: in steps, each one verified; editing keeps everything on one page.</summary>
    private bool IsWizard => _Existing is null;

    // Footer where the wizard places Previous and Next, on the Cancel line.
    private readonly DetailDialog.FooterSlot _FooterSlot = new();

    private bool Show(int step) => !IsWizard || _Step == step;

    // Response to a click in the footer (input refused, save error, test result): written below the form, off screen
    // when the page is long (editing a datacenter); it is scrolled into view once drawn.
    private bool _RevealFeedback;

    private string FeedbackId => IsPbs ? "pbs-form-feedback" : "dc-form-feedback";

    private bool HasFeedback => _ValidationError is not null || _SaveError is not null || ShownTest is not null;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_RevealFeedback || _Busy || !HasFeedback)
            return;
        _RevealFeedback = false;
        await _Js.TryVoidAsync("scrollHelper.scrollToElement", FeedbackId);
    }

    private void Previous()
    {
        _ValidationError = null;
        _RevealFeedback = false;
        // The certificate of a PBS kept by its module is compared on the way forward only.
        _Step = Math.Max(0, _Step - (_Place.IsKept && _Step == 3 ? 2 : 1));
    }

    /// <summary>http URL only in demo mode (fake Proxmox), like the API which validates again: elsewhere the token would go in clear text.</summary>
    private bool AllowsHttp => string.Equals(_Config["Ui:Edition"], Entities.Constants.Product.DemoEdition, StringComparison.Ordinal);

    /// <summary>Moves forward if the step is good; the certificate step starts the connection test and waits for it to succeed.</summary>
    private async Task NextAsync()
    {
        _RevealFeedback = true;
        DropTokenOfOtherUrl();
        var request = Request();
        _ValidationError = _Step switch
        {
            0 => ProxmoxValidator.DatacenterName(request.Name) ?? ProxmoxValidator.ApiUrl(request.ApiUrl, AllowsHttp)
                 ?? ProxmoxValidator.FallbackUrls(request.ApiUrl, request.FallbackUrls, AllowsHttp) ?? ProxmoxValidator.Description(request.Description),
            1 => (TokenAuto ? TokenAutoError() : null) ?? ProxmoxValidator.TokenId(request.TokenId) ?? ProxmoxValidator.TokenSecret(request.TokenSecret, required: true),
            _ => null
        };
        if (_ValidationError is not null)
            return;
        if (_Step == 1 && _Place.IsKept)
        {
            await LookAsync(Then.Next);
            return;
        }

        if (_Step == 2)
        {
            await TestAsync();
            if (_Test is not { Success: true })
                return;
        }

        _Step++;
    }

    /// <param name="existing">Datacenter to edit (null: new).</param>
    /// <param name="addFallback">Fallback URL to add in advance ("Add a fallback URL" link of the maintenance preview): the connection section opens on it.</param>
    /// <param name="testNow">Test started as soon as it opens (link from the Certificates page): the TLS box says what to do with the certificate presented.</param>
    public async Task OpenAsync(DatacenterDto? existing, string? addFallback = null, bool testNow = false)
    {
        _Opening++;
        _Busy = false;
        _Existing = existing;
        _Step = 0;
        _Name = existing?.Name ?? "";
        _Description = existing?.Description ?? "";
        _ApiUrl = existing?.ApiUrl ?? "";
        _Fallbacks = [.. existing?.FallbackUrls ?? []];
        if (!string.IsNullOrWhiteSpace(addFallback) && _Fallbacks.Count < ProxmoxValidator.MaxFallbackUrls && !_Fallbacks.Contains(addFallback))
            _Fallbacks.Add(addFallback);
        _TokenId = existing?.TokenId ?? "";
        _TokenSecret = "";
        _ShowSecret = false;
        ResetTokenAuto();
        _Fingerprint = existing?.TlsFingerprint ?? "";
        _CaPem = existing?.TlsCaCertificate ?? "";
        // New datacenter: the cluster CA (a PBS has none: fingerprint of its self-signed certificate).
        _Tls = existing switch
        {
            null => IsPbs ? TlsChoice.Pin : TlsChoice.Ca,
            { TlsCaCertificate: not null } => TlsChoice.Ca,
            { TlsFingerprint: not null } => TlsChoice.Pin,
            { VerifyTls: true } => TlsChoice.Verify,
            // Saved with "do not verify": the test shows its certificate, to compare then pin.
            _ => TlsChoice.Pin
        };
        DescribeCa();
        _Protection = existing?.Protection ?? DatacenterProtection.Production;
        _ArmingMinutes = await _Settings.GetIntegerAsync(SecuritySettings.ArmingMinutes);
        (_RamWarning, _RamCritical) = (existing?.HealthThresholds.RamWarningPercent, existing?.HealthThresholds.RamCriticalPercent);
        _OwnRam = _RamWarning is not null || _RamCritical is not null;
        _ConnectionOpen = true;
        _MoreOpen = false;
        _RamOpen = false;
        _GlobalRamWarning = await _Settings.GetIntegerAsync(HealthSettings.NodeRamPercent);
        _GlobalRamCritical = await _Settings.GetIntegerAsync(HealthSettings.NodeRamCriticalPercent);
        _RamCeiling = await _Settings.GetIntegerAsync(MaintenanceSettings.RamCeilingPercent);
        var defaults = existing?.BackupDefaults ?? new BackupDefaultsDto();
        _BackupStorage = defaults.Storage ?? "";
        _BackupMode = defaults.Mode?.ToString() ?? "";
        _BackupCompression = defaults.Compression?.ToString() ?? "";
        _BackupStorages = null;
        _BackupStoragesError = null;
        _Test = null;
        ForgetRefusal();
        _ValidationError = null;
        _RevealFeedback = false;
        StateHasChanged();
        await _Js.InvokeVoidAsync("dialogHelper.showModal", _DialogRef);
        if (IsPbs)
            await _Place.OpenAsync(new PlaceForm(PlaceFormKind.Pbs), existing?.Id, existing?.Name ?? "");
        if (existing is not null && !IsPbs)
            await LoadBackupStoragesAsync(existing.Id);
        if (testNow && existing is not null)
        {
            await TestOrLookAsync();
            StateHasChanged();
        }
    }

    /// <summary>Datacenter storages that accept backups (PBS first), for choosing the default.</summary>
    private async Task LoadBackupStoragesAsync(string datacenterId)
    {
        var response = await _Api.GetBackupStoragesAsync(datacenterId);
        // Window reopened on another datacenter during the reading: this list is not its own.
        if (_Existing?.Id != datacenterId)
            return;
        (_BackupStorages, _BackupStoragesError) = response.Success ? (response.Data ?? [], (ErrorDetail?)null) : (null, response.Error);
        StateHasChanged();
    }

    /// <summary>
    ///     Choice of the default storage: none, the storages read, and the saved storage if it is no longer among them (so as not to erase it
    ///     without saying so).
    /// </summary>
    private IReadOnlyList<SelectOption<string>> BackupStorageOptions
    {
        get
        {
            List<SelectOption<string>> options =
            [
                new("", T("Aucun (seul PBS du nœud, sinon le premier)")),
                .. (_BackupStorages ?? []).Select(s => new SelectOption<string>(s.Storage, s.Storage) { Hint = BackupStorageHint(s) })
            ];
            if (_BackupStorage.Length > 0 && _BackupStorages?.All(s => s.Storage != _BackupStorage) != false)
                options.Add(new SelectOption<string>(_BackupStorage, _BackupStorage) { Hint = _BackupStorages is null ? null : T("introuvable sur le datacenter") });
            return options;
        }
    }

    private static string BackupStorageHint(DatacenterBackupStorageDto storage) =>
        (storage.IsPbs ? T("PBS, datastore {0}{1}", storage.Datastore, (string.IsNullOrEmpty(storage.Namespace) ? "" : T(", namespace {0}", storage.Namespace))) : storage.Type)
        + (storage.MissingOn.Count > 0 ? T(" — absent de {0}", ObjectList.Values(storage.MissingOn)) : "");

    /// <summary>Default backup entered (existing PVE datacenter; null: unchanged on the API side).</summary>
    private BackupDefaultsDto? BackupDefaults() => IsPbs || _Existing is null
        ? null
        : new BackupDefaultsDto
        {
            Storage = string.IsNullOrWhiteSpace(_BackupStorage) ? null : _BackupStorage,
            Mode = Enum.TryParse<BackupMode>(_BackupMode, out var mode) ? mode : null,
            Compression = Enum.TryParse<BackupCompression>(_BackupCompression, out var compression) ? compression : null
        };

    private DatacenterUpsertRequest Request() => new()
    {
        Name = _Name.Trim(),
        Description = _Description.Trim(),
        ApiUrl = _ApiUrl.Trim(),
        FallbackUrls = ProxmoxValidator.NormalizeFallbackUrls(_Fallbacks),
        TokenId = _TokenId.Trim(),
        TokenSecret = TextRules.NullIfBlank(_TokenSecret),
        TlsFingerprint = _Tls == TlsChoice.Pin && !string.IsNullOrWhiteSpace(_Fingerprint) ? _Fingerprint.Trim() : null,
        TlsCaCertificate = _Tls == TlsChoice.Ca && !string.IsNullOrWhiteSpace(_CaPem) ? _CaPem.Trim() : null,
        Protection = _Protection,
        BackupDefaults = BackupDefaults(),
        HealthThresholds = IsPbs ? null : RamThresholds(),
        ConfirmName = TextRules.NullIfBlank(_ConfirmName),
        Module = _Place.Module
    };

    /// <summary>What confirms an addition goes with the address that was refused, never with the next one.</summary>
    private void ForgetRefusal() => (_SaveError, _ToArm, _ConfirmName) = (null, null, "");

    /// <summary>First production, when arming one lets this addition through.</summary>
    private async Task<OperationTarget?> ProductionToArmAsync(string name, ErrorDetail? error)
    {
        if (_Existing is not null || error?.Code != ApiErrorCodes.DatacenterLocked)
            return null;
        var all = (await _Api.GetDatacentersAsync()).Data ?? [];
        return ProductionArmingRules.ToArm(all, d => d.Protection) is [var dc, ..]
            ? new OperationTarget(new DatacenterRef(dc.Id, dc.Name, dc.Protection), name, Passkey: PasskeyPlan.ForAudit(AuditActions.Create))
            : null;
    }

    /// <summary>
    ///     Edit that changes the address (URL, fallback URL) or the TLS policy: the saved secret will not be sent to it, it
    ///     has to be entered again (the API checks this again).
    /// </summary>
    private bool DestinationChanged => _Existing is { HasTokenSecret: true } existing && !ProxmoxValidator.KeepsDestination(existing, Request());

    /// <summary>CA mode: the CA is mandatory, and must be a readable certificate authority certificate.</summary>
    private string? CaError(DatacenterUpsertRequest request) =>
        _Tls != TlsChoice.Ca ? null : request.TlsCaCertificate is null ? Messages.PointsEntree_Ui_CaRequired : ProxmoxValidator.TlsCaCertificate(request.TlsCaCertificate);

    private void DescribeCa()
    {
        _CaInfo = CaCertificatePem.Describe(_CaPem);
        _CaError = string.IsNullOrWhiteSpace(_CaPem) || _CaInfo.Count > 0 ? null : ProxmoxValidator.TlsCaCertificate(_CaPem);
    }

    private Task TestOrLookAsync() => _Place.IsKept ? LookAsync(Then.Test) : TestAsync();

    /// <summary>The certificate of a PBS, read by its module: goes on at once when it is recognised or already pinned, otherwise once the person has compared it.</summary>
    private async Task LookAsync(Then then)
    {
        _RevealFeedback = true;
        if (IsBusy)
            return;
        _Then = then;
        var request = Request();
        _ValidationError = _Place.Refusal ?? ProxmoxValidator.ApiUrl(request.ApiUrl, AllowsHttp);
        if (_ValidationError is not null)
            return;
        switch (await _Place.LookAsync(request.ApiUrl, _Tls == TlsChoice.Pin ? _Fingerprint : null))
        {
            case PlaceLook.Trusted:
                (_Tls, _Fingerprint) = (TlsChoice.Verify, "");
                await GoOnAsync();
                break;
            case PlaceLook.Same:
                await GoOnAsync();
                break;
        }
    }

    private Task AgreedAsync(PlacePrintDto print)
    {
        (_Tls, _Fingerprint) = (TlsChoice.Pin, print.Certificate ?? "");
        _Place.Back();
        return GoOnAsync();
    }

    private Task GoOnAsync()
    {
        switch (_Then)
        {
            case Then.Test:
                return TestAsync();
            case Then.Save:
                return SendAsync();
            default:
                _Step = 3;
                return Task.CompletedTask;
        }
    }

    private async Task TestAsync()
    {
        _RevealFeedback = true;
        var request = Request();
        _ValidationError = ProxmoxValidator.ApiUrl(request.ApiUrl, AllowsHttp)
                           ?? ProxmoxValidator.FallbackUrls(request.ApiUrl, request.FallbackUrls, AllowsHttp)
                           ?? ProxmoxValidator.TokenId(request.TokenId)
                           ?? ProxmoxValidator.TlsFingerprint(request.TlsFingerprint)
                           ?? CaError(request)
                           ?? ProxmoxValidator.StoredSecretDestination(_Existing, request);
        if (_ValidationError is not null)
            return;

        _Busy = true;
        _Test = null;
        ForgetRefusal();
        // Without an entered fingerprint, the test verifies the certificate: a self-signed one fails at the TLS handshake, BEFORE
        // the request is sent (so the secret never goes to an unauthenticated server), and the fingerprint
        // presented is still read so it can be compared then pinned. Each entry URL is tested.
        var testRequest = new ConnectionTestRequest { DatacenterId = _Existing?.Id, Settings = request };
        var opening = _Opening;
        var response = IsPbs ? await _Api.TestPbsConnectionAsync(testRequest) : await _Api.TestConnectionAsync(testRequest);
        if (opening != _Opening)
            return;
        _Busy = false;
        _Test = response.Data ?? new ConnectionTestResult { Success = false, ErrorMessage = response.Error?.Message, TechnicalDetails = response.Error?.TechnicalDetails };
        _TestedFingerprint = request.TlsFingerprint;
        _TestedStandard = request is { TlsFingerprint: null, TlsCaCertificate: null };
        _ConnectionOpen |= !_Test.Success;
    }

    private async Task PinAndRetestAsync(string fingerprint)
    {
        _Fingerprint = fingerprint;
        await TestAsync();
    }

    /// <summary>Recognized certificate (Let's Encrypt or equivalent): "Check" mode, fingerprint cleared, new test.</summary>
    private async Task VerifyAndRetestAsync()
    {
        _Tls = TlsChoice.Verify;
        _Fingerprint = "";
        await TestAsync();
    }

    /// <summary>A PBS kept by its module that moves shows its certificate first.</summary>
    private async Task SaveAsync()
    {
        _RevealFeedback = true;
        if (_Place.IsKept && _Existing is { } existing && ProxmoxValidator.NormalizeUrl(existing.ApiUrl) != ProxmoxValidator.NormalizeUrl(_ApiUrl))
            await LookAsync(Then.Save);
        else
            await SendAsync();
    }

    private async Task SendAsync()
    {
        _RevealFeedback = true;
        if (_Busy)
            return;

        var request = Request();
        _ValidationError = ProxmoxValidator.Datacenter(request, _Existing is null, AllowsHttp)
                           ?? (_Tls == TlsChoice.Pin && request.TlsFingerprint is null ? Messages.Ui_Datacenter_FingerprintRequired : null)
                           ?? CaError(request)
                           ?? PbsValidator.BackupDefaults(request.BackupDefaults)
                           ?? RamThresholdRules.Validate(request.HealthThresholds, (int)_GlobalRamWarning, (int)_GlobalRamCritical)
                           ?? ProxmoxValidator.StoredSecretDestination(_Existing, request);
        // RAM thresholds refused: their collapsed block opens, the error shows below the fields.
        _RamOpen |= RamError is not null;
        if (_ValidationError is not null)
            return;

        _Busy = true;
        ForgetRefusal();
        var opening = _Opening;
        // Production armed by passkey: taking it out of production is signed at the moment of saving, for this change only.
        if (_Existing is { Protection: DatacenterProtection.Production, Arming.Passkey: true } && request.Protection != DatacenterProtection.Production)
        {
            (var signature, _SaveError) = await PasskeyBrowser.SignLeavingProductionAsync(_Api, _Js, _Existing.Id);
            if (opening != _Opening)
                return;
            if (signature is null)
            {
                _Busy = false;
                return;
            }

            request = request with { Signature = signature };
        }

        var existing = _Existing;
        var response = (existing, IsPbs) switch
        {
            (_, true) when _Place.IsKept => await PlaceChanges.SendAsync(_Api, _Dialogs, T("Enregistrer {0}", request.Name), SendPbsAsync),
            (_, true) => await SendPbsAsync(),
            (null, _) => await ModuleSigning.SendAsync(_Api, _Js, () => _Api.CreateDatacenterAsync(request)),
            _ => await _Api.UpdateDatacenterAsync(existing.Id, request)
        };
        var toArm = await ProductionToArmAsync(request.Name, response.Error);
        if (opening != _Opening)
        {
            // Opened again meanwhile: the new window stays as it is; a refusal is said by a toast, a success reads the page again.
            if (response.Success)
                await OnSaved.InvokeAsync();
            else
                _Toasts.ShowError(response.Error, request.Name);
            return;
        }

        _Busy = false;

        if (!response.Success || response.Data is null)
        {
            (_SaveError, _ToArm) = (response.Error, toArm);
            return;
        }

        var message = (_Existing is null, IsPbs) switch
        {
            (true, true) => Messages.Ui_Pbs_Created,
            (true, false) => Messages.Ui_Datacenter_Created,
            (false, true) => Messages.Ui_Pbs_Saved,
            _ => Messages.Ui_Datacenter_Saved
        };
        _RevealFeedback = false;
        _Toasts.ShowSuccess(string.Format(CultureInfo.CurrentCulture, message, response.Data.Name));
        await CloseAsync();
        await OnSaved.InvokeAsync();
        return;

        Task<ApiResponse<DatacenterDto>> SendPbsAsync() => existing is null ? _Api.CreatePbsServerAsync(request) : _Api.UpdatePbsServerAsync(existing.Id, request);
    }

    /// <summary>Closing (Cancel, cross, after saving): the typed token secret and the root password do not stay in the page.</summary>
    private async Task CloseAsync()
    {
        ForgetSecrets();
        await _Js.InvokeVoidAsync("dialogHelper.close", _DialogRef);
    }

    /// <summary>Any closing, Escape included (native closing of the dialog).</summary>
    private void ForgetSecrets()
    {
        // An answer still on its way (token just created) no longer fills the closed window.
        _Opening++;
        _Place.Close();
        ForgetRootSecrets();
        _TokenSecret = "";
    }
}
