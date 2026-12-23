using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Services.Auth;

/// <summary>
///     Screens of the first installation wizard on the interface side: reading of the uploaded files (logo, theme, presets, certificate),
///     checking of each screen before the next one (the pure rules are in <see cref="FirstLaunchRules" />) and storing of the provided certificate.
/// </summary>
internal static class InstallationStepRules
{
    /// <summary>Name of the files of the provided certificate, in the interface TLS folder (the PFX, and its randomly drawn password).</summary>
    public const string ProvidedCertificate = TlsCertificateProvider.ProvidedFile;

    public const string ProvidedPassword = TlsCertificateProvider.ProvidedPasswordFile;

    /// <summary>Reads what the browser has just sent: files and secrets go to the store, a refused file leaves its error on the form.</summary>
    public static async Task<FirstLaunchForm> ReadUploadsAsync(FirstLaunchForm form, IFormCollection posted, InstallationUploads uploads, TimeProvider time,
        CancellationToken ct)
    {
        if (posted.Files.GetFile("logoFile") is { Length: > 0 } logo)
        {
            var bytes = await ReadAtMostAsync(logo, BrandRules.LogoMaxBytes + 1, ct);
            var (_, error) = BrandRules.CheckLogo(bytes);
            form = error is null
                ? form with { Logo = Convert.ToBase64String(bytes), LogoName = Path.GetFileName(logo.FileName) }
                : form.WithError("logo", error);
        }

        // Theme from the list checked after an imported zip (the radios then appear unchecked): the zip is no longer wanted.
        if (posted.Files.GetFile("skinFile") is not { Length: > 0 } && !string.IsNullOrEmpty(posted["skin"]) && form.SkinZip.Length > 0)
        {
            uploads.Remove(form.SkinZip);
            form = form with { SkinZip = "", SkinZipName = "" };
        }

        if (posted.Files.GetFile("skinFile") is { Length: > 0 } skin)
        {
            var max = (long)double.Parse(SecuritySettings.ThemeMaxMegabytes.Default, CultureInfo.InvariantCulture) * 1024 * 1024;
            var bytes = await ReadAtMostAsync(skin, max + 1, ct);
            var reading = bytes.Length > max ? null : ThemePackage.Read(bytes, max);
            if (reading?.Manifest is null)
                form = form.WithError("skin", reading?.Error ?? Messages.FirstLaunch_Skin);
            else if (uploads.Put(bytes) is { } token)
            {
                uploads.Remove(form.SkinZip);
                form = form with { SkinZip = token, SkinZipName = Path.GetFileName(skin.FileName), Skin = "" };
            }
            else
                form = form.WithError("skin", Messages.FirstLaunch_StoreFull);
        }

        if (posted.Files.GetFile("presetFile") is { Length: > 0 } preset)
        {
            var bytes = await ReadAtMostAsync(preset, SettingsPreset.MaxBytes + 1, ct);
            var reading = SettingsPreset.Parse(System.Text.Encoding.UTF8.GetString(bytes));
            if (reading.Error is { } presetError)
                form = form.WithError("preset", string.Format(CultureInfo.CurrentCulture, Messages.FirstLaunch_Preset, presetError));
            else if (uploads.Put(bytes) is { } token)
            {
                uploads.Remove(form.Preset);
                form = form with { Preset = token, PresetName = Path.GetFileName(preset.FileName) };
            }
            else
                form = form.WithError("preset", Messages.FirstLaunch_StoreFull);
        }

        if (posted.Files.GetFile("certFile") is { Length: > 0 } certificate)
        {
            var certBytes = await ReadAtMostAsync(certificate, InstallationCertificate.MaxBytes + 1, ct);
            byte[]? keyBytes = posted.Files.GetFile("keyFile") is { Length: > 0 } key ? await ReadAtMostAsync(key, InstallationCertificate.MaxBytes + 1, ct) : null;
            var reading = InstallationCertificate.Read(certBytes, keyBytes, posted["certPassword"], time.GetUtcNow());
            if (!reading.Ok)
                form = form.WithError("cert", reading.Error);
            else if (uploads.Put(reading.Pfx!) is not { } pfx)
                form = form.WithError("cert", Messages.FirstLaunch_StoreFull);
            else if (uploads.PutText(reading.Password!) is not { } pass)
            {
                uploads.Remove(pfx);
                form = form.WithError("cert", Messages.FirstLaunch_StoreFull);
            }
            else
            {
                uploads.Remove(form.CertPfx);
                uploads.Remove(form.CertPass);
                form = form with
                {
                    CertPfx = pfx, CertPass = pass, CertSubject = reading.Subject ?? "",
                    CertNotAfter = reading.NotAfter?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""
                };
            }
        }

        // Typed secrets: kept in the store, never sent back in the page; an empty field keeps the previous one.
        form = Secret(form, posted["secret"], uploads, f => f.ProviderSecret, (f, t) => f with { ProviderSecret = t });
        return Secret(form, posted["dirPwd"], uploads, f => f.DirPassword, (f, t) => f with { DirPassword = t });
    }

