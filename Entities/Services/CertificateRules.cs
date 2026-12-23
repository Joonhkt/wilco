using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>What the immediate check of a certificate read: subject, number of certificates, expiry, key; Error not null: refused.</summary>
public sealed record CertificateCheck(string? Subject, int Count, DateTimeOffset? NotAfter, int? DaysLeft, string? Fingerprint, string? Error)
{
    public bool Valid => Error is null;
}

/// <summary>Why a PBS certificate was not read: the text of the row depends on it.</summary>
public enum PbsReadFailure
{
    /// <summary>The PBS did not answer (connection, timeout) or answered something else: text for an unreachable PBS, reason in the log.</summary>
    Transport,
    /// <summary>TLS certificate of the PBS refused: wilco's TLS text.</summary>
    Tls,
    Forbidden,
    TokenRefused,
    ServerError
}

/// <summary>What the form's TLS box offers after a test in "Pin the fingerprint" mode (<see cref="CertificateRules.PinAdvice" />).</summary>
public enum TlsPinAdvice
{
    /// <summary>First test, self-signed certificate: compare then pin the fingerprint.</summary>
    Pin,
    /// <summary>Fingerprint different from the pinned one, certificate not trusted: replace it after checking.</summary>
    Replace,
    /// <summary>First test, trusted certificate: switch to "Verify" first, pin as a second choice.</summary>
    VerifyThenPin,
    /// <summary>Different fingerprint, trusted certificate (renewed): switch to "Verify" first, replace as a second choice.</summary>
    VerifyThenReplace
}

/// <summary>Certificates page: state of an expiry date, check of a PEM or PFX before import, check of an ACME request.</summary>
public static partial class CertificateRules
{
    /// <summary>
    ///     A self-signed certificate that has not expired is not "Valid": browsers show a warning. The page says "Self-signed" (same
    ///     word, same color). For wilco, Health makes it a warning with the same rule (<see cref="WilcoOrigin" />); for the nodes
    ///     and the PBS servers, the default certificate has no Health item: only this page reports it.
    /// </summary>
    public static bool IsSelfSignedWarning(CertificateOrigin origin, CertificateState state) => origin == CertificateOrigin.SelfSigned && state == CertificateState.Valid;

    /// <summary>Why a PBS is unreadable, from the HTTP code returned by the PBS (null: it was not reached).</summary>
    public static PbsReadFailure PbsFailure(int? proxmoxStatus, bool tls = false) => proxmoxStatus switch
    {
        null when tls => PbsReadFailure.Tls,
        403 => PbsReadFailure.Forbidden,
        401 => PbsReadFailure.TokenRefused,
        >= 500 => PbsReadFailure.ServerError,
        _ => PbsReadFailure.Transport
    };

    /// <summary>
    ///     Row of the web interface from the state it sent to the API (<see cref="WebCertificateStateDto" />): the same as on the Certificates page
    ///     (list_certificates has one). <paramref name="url" />: address of the application, otherwise "HTTPS".
    /// </summary>
    public static CertificateEntryDto WilcoEntry(WebCertificateStateDto state, string? url, int warningDays, int criticalDays, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        var days = DaysLeft(state.NotAfter, now);
        return new CertificateEntryDto
        {
            Group = CertificateGroup.Wilco, Name = Localization.AppIdentity.Name, Context = string.IsNullOrWhiteSpace(url) ? "HTTPS" : url,
            Origin = WilcoOrigin(state.Subject, state.Issuer), State = State(days, warningDays, criticalDays), DaysLeft = days, NotAfter = state.NotAfter,
            Subject = state.Subject, Issuer = state.Issuer, Fingerprint = state.Fingerprint
        };
    }

    /// <summary>Origin of wilco's certificate: self-signed when subject and issuer are identical (same rule as Health), whether generated or provided.</summary>
    public static CertificateOrigin WilcoOrigin(string subject, string issuer) =>
        WebCertificateRules.IsSelfSigned(subject, issuer) ? CertificateOrigin.SelfSigned : CertificateOrigin.Imported;

    public const string ErrorEmpty = "empty";
    public const string ErrorUnreadable = "unreadable";
    public const string ErrorKey = "key";
    public const string ErrorExpired = "expired";
    public const string ErrorNoKey = "nokey";
    public const string ErrorTooBig = "toobig";
    public const string ErrorWrite = "write";

