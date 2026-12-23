using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Application address (Settings › Security): validated here for the interface and the API, and chosen between the setting and the
///     PUBLIC_URL variable of the server (the setting wins; empty, the variable is the fallback).
/// </summary>
public static class PublicAddressRules
{
    /// <summary>Maximum length of the address.</summary>
    public const int MaxLength = 200;

    /// <summary>Path, on the application address, that says whether it really is this {app} (single-use challenge, relayed by the interface to the
    /// API).</summary>
    public const string ProbePath = "/health/instance";

    /// <summary>Value of "action" that opens the window on arrival at Settings › Security.</summary>
    public const string OpenAction = "public-address";

    /// <summary>Link that opens the window ("address not set" alerts: the button that sets it).</summary>
    public static string SettingsLink => "/settings?g=" + Settings.SettingGroups.Slug(Settings.SettingGroups.Security) + "&action=" + OpenAction;

    /// <summary>API endpoint that answers the challenge (relayed by the interface, without sign-in).</summary>
    public const string ApiProbePath = "/api/public-address/probe";

    /// <summary>Challenge parameter in the <see cref="ProbePath" /> address.</summary>
    public const string ProbeParameter = "probe";

    /// <summary>
    ///     Null if the address is suitable: empty (fallback on PUBLIC_URL), or absolute https address (http for localhost only), without
    ///     credentials, path (except "/"), query or fragment; otherwise the refusal message.
    /// </summary>
    public static string? Error(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > MaxLength || !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
            || uri.Host.Length == 0 || uri.UserInfo.Length > 0)
            return Messages.Error_PublicAddress_Absolute;
        if (uri.Scheme == "http" && !uri.IsLoopback)
            return Messages.Error_PublicAddress_Https;
        if (uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 || text.Contains('?', StringComparison.Ordinal)
            || text.Contains('#', StringComparison.Ordinal))
            return Messages.Error_PublicAddress_Path;
        return null;
    }

    /// <summary>Saved form: scheme, lowercase host and port, without trailing "/"; null if empty or refused.</summary>
    public static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) || Error(value) is not null ? null : new Uri(value.Trim()).GetLeftPart(UriPartial.Authority);

    /// <summary>Address in force: the setting if it is filled and valid, otherwise the server variable (as is), otherwise none.</summary>
    public static (string? Url, PublicAddressSource Source) Effective(string? setting, string? environment)
    {
        if (Normalize(setting) is { } saved)
            return (saved, PublicAddressSource.Setting);
        return string.IsNullOrWhiteSpace(environment) ? (null, PublicAddressSource.None) : (environment.Trim(), PublicAddressSource.Environment);
    }

    /// <summary>Host and port of an address (comparison of return addresses), null if unreadable.</summary>
    public static string? Authority(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Authority.ToLowerInvariant() : null;

    /// <summary>Same host and same port (the scheme and the trailing "/" do not count).</summary>
    public static bool SameHost(string? a, string? b) => Authority(a) is { } left && left == Authority(b);

    /// <summary>Challenge address on the application address.</summary>
    public static string ProbeUrl(string url, string nonce) =>
        url.TrimEnd('/') + ProbePath + "?" + ProbeParameter + "=" + Uri.EscapeDataString(nonce);

    /// <summary>Well-formed challenge: 32 hexadecimal characters (nothing else goes to the API).</summary>
    public static bool IsNonce(string? value) => value is { Length: 32 } && value.All(Uri.IsHexDigit);

    /// <summary>
    ///     Certificate presented at the address test: recognized by the system, or exactly the one this {app} serves (same SHA-256
    ///     fingerprint: only whoever holds its private key can present it), otherwise the reason for the refusal. Never accepted without one of the two.
    /// </summary>
    /// <param name="errors">Errors of the system validation.</param>
    /// <param name="chain">Chain flags (expiry, unknown authority).</param>
    /// <param name="presented">SHA-256 fingerprint of the presented certificate (null: no certificate).</param>
    /// <param name="own">SHA-256 fingerprint of the certificate served by the interface (null: unknown, or HTTPS done by a reverse proxy).</param>
    public static ProbeCertificate Certificate(SslPolicyErrors errors, X509ChainStatusFlags chain, string? presented, string? own)
    {
        if (errors == SslPolicyErrors.None)
            return ProbeCertificate.Trusted;
        if (presented is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
            return ProbeCertificate.Missing;
        if (own is { Length: > 0 } && string.Equals(Compact(presented), Compact(own), StringComparison.OrdinalIgnoreCase))
            return ProbeCertificate.Own;
        if (chain.HasFlag(X509ChainStatusFlags.NotTimeValid))
            return ProbeCertificate.Expired;
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors))
            return ProbeCertificate.Untrusted;
        return ProbeCertificate.NameMismatch;
    }

    /// <summary>Certificate accepted by the test: recognized by the system, or that of this {app}.</summary>
    public static bool Accepts(ProbeCertificate verdict) => verdict is ProbeCertificate.Trusted or ProbeCertificate.Own;

    /// <summary>Message of a refused certificate: what is wrong and how to fix it (null: certificate accepted).</summary>
    public static string? CertificateError(ProbeCertificate verdict, string url) => verdict switch
    {
        ProbeCertificate.NameMismatch => Text.F(Messages.Error_PublicAddress_CertName, Authority(url) ?? url),
        ProbeCertificate.Expired => Text.F(Messages.Error_PublicAddress_CertExpired, url),
        ProbeCertificate.Untrusted => Text.F(Messages.Error_PublicAddress_CertUntrusted, url),
        ProbeCertificate.Missing => Text.F(Messages.Error_PublicAddress_CertMissing, url),
        _ => null
    };

    private static string Compact(string fingerprint) => fingerprint.Replace(":", "", StringComparison.Ordinal).Trim();
}

/// <summary>Verdict on the certificate presented at the test of the application address.</summary>
public enum ProbeCertificate
{
    Trusted,
    Own,
    NameMismatch,
    Expired,
    Untrusted,
    Missing
}