    // Store full: the secret is not kept and the Connection screen says so, instead of a "secret missing" at the end.
    private static FirstLaunchForm Secret(FirstLaunchForm form, string? typed, InstallationUploads uploads, Func<FirstLaunchForm, string> get,
        Func<FirstLaunchForm, string, FirstLaunchForm> set)
    {
        if (string.IsNullOrEmpty(typed))
            return form;
        if (uploads.PutText(typed) is not { } token)
            return form.WithError("signIn", Messages.FirstLaunch_StoreFull);
        uploads.Remove(get(form));
        return set(form, token);
    }

    /// <summary>
    ///     Checks the fields of the displayed screen (file errors already read stay); the password of the first account, once
    ///     valid, goes to the store.
    /// </summary>
    public static FirstLaunchForm Validate(FirstLaunchForm form, InstallationUploads uploads, string? password, string? confirm)
    {
        switch (form.Step)
        {
            case InstallationStep.Brand:
                form = form.WithError("name", FirstLaunchRules.NameError(form.Name))
                    .WithError("language", FirstLaunchRules.LanguageError(form.Language))
                    .WithError("skin", form.SkinZip.Length > 0 ? null : SkinError(form));
                break;

            case InstallationStep.SignIn:
                form = form.WithError("signIn", FirstLaunchRules.SignInError(form.SignIn, form.ProviderRequest(uploads), form.DirectoryRequest(uploads)));
                break;

            case InstallationStep.Account:
                // Back to the screen without retyping anything: the already accepted password stays.
                if (string.IsNullOrEmpty(password) && string.IsNullOrEmpty(confirm) && uploads.Get(form.Password) is not null)
                    return form.WithError("login", FirstLaunchRules.AccountErrors(form.Login, "x", "x").Login);
                var (login, pass, same) = FirstLaunchRules.AccountErrors(form.Login, password, confirm);
                form = form.WithError("login", login).WithError("pw", pass).WithError("pwConfirm", same);
                if (form.Errors.Count == 0 && uploads.PutText(password!) is { } token)
                {
                    uploads.Remove(form.Password);
                    form = form with { Password = token };
                }
                else if (form.Errors.Count == 0)
                    form = form.WithError("pw", Messages.FirstLaunch_StoreFull);

                break;

            case InstallationStep.Address:
                form = form.WithError("address", FirstLaunchRules.AddressError(form.Address))
                    .WithError("httpsMode", FirstLaunchRules.HttpsModeError(form.HttpsMode))
                    .WithError("httpsNames", form.HttpsMode == InstallationSettings.HttpsAuto ? FirstLaunchRules.HttpsNamesError(form.HttpsNames) : null)
                    .WithError("proxies", FirstLaunchRules.ProxiesError(form.HttpsMode, form.HttpsMode == InstallationSettings.HttpsOff ? form.Proxies : ""))
                    .WithError("cert", form.HttpsMode == InstallationSettings.HttpsFile && form.CertPfx.Length == 0 && form.Error("cert") is null
                        ? Messages.FirstLaunch_CertificateRequired
                        : null);
                // The tunnel address follows the application address as long as the connectors of other sites are not chosen.
                if (form.Errors.Count == 0 && (!form.Remote || form.TunnelAddress.Length == 0))
                    form = form with { TunnelAddress = FirstLaunchRules.TunnelAddressFor(form.Address) };
                break;

            case InstallationStep.Connectors:
                form = form.WithError("tunnelAddress", FirstLaunchRules.ConnectorsError(form.Remote, form.TunnelAddress));
                break;
        }

        return form;
    }