    /// <summary>Expired or under <paramref name="criticalDays" /> days: expiring; under <paramref name="warningDays" />: to renew; otherwise valid.</summary>
    public static CertificateState State(int? daysLeft, int warningDays, int criticalDays) => daysLeft switch
    {
        null => CertificateState.Valid,
        { } d when d < Math.Min(criticalDays, warningDays) => CertificateState.Expiring,
        { } d when d < warningDays => CertificateState.Renew,
        _ => CertificateState.Valid
    };

    /// <summary>Expiry in words ("in 822 days", "today", "expired 3 days ago").</summary>
    public static string DaysText(int days) => days switch
    {
        0 => Localization.Text.T("aujourd'hui"),
        1 => Localization.Text.T("dans {0} jour", 1),
        > 1 => Localization.Text.T("dans {0} jours", days),
        -1 => Localization.Text.T("expiré depuis {0} jour", 1),
        _ => Localization.Text.T("expiré depuis {0} jours", -days)
    };

    /// <summary>Proxmox's subscription message (English) given in French when it is known (missing key); otherwise as is.</summary>
    public static string SubscriptionMessage(string message) =>
        message.Trim().TrimEnd('.').Equals("There is no subscription key", StringComparison.OrdinalIgnoreCase) ? Localization.Text.T("Aucune clé d'abonnement") : message;

    /// <summary>Name in a certificate as people write it: an IP address in its short form ("::1" and not "0:0:0:0:0:0:0:1"), a DNS name as is.</summary>
    public static string ShortName(string name) => System.Net.IPAddress.TryParse(name.Trim().Trim('[', ']'), out var ip) ? ip.ToString() : name;

    /// <summary>Whole days left (negative: expired).</summary>
    public static int DaysLeft(DateTimeOffset notAfter, DateTimeOffset now) => (int)Math.Floor((notAfter - now).TotalDays);

    /// <summary>Origin of a node certificate: ACME (domain configured and pveproxy-ssl.pem), imported (pveproxy-ssl.pem), self-signed.</summary>
    public static CertificateOrigin NodeOrigin(string? servedFile, bool acmeConfigured) =>
        servedFile == "pveproxy-ssl.pem" ? acmeConfigured ? CertificateOrigin.Acme : CertificateOrigin.Imported : CertificateOrigin.SelfSigned;

