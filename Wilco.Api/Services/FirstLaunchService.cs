using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Services.Connexion;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     First launch (empty database, local accounts): as long as the database is not installed (<see cref="FirstLaunchRules.IsInstalled" />),
///     a random installation code is written to the logs at startup; only whoever reads it can complete the interface assistant,
///     which creates the first account (Infra admin on all) and saves name, logo and settings. The code is only kept as a hash, in memory,
///     never returned: single use, limited lifetime and attempts (<see cref="FirstLaunchRules" />), "strict" rate on top. An installed
///     database never reopens the assistant: "systeme.premier-lancement" marker in the database (unique key: never twice), and any database
///     from before the assistant that already has an account, a person, a role or a datacenter counts as installed.
/// </summary>
public interface IFirstLaunchService
{
    /// <summary>Does the assistant have to be run? Never in Dev mode (automatic sign-in).</summary>
    Task<bool> IsPendingAsync(CancellationToken ct);

    /// <summary>Checks the entered code, without consuming it; refusal (wrong, expired, too many attempts, already installed) as <see
    /// cref="ApiException" />.</summary>
    Task VerifyAsync(string? code, string? ip, CancellationToken ct);

    /// <summary>Trial of the provider or directory entered at the Sign-in step (code checked first, nothing is saved).</summary>
    Task<SignInTestResultDto> TestSignInAsync(FirstLaunchSignInTestRequest request, string? ip, CancellationToken ct);

    /// <summary>Values in use to suggest first (installation preset or defaults); refusal (already installed) as <see cref="ApiException" />.</summary>
    Task<FirstLaunchDefaultsDto> DefaultsAsync(CancellationToken ct);

    /// <summary>"Finish": rechecks everything, creates the local emergency account, saves brand, sign-in, address and connectors, consumes
    /// the code.</summary>
    Task<FirstLaunchResultDto> CompleteAsync(FirstLaunchRequest request, string? ip, CancellationToken ct);
}