    private static string? SkinError(FirstLaunchForm form) =>
        FirstLaunchRules.SkinError(form.Skin)
        ?? (form.Skin.Length > 0 && form.Skins.Count > 0 && form.Skins.All(s => s.Id != form.Skin) ? Messages.FirstLaunch_Skin : null);

    /// <summary>
    ///     Places the provided certificate in the interface TLS folder under staging names specific to this request (PFX and password,
    ///     permissions 600 from creation, atomic write): nothing is served before the API has accepted the installation code
    ///     (<see cref="CommitCertificate" /> after "Finish", <see cref="DiscardCertificate" /> otherwise). Null if the folder is not
    ///     writable or if the store has lost the certificate.
    /// </summary>
    public static PendingCertificate? StoreCertificate(FirstLaunchForm form, InstallationUploads uploads, IConfiguration configuration, ILogger logger)
    {
        if (uploads.Get(form.CertPfx) is not { } pfx || uploads.Get(form.CertPass) is not { } pass)
            return null;
        var directory = configuration["Tls:Directory"] is { Length: > 0 } d ? d : TlsCertificateProvider.DefaultDirectory;
        var suffix = "." + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) + PendingSuffix;
        var pending = new PendingCertificate(Path.Combine(directory, ProvidedPassword), Path.Combine(directory, ProvidedCertificate), suffix);
        try
        {
            TlsCertificateProvider.WritePrivate(pending.PasswordPath + suffix, pass);
            TlsCertificateProvider.WritePrivate(pending.CertificatePath + suffix, pfx);
            return pending;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Premier lancement : certificat fourni non rangé dans {Directory}", directory);
            DiscardCertificate(pending, logger);
            return null;
        }
    }

    /// <summary>Suffix of the staging names of a provided certificate (never read by <see cref="TlsCertificateProvider" />).</summary>
    public const string PendingSuffix = ".attente";

    /// <summary>
    ///     Installation accepted: the pending certificate takes the served names, password first then PFX (the PFX is what the interface
    ///     looks for: never a new PFX with the old password). False if the folder refuses.
    /// </summary>
    public static bool CommitCertificate(PendingCertificate pending, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(pending);
        try
        {
            File.Move(pending.PasswordPath + pending.Suffix, pending.PasswordPath, overwrite: true);
            File.Move(pending.CertificatePath + pending.Suffix, pending.CertificatePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Premier lancement terminé : certificat fourni non mis en service dans {Directory}", Path.GetDirectoryName(pending.CertificatePath));
            DiscardCertificate(pending, logger);
            return false;
        }
    }

    /// <summary>Installation refused (wrong code, expired…) or interrupted: the staging files are deleted.</summary>
    public static void DiscardCertificate(PendingCertificate pending, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(pending);
        foreach (var path in (string[])[pending.CertificatePath + pending.Suffix, pending.PasswordPath + pending.Suffix])
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Folder became unreadable: nothing served for all that (staging name).
                logger.LogWarning(ex, "Premier lancement : fichier d'attente {Path} non effacé", path);
            }
        }
    }

    /// <summary>
    ///     What the request would have the server keep (uploaded file, typed secret or password): the installation code is then
    ///     checked again first, so that a visitor without a code does not fill the store.
    /// </summary>
    public static bool Keeps(IFormCollection posted)
    {
        ArgumentNullException.ThrowIfNull(posted);
        return posted.Files.Any(f => f.Length > 0)
               || _SecretFields.Any(field => !string.IsNullOrEmpty(posted[field]));
    }

    private static readonly string[] _SecretFields = ["secret", "dirPwd", "pw", "pwConfirm"];

    /// <summary>Reads at most <paramref name="limit" /> bytes: a file that is too large is refused without being loaded entirely.</summary>
    private static async Task<byte[]> ReadAtMostAsync(IFormFile file, long limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await using var stream = file.OpenReadStream();
        var chunk = new byte[81920];
        int read;
        while (buffer.Length < limit && (read = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, limit - buffer.Length)), ct)) > 0)
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
        return buffer.ToArray();
    }
}

/// <summary>Provided certificate placed under staging names: served paths and suffix of the staging names.</summary>
internal sealed record PendingCertificate(string PasswordPath, string CertificatePath, string Suffix);