    /// <summary>PEM chain and PEM key: readable, the key matches the first certificate, not expired.</summary>
    public static CertificateCheck CheckPem(string? certificates, string? key, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(certificates) || string.IsNullOrWhiteSpace(key))
            return new(null, 0, null, null, null, ErrorEmpty);
        var count = PemBlock().Count(certificates);
        if (count == 0)
            return new(null, 0, null, null, null, ErrorUnreadable);
        try
        {
            using var leaf = X509Certificate2.CreateFromPem(certificates);
            try
            {
                using var withKey = X509Certificate2.CreateFromPem(certificates, key);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                return Describe(leaf, count, now, ErrorKey);
            }

            return Describe(leaf, count, now, null);
        }
        catch (CryptographicException)
        {
            return new(null, count, null, null, null, ErrorUnreadable);
        }
    }

    /// <summary>PFX (certificate, chain and key): readable with this password, contains its private key, not expired.</summary>
    public static CertificateCheck CheckPfx(byte[]? pfx, string? password, DateTimeOffset now)
    {
        if (pfx is not { Length: > 0 })
            return new(null, 0, null, null, null, ErrorEmpty);
        try
        {
            var all = X509CertificateLoader.LoadPkcs12Collection(pfx, password);
            try
            {
                var leaf = all.FirstOrDefault(c => c.HasPrivateKey);
                return leaf is null
                    ? new(all.Count > 0 ? all[0].Subject : null, all.Count, null, null, null, ErrorNoKey)
                    : Describe(leaf, all.Count, now, null);
            }
            finally
            {
                foreach (var certificate in all)
                    certificate.Dispose();
            }
        }
        catch (CryptographicException)
        {
            return new(null, 0, null, null, null, ErrorUnreadable);
        }
    }

    private static CertificateCheck Describe(X509Certificate2 leaf, int count, DateTimeOffset now, string? error)
    {
        var notAfter = new DateTimeOffset(leaf.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        var days = DaysLeft(notAfter, now);
        return new(leaf.GetNameInfo(X509NameType.SimpleName, false), count, notAfter, days, FormatFingerprint(leaf.GetCertHash(HashAlgorithmName.SHA256)),
            error ?? (days < 0 ? ErrorExpired : null));
    }

    /// <summary>Fingerprint in the format of Proxmox and browsers (uppercase hexadecimal separated by ":").</summary>
    public static string FormatFingerprint(byte[] hash) => string.Join(':', hash.Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>ACME request: email, domain (full DNS name), DNS plugin if there is a DNS challenge; null: correct.</summary>
    public static string? CheckAcme(AcmeActivationRequest? request)
    {
        if (request is null)
            return "request";
        if (!AccountName().IsMatch(request.Account ?? ""))
            return "account";
        if (!Email().IsMatch(request.Email ?? ""))
            return "email";
        if (!Domain().IsMatch(request.Domain ?? ""))
            return "domain";
        if (request.Dns && !PluginApi().IsMatch(request.DnsApi ?? ""))
            return "plugin";
        return null;
    }

    /// <summary>Let's Encrypt directory requested: the staging one (untrusted certificate) or the production one.</summary>
    public static string AcmeDirectory(bool staging) =>
        staging ? "https://acme-staging-v02.api.letsencrypt.org/directory" : "https://acme-v02.api.letsencrypt.org/directory";

    /// <summary>
    ///     Certificate from Let's Encrypt's staging directory: its issuer contains "(STAGING)" ("(STAGING) Pretend Pear X1"), not trusted
    ///     by browsers.
    /// </summary>
    /// <summary>
    ///     TLS box of the form of a datacenter or a PBS in "Pin the fingerprint" mode, after a test: a certificate trusted by
    ///     the container's authorities (Let's Encrypt or equivalent, renewed every 1 to 3 months) makes it offer "Verify" first,
    ///     pinning second; otherwise, only pinning (first test, no fingerprint) or replacement (different fingerprint).
    /// </summary>
    public static TlsPinAdvice PinAdvice(bool firstPin, bool publiclyTrusted) => (firstPin, publiclyTrusted) switch
    {
        (true, true) => TlsPinAdvice.VerifyThenPin,
        (true, false) => TlsPinAdvice.Pin,
        (false, true) => TlsPinAdvice.VerifyThenReplace,
        (false, false) => TlsPinAdvice.Replace
    };

    /// <summary>
    ///     Fingerprint presented instead of the pinned one (ACME renewal, Certificates): the presented one, normalized, if it differs,
    ///     null if it is the same or if nothing was read.
    /// </summary>
    public static string? ChangedFingerprint(string? pinned, string? presented) =>
        Validation.ProxmoxValidator.NormalizeFingerprint(presented) is { } shown && Validation.ProxmoxValidator.NormalizeFingerprint(pinned) is { } pin
                                                                                   && shown != pin
            ? shown
            : null;

    /// <summary>
    ///     "Accept the new fingerprint": only if the pinned one is still the one shown (<paramref name="shownOld" />), and if the datacenter
    ///     presents, re-read at the time of the action, exactly the confirmed fingerprint, different from the old one. Nothing else is adopted.
    /// </summary>
    public static bool CanAcceptFingerprint(string? pinned, string? shownOld, string? confirmed, string? observed)
    {
        var pin = Validation.ProxmoxValidator.NormalizeFingerprint(pinned);
        var next = Validation.ProxmoxValidator.NormalizeFingerprint(confirmed);
        return pin is not null && next is not null && Validation.RegexPatterns.Sha256Fingerprint().IsMatch(next)
               && pin == Validation.ProxmoxValidator.NormalizeFingerprint(shownOld) && next != pin
               && next == Validation.ProxmoxValidator.NormalizeFingerprint(observed);
    }

    /// <summary>The node serves the certificate whose fingerprint is pinned by its datacenter.</summary>
    public static bool ServesPin(string? pinned, string? served) =>
        Validation.ProxmoxValidator.NormalizeFingerprint(pinned) is { } pin && pin == Validation.ProxmoxValidator.NormalizeFingerprint(served);

    /// <summary>
    ///     Re-pinning after an import: only if the node was serving the pinned fingerprint and now presents exactly the
    ///     certificate wilco has just installed; any other fingerprint (unknown, old) is refused.
    /// </summary>
    public static bool ShouldRepin(string? pinned, string? servedBefore, string? posted, string? observedAfter) =>
        ServesPin(pinned, servedBefore) && Validation.ProxmoxValidator.NormalizeFingerprint(posted) is { } own
        && own == Validation.ProxmoxValidator.NormalizeFingerprint(observedAfter) && own != Validation.ProxmoxValidator.NormalizeFingerprint(pinned);

    /// <summary>
    ///     Re-pinning to attempt after an import: the node was serving the pinned fingerprint and the installed certificate has another one;
    ///     installing the same certificate again requires nothing.
    /// </summary>
    public static bool NeedsRepin(string? servedBefore, string? posted) =>
        Validation.ProxmoxValidator.NormalizeFingerprint(servedBefore) is { } before && Validation.ProxmoxValidator.NormalizeFingerprint(posted) is { } own
                                                                                      && own != before;

    public static bool IsStagingIssuer(string? issuer) => issuer is not null && issuer.Contains("(STAGING)", StringComparison.OrdinalIgnoreCase);

    /// <summary>Directory of an existing ACME account equal to the requested one (case and trailing "/" ignored); directory unreadable: accepted.</summary>
    public static bool SameAcmeDirectory(string? existing, string wanted) =>
        string.IsNullOrWhiteSpace(existing) || string.Equals(existing.Trim().TrimEnd('/'), wanted.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Variables of the DNS plugin: one "KEY=value" per line, empty lines ignored.</summary>
    public static string PluginData(string? data) =>
        string.Join('\n', (data ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l.Contains('=', StringComparison.Ordinal)));

    [GeneratedRegex("-----BEGIN CERTIFICATE-----")]
    private static partial Regex PemBlock();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\\z")]
    private static partial Regex AccountName();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+\z")]
    private static partial Regex Email();

    [GeneratedRegex(@"^(?=.{1,253}\z)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}\z")]
    private static partial Regex Domain();

    [GeneratedRegex("^[a-z0-9_]{2,40}\\z")]
    private static partial Regex PluginApi();

    /// <summary>Key of a row of the page (selection, Blazor @key).</summary>
    public static string RowKey(CertificateEntryDto entry) =>
        $"{entry.Group}/{entry.DatacenterId}/{entry.Node}/{entry.Ipmi}/{entry.Name}/{(entry.Group == CertificateGroup.Gatus ? entry.Context : "")}";

    /// <summary>Keys of the rows, each one unique: two identical rows get their rank as a suffix.</summary>
    public static IReadOnlyList<string> RowKeys(IReadOnlyList<CertificateEntryDto> entries)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var keys = new List<string>(entries.Count);
        foreach (var key in entries.Select(RowKey))
        {
            var count = seen.GetValueOrDefault(key);
            seen[key] = count + 1;
            keys.Add(count == 0 ? key : $"{key}#{count}");
        }

        return keys;
    }
}

/// <summary>PFX converted for Proxmox, which expects PEM: certificate chain and PKCS#8 private key.</summary>
public static class CertificatePem
{
    /// <summary>PEM chain and PEM key of a PFX; null if unreadable or without an RSA / ECDSA key.</summary>
    public static (string Certificates, string Key)? FromPfx(byte[] pfx, string? password)
    {
        try
        {
            var all = X509CertificateLoader.LoadPkcs12Collection(pfx, password, X509KeyStorageFlags.Exportable);
            var leaf = all.FirstOrDefault(c => c.HasPrivateKey);
            string? key = leaf?.GetRSAPrivateKey()?.ExportPkcs8PrivateKeyPem() ?? leaf?.GetECDsaPrivateKey()?.ExportPkcs8PrivateKeyPem();
            if (leaf is null || key is null)
                return null;
            var chain = string.Join('\n', new[] { leaf }.Concat(all.Where(c => !c.HasPrivateKey)).Select(c => c.ExportCertificatePem()));
            return (chain, key);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