internal sealed class FirstLaunchService(
    IDbContextFactory<WilcoDbContext> contexts,
    ISettingsService settings,
    IBrandService brand,
    IAuditService audit,
    IAccessResolver access,
    IThemeService themes,
    ISignInMethodStore signInMethods,
    ISignInService signIn,
    IOptions<AuthenticationModeOptions> authOptions,
    TimeProvider time,
    ILogger<FirstLaunchService> logger) : IFirstLaunchService, IHostedService, IDisposable
{
    /// <summary>Marker of the completed first launch (reserved row of the settings table, never a setting).</summary>
    internal const string DoneMarker = SettingsService.SystemPrefix + "premier-lancement";

    /// <summary>An empty database is re-read at most every few seconds (the sign-in page asks at each display).</summary>
    private static readonly TimeSpan _PendingCheck = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _Gate = new(1, 1);
    private volatile bool _Installed;
    private DateTimeOffset _CheckedAt = DateTimeOffset.MinValue;
    private byte[]? _CodeHash;
    private DateTimeOffset _CodeExpires;
    private int _Failures;

    /// <summary>The local emergency account is created whatever the sign-in method; Dev mode signs everyone in automatically.</summary>
    private bool Applicable => !authOptions.Value.IsDev;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!Applicable)
            return;
        await _Gate.WaitAsync(cancellationToken);
        try
        {
            if (await PendingLockedAsync(cancellationToken))
                await IssueAsync("au démarrage");
        }
        finally
        {
            _Gate.Release();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => _Gate.Dispose();

    public async Task<bool> IsPendingAsync(CancellationToken ct)
    {
        if (!Applicable || _Installed)
            return false;
        await _Gate.WaitAsync(ct);
        try
        {
            return await PendingLockedAsync(ct);
        }
        finally
        {
            _Gate.Release();
        }
    }

    public async Task<FirstLaunchDefaultsDto> DefaultsAsync(CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            await EnsurePendingLockedAsync(ct);
        }
        finally
        {
            _Gate.Release();
        }

        // Base theme first, then the shipped themes (imported at startup).
        var skins = (await themes.ListAsync(ct)).OrderByDescending(t => t.BuiltIn).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => new SkinChoiceDto(t.Id, t.Name)).ToList();
        return new FirstLaunchDefaultsDto
        {
            Name = settings.GetText(IdentitySettings.AppName), Language = settings.GetText(InterfaceSettings.Language), Skins = skins
        };
    }

    public async Task VerifyAsync(string? code, string? ip, CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            await EnsurePendingLockedAsync(ct);
            await CheckCodeLockedAsync(code, ip);
        }
        finally
        {
            _Gate.Release();
        }
    }

    public async Task<SignInTestResultDto> TestSignInAsync(FirstLaunchSignInTestRequest request, string? ip, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _Gate.WaitAsync(ct);
        try
        {
            await EnsurePendingLockedAsync(ct);
            await CheckCodeLockedAsync(request.Code, ip);
        }
        finally
        {
            _Gate.Release();
        }

        if (FirstLaunchRules.SignInError(request.Method, request.Provider, request.Directory) is { } error)
            throw ApiException.Validation(error);
        var user = new AppUser("premier-lancement", "premier-lancement", [], ip, null);
        if (request.Method == FirstLaunchSignIn.Directory)
        {
            var directory = await signIn.TestDirectoryAsync(request.Directory!, user, ct);
            return new SignInTestResultDto { Ok = directory.Ok, Summary = directory.Message };
        }

        return request.Method == FirstLaunchSignIn.Local
            ? new SignInTestResultDto { Ok = true }
            : await signIn.TestProviderAsync(new SignInProviderTestRequest { Provider = request.Provider! }, user, ct);
    }

    public async Task<FirstLaunchResultDto> CompleteAsync(FirstLaunchRequest request, string? ip, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _Gate.WaitAsync(ct);
        try
        {
            await EnsurePendingLockedAsync(ct);
            await CheckCodeLockedAsync(request.Code, ip);
            if (FirstLaunchRules.RequestError(request) is { } error)
                throw ApiException.Validation(error);
            var login = request.Login.Trim();
            if (AccountRules.ParseReservedLogins(authOptions.Value.ReservedLogins).Contains(login))
                throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Account_Error_ReservedLogin, login));
            byte[]? logo = null;
            if (!string.IsNullOrWhiteSpace(request.LogoBase64))
            {
                logo = Base64(request.LogoBase64, BrandRules.LogoMaxBytes) ?? throw ApiException.Validation(Messages.Brand_Logo_Refused);
                if (BrandRules.CheckLogo(logo).Error is { } logoError)
                    throw ApiException.Validation(logoError);
            }

            // Everything that can be refused is refused before the first write: theme, presets, chosen theme.
            var skinZip = await CheckSkinAsync(request, ct);
            var preset = string.IsNullOrWhiteSpace(request.PresetJson) ? null : SettingsPreset.Parse(request.PresetJson);
            if (preset?.Error is { } presetError)
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.FirstLaunch_Preset, presetError));

            // From here on everything is written: a closed window no longer leaves an installation half done (account created, choices lost).
            ct = CancellationToken.None;
            var now = time.GetUtcNow();
            var account = new UserRow
            {
                Id = Guid.NewGuid().ToString("N"), Login = login, DisplayName = login, PasswordHash = Entities.Services.LocalPasswordHasher.Hash(request.Password!),
                Enabled = true, CreatedAt = now, CreatedBy = "premier-lancement", PasswordChangedAt = now
            };
            var user = new AppUser(AccountRules.LocalPrefix + account.Id, login, [], ip, null);

            // The provider and the directory first (their secret goes to the vault): removed if the transaction fails.
            var undo = await AddSignInAsync(request, user, ct);
            try
            {
                // Account, role and marker in a single write: the marker's unique key refuses a second "Finish", even a simultaneous one.
                await using var db = await contexts.CreateDbContextAsync(ct);
                if (FirstLaunchRules.IsInstalled(await FactsAsync(db, ct)))
                {
                    _Installed = true;
                    throw ApiException.InvalidState(Messages.FirstLaunch_Done);
                }

                db.Users.Add(account);
                db.RoleAssignments.Add(new RoleAssignmentRow
                {
                    PrincipalType = PrincipalType.User, PrincipalId = account.Id, Profile = Profiles.AdminInfra, ScopeType = ScopeType.All, CreatedAt = now,
                    CreatedBy = "premier-lancement"
                });
                db.AppSettings.Add(new SettingRow { Key = DoneMarker, Value = now.ToString("O", CultureInfo.InvariantCulture), UpdatedAt = now, UpdatedBy = login });
                await db.SaveChangesAsync(ct);
            }
            catch
            {
                await undo();
                throw;
            }

            // Installed: no more code, no more assistant.
            _Installed = true;
            _CodeHash = null;
            access.Invalidate();
            await audit.LogAsync(user, AuditActions.UserCreate, AuditEntityTypes.User, account.Id,
                new AuditContext { EntityName = login, Detail = AuditDetail.Of(nameof(Messages.AuditText_FirstLaunch_Account), login) });
            await audit.LogAsync(user, AuditActions.RightGrant, AuditEntityTypes.User, account.Id,
                new AuditContext { EntityName = login, Detail = AuditDetail.Of(nameof(Messages.AuditText_FirstLaunch_Admin), Profiles.AdminInfra) });
            await audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Security, DoneMarker, new AuditContext
            {
                EntityName = "premier-lancement",
                Detail = AuditDetail.Of(nameof(Messages.AuditText_FirstLaunch_Finished), request.SignIn, PublicAddressRules.Normalize(request.PublicAddress) ?? "", request.HttpsMode,
                    request.RemoteConnectors)
            });

            // Presets first: the assistant's choices, written afterwards, take precedence.
            // A value refused only on writing (start/end pair, prod passkey without a passkey) is skipped and noted: the database is
            // already installed, the assistant's choices below must always be written.
            foreach (var entry in preset?.Values ?? [])
            {
                try
                {
                    await settings.SetAsync(entry.Definition.Key, entry.Value, user, ct);
                }
                catch (ApiException ex)
                {
                    logger.LogWarning("Premier lancement : préréglage {Key} refusé, passé : {Error}", entry.Definition.Key, ex.Message);
                }
            }
            await settings.SetAsync(IdentitySettings.AppName.Key, request.Name.Trim(), user, ct);
            await settings.SetAsync(InterfaceSettings.Language.Key, request.Language, user, ct);
            if (logo is not null)
                await brand.SetLogoAsync(logo, user, ct);
            await settings.SetAsync(InterfaceSettings.Theme.Key, await ApplySkinAsync(request, skinZip, user, ct), user, ct);
            await settings.SetAsync(SecuritySettings.PublicAddress.Key, PublicAddressRules.Normalize(request.PublicAddress)!, user, ct);
            await settings.SetAsync(SecuritySettings.WebHttpsMode.Key, request.HttpsMode, user, ct);
            await settings.SetAsync(SecuritySettings.WebCertificateNames.Key, request.HttpsNames.Trim(), user, ct);
            await settings.SetAsync(SecuritySettings.WebTrustedProxies.Key, request.TrustedProxies.Trim(), user, ct);
            await settings.SetAsync(InstallationSettings.TunnelOpen.Key, request.RemoteConnectors ? "true" : "false", user, ct);
            await settings.SetAsync(InstallationSettings.TunnelAddress.Key, request.RemoteConnectors ? request.TunnelAddress.Trim() : "", user, ct);
            logger.LogInformation("Premier lancement terminé : compte {Login} créé (Admin infra), connexion {Method}, depuis {Ip}", login, request.SignIn, ip);
            return new FirstLaunchResultDto { UserId = account.Id, Login = login, DisplayName = login };
        }
        finally
        {
            _Gate.Release();
        }
    }

    /// <summary>Uploaded theme: checked as on manual import (null if there is none); chosen theme: it must exist.</summary>
    private async Task<byte[]?> CheckSkinAsync(FirstLaunchRequest request, CancellationToken ct)
    {
        var maxBytes = settings.GetInteger(SecuritySettings.ThemeMaxMegabytes) * 1024 * 1024;
        if (!string.IsNullOrWhiteSpace(request.SkinZipBase64))
        {
            var zip = Base64(request.SkinZipBase64, maxBytes) ?? throw ApiException.Validation(Messages.FirstLaunch_Skin);
            if (ThemePackage.Read(zip, maxBytes) is { Manifest: null } reading)
                throw ApiException.Validation(reading.Error ?? Messages.FirstLaunch_Skin);
            return zip;
        }

        if (request.Skin.Length > 0 && request.Skin != ThemeTokens.BaseId && (await themes.ListAsync(ct)).All(t => t.Id != request.Skin))
            throw ApiException.Validation(Messages.FirstLaunch_Skin);
        return null;
    }

    /// <summary>Identifier of the default theme: the uploaded .zip (imported), the chosen theme, otherwise the base theme.</summary>
    private async Task<string> ApplySkinAsync(FirstLaunchRequest request, byte[]? zip, AppUser user, CancellationToken ct)
    {
        if (zip is null)
            return request.Skin.Length > 0 ? request.Skin : ThemeTokens.BaseId;
        try
        {
            return (await themes.AddAsync(zip, request.SkinZipName ?? "theme.zip", user, null, ct)).Id;
        }
        catch (ApiException ex)
        {
            // Name already taken by a shipped theme: keep that one. Nothing prevents the installation from finishing.
            logger.LogWarning(ex, "Premier lancement : thème envoyé non importé, thème de base gardé");
            return ThemeTokens.BaseId;
        }
    }

    /// <summary>Saves the chosen provider or directory; returns what is needed to remove them if what follows fails.</summary>
    private async Task<Func<Task>> AddSignInAsync(FirstLaunchRequest request, AppUser user, CancellationToken ct)
    {
        switch (request.SignIn)
        {
            case FirstLaunchSignIn.Entra or FirstLaunchSignIn.OpenId:
                var provider = await signInMethods.AddProviderAsync(request.Provider! with { Enabled = true }, user, ct);
                return () => signInMethods.DeleteProviderAsync(provider.Id, user, CancellationToken.None);
            case FirstLaunchSignIn.Directory:
                await signInMethods.SetDirectoryAsync(request.Directory! with { Enabled = true }, user, ct);
                return () => signInMethods.DeleteDirectoryAsync(user, CancellationToken.None);
            default:
                return () => Task.CompletedTask;
        }
    }

    /// <summary>Empty database? Re-read at most every <see cref="_PendingCheck" />; once installed, it stays so (never re-read again).</summary>
    private async Task<bool> PendingLockedAsync(CancellationToken ct)
    {
        if (_Installed)
            return false;
        var now = time.GetUtcNow();
        if (now - _CheckedAt < _PendingCheck)
            return true;
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (FirstLaunchRules.IsInstalled(await FactsAsync(db, ct)))
        {
            _Installed = true;
            _CodeHash = null;
            return false;
        }

        _CheckedAt = now;
        return true;
    }

    private async Task EnsurePendingLockedAsync(CancellationToken ct)
    {
        if (!Applicable || !await PendingLockedAsync(ct))
            throw ApiException.InvalidState(Messages.FirstLaunch_Done);
    }

    internal static async Task<InstallationFacts> FactsAsync(WilcoDbContext db, CancellationToken ct) => new(
        await db.AppSettings.AnyAsync(s => s.Key == DoneMarker, ct),
        await db.Users.AnyAsync(ct) ? 1 : 0,
        await db.ExternalPeople.AnyAsync(ct) ? 1 : 0,
        await db.RoleAssignments.AnyAsync(ct) ? 1 : 0,
        await db.Endpoints.AnyAsync(ct) ? 1 : 0);

    /// <summary>
    ///     Entered code: accepted (nothing changes), or refused. Expired, or wrong <see cref="FirstLaunchRules.MaxAttempts" /> times: replaced by a
    ///     new one, written to the logs. Each refusal and each new code are in the audit.
    /// </summary>
    private async Task CheckCodeLockedAsync(string? input, string? ip)
    {
        if (_CodeHash is null || time.GetUtcNow() >= _CodeExpires)
        {
            await IssueAsync("le précédent était périmé");
            throw ApiException.Validation(Messages.FirstLaunch_CodeExpired);
        }

        var code = FirstLaunchRules.Normalize(input);
        if (code is not null && CryptographicOperations.FixedTimeEquals(Hash(code), _CodeHash))
            return;
        _Failures++;
        logger.LogWarning("Premier lancement : code d'installation refusé ({Failures}/{Max})", _Failures, FirstLaunchRules.MaxAttempts);
        await audit.LogAsync(new AppUser("premier-lancement", "premier-lancement", [], ip, null), AuditActions.AccessDenied, AuditEntityTypes.Security, DoneMarker,
            new AuditContext
            {
                EntityName = "premier-lancement", Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_FirstLaunch_CodeWrong), _Failures, FirstLaunchRules.MaxAttempts, ip ?? "?")
            });
        if (_Failures < FirstLaunchRules.MaxAttempts)
            throw ApiException.Validation(Messages.FirstLaunch_CodeWrong);
        await IssueAsync("trop d'essais faux sur le précédent");
        throw ApiException.Validation(Messages.FirstLaunch_CodeRenewed);
    }

    /// <summary>New code, written to the logs (the only place where it appears); the old one is no longer valid. The fact alone is in the audit.</summary>
    private async Task IssueAsync(string reason)
    {
        var code = FirstLaunchRules.NewCode(RandomNumberGenerator.GetInt32);
        _CodeHash = Hash(code);
        _CodeExpires = time.GetUtcNow() + FirstLaunchRules.CodeLifetime;
        _Failures = 0;
        logger.LogWarning(
            "Premier lancement : ouvrez l'interface et saisissez le code d'installation {InstallCode} (valable {Minutes} min, {Reason})",
            FirstLaunchRules.Display(code), (int)FirstLaunchRules.CodeLifetime.TotalMinutes, reason);
        try
        {
            await audit.LogAsync(AppUser.System, AuditActions.SettingUpdate, AuditEntityTypes.Security, DoneMarker,
                new AuditContext { EntityName = "premier-lancement", Detail = AuditDetail.Of(nameof(Messages.AuditText_FirstLaunch_CodeIssued), reason) });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Premier lancement : nouveau code non inscrit à l'audit");
        }
    }

    private static byte[] Hash(string code) => SHA256.HashData(Encoding.UTF8.GetBytes(code));

    private static byte[]? Base64(string value, long maxBytes)
    {
        if (value.Length > maxBytes * 4 / 3 + 8)
            return null;
        var buffer = new byte[maxBytes + 3];
        return Convert.TryFromBase64String(value.Trim(), buffer, out var written) ? buffer[..written] : null;
    }
}
