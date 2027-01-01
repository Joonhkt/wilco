using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Wilco.Pages.Infrastructure;

/// <summary>
///     "wilco creates the token" (Token step of a new datacenter): root account, password, one-time code if
///     Proxmox asks for it; "I'll do it myself" keeps the previous commands. Password and code are cleared as soon as the response arrives and on closing;
///     the secret of the created token stays in the circuit (server), never in the page.
/// </summary>
public sealed partial class DatacenterFormDialog
{
    private bool _TokenManual;
    private string _RootAccount = "root@pam";
    private string _RootPassword = "";
    private string _RootOtp = "";
    private bool _NeedOtp;
    private PveTokenAccess _TokenAccess = PveTokenAccess.Manage;
    private TokenBootstrapResult? _Bootstrap;

    /// <summary>API address for which the created token was made: another address makes it obsolete.</summary>
    private string? _BootstrapUrl;
    private string? _CertToCheck;
    private string? _TokenRole;
    private string? _TokenLaboRole;

    /// <summary>Token step of a new Proxmox VE datacenter, without "I'll do it myself": wilco creates the token.</summary>
    private bool TokenAuto => IsWizard && !IsPbs && !_TokenManual;

    private static IReadOnlyList<(PveTokenAccess Access, string Label)> AccessChoices =>
    [
        (PveTokenAccess.ReadOnly, T("Lecture seule")), (PveTokenAccess.Manage, T("Gestion par {app}")), (PveTokenAccess.ManageAndLabo, T("Gestion + Labo {app}"))
    ];

    private void ResetTokenAuto()
    {
        _TokenManual = false;
        _RootAccount = "root@pam";
        ForgetRootSecrets();
        _NeedOtp = false;
        _TokenAccess = PveTokenAccess.Manage;
        _Bootstrap = null;
        _BootstrapUrl = null;
        _CertToCheck = null;
        _TokenRole = null;
        _TokenLaboRole = null;
    }

    /// <summary>
    ///     "I'll do it myself": the typed password and code do not stay in the circuit. Token already created: nothing (the manual screen
    ///     would put its secret in the page's "Token secret" field).
    /// </summary>
    private void UseManualToken()
    {
        if (_Bootstrap is { Status: TokenBootstrapStatus.Created })
            return;
        _TokenManual = true;
        ForgetRootSecrets();
    }

    private void ForgetRootSecrets()
    {
        _RootPassword = "";
        _RootOtp = "";
    }

    /// <summary>API address changed since the token was created: the created token (and its secret) was for the old one, it is forgotten.</summary>
    private void DropTokenOfOtherUrl()
    {
        if (_Bootstrap is not { Status: TokenBootstrapStatus.Created } || string.Equals(_BootstrapUrl, _ApiUrl.Trim(), StringComparison.Ordinal))
            return;
        _Bootstrap = null;
        _BootstrapUrl = null;
        _TokenSecret = "";
    }

    /// <summary>Token step in automatic mode: the token must have been created.</summary>
    private string? TokenAutoError() => _Bootstrap is { Status: TokenBootstrapStatus.Created } ? null : T("Créez le jeton, ou passez par « Le faire moi-même ».");

    private async Task CreateTokenAsync()
    {
        _RevealFeedback = true;
        if (_Busy)
            return;
        if (string.IsNullOrWhiteSpace(_TokenId))
            _TokenId = AppIdentity.ProposedTokenId(false);
        var settings = Request() with { TokenSecret = null };
        _ValidationError = ProxmoxValidator.TokenId(settings.TokenId)
                           ?? (string.IsNullOrEmpty(_RootPassword) ? T("Le mot de passe du compte est obligatoire.") : null)
                           ?? (_NeedOtp && string.IsNullOrWhiteSpace(_RootOtp) ? T("Tapez le code à usage unique.") : null);
        if (_ValidationError is not null)
            return;

        _Busy = true;
        _SaveError = null;
        var opening = _Opening;
        var response = await _Api.BootstrapTokenAsync(new TokenBootstrapRequest
        {
            Settings = settings, Account = _RootAccount.Trim(), Password = _RootPassword, Otp = _NeedOtp ? _RootOtp.Trim() : null, Access = _TokenAccess,
            Role = _TokenRole, LaboRole = _TokenLaboRole
        });
        // Opened again meanwhile: the token of the former entry does not fill the new one.
        if (opening != _Opening)
            return;
        _Busy = false;
        if (!response.Success || response.Data is not { } result)
        {
            _SaveError = response.Error;
            _RootOtp = "";
            return;
        }

        _Bootstrap = result;
        switch (result.Status)
        {
            case TokenBootstrapStatus.NeedOtp:
                _NeedOtp = true;
                break;
            case TokenBootstrapStatus.CertificateToCheck:
                _CertToCheck = result.ObservedFingerprint;
                break;
            case TokenBootstrapStatus.Created:
                _BootstrapUrl = settings.ApiUrl;
                _TokenId = result.TokenId;
                _TokenSecret = result.TokenSecret ?? "";
                _Bootstrap = result with { TokenSecret = null };
                _NeedOtp = false;
                ForgetRootSecrets();
                break;
        }
    }

    /// <summary>Fingerprint verified in Proxmox: pinned (reused at the Certificate step), then a new attempt.</summary>
    private async Task AcceptFingerprintAsync(string fingerprint)
    {
        _Tls = TlsChoice.Pin;
        _Fingerprint = fingerprint;
        _CertToCheck = null;
        await CreateTokenAsync();
    }

    /// <summary>Role of that name with other privileges: new attempt with the proposed free name ("Wilco-2", "WilcoLabo-2").</summary>
    private async Task UseSuggestedRoleAsync(string role)
    {
        if (TokenCommands.IsAppRole(role, TokenCommands.PveLaboRole))
            _TokenLaboRole = role;
        else
            _TokenRole = role;
        _Bootstrap = null;
        await CreateTokenAsync();
    }

    private async Task UseSuggestedAsync(string tokenId)
    {
        _TokenId = tokenId;
        _Bootstrap = null;
        await CreateTokenAsync();
    }
}
