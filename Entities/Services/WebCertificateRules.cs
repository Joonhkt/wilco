using Entities.Models;

namespace Entities.Services;

/// <summary>What the UI certificate triggers in Health.</summary>
public enum WebCertificateFinding
{
    SelfSigned,
    ExpiresSoon,
    Expired
}

/// <summary>What the UI does with its certificate at each round: nothing, send it, or have the previous one forgotten.</summary>
public enum WebCertificateReport
{
    Wait,
    Send,
    Clear
}

/// <summary>Rule of the health point for the UI certificate (pure core, thresholds given by the caller).</summary>
public static class WebCertificateRules
{
    /// <summary>Issuer identical to subject: self-signed.</summary>
    public static bool IsSelfSigned(string subject, string issuer) =>
        string.Equals(subject?.Trim(), issuer?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     UI round: the state is sent when the fingerprint changes; when the UI no longer serves HTTPS (TLS proxy in front), the state
    ///     already kept by the API is erased once (otherwise the "self-signed" point would remain, then become critical at the old expiry).
    /// </summary>
    public static WebCertificateReport NextReport(bool servesHttps, WebCertificateStateDto? state, string? sentFingerprint, bool cleared) =>
        !servesHttps ? (cleared ? WebCertificateReport.Wait : WebCertificateReport.Clear)
        : state is null || state.Fingerprint == sentFingerprint ? WebCertificateReport.Wait
        : WebCertificateReport.Send;

    /// <summary>Whole days left (negative: expired).</summary>
    public static int DaysLeft(DateTimeOffset notAfter, DateTimeOffset now) => (int)Math.Floor((notAfter - now).TotalDays);

    /// <summary>
    ///     Points to raise: "self-signed" if so; "expiry approaching" under the warning threshold, "expired" once the date has passed.
    ///     No state received: nothing (the UI has not spoken yet).
    /// </summary>
    public static IReadOnlyList<WebCertificateFinding> Evaluate(WebCertificateStateDto? state, DateTimeOffset now, int warningDays)
    {
        if (state is null)
            return [];
        var findings = new List<WebCertificateFinding>();
        if (state.SelfSigned)
            findings.Add(WebCertificateFinding.SelfSigned);
        var days = DaysLeft(state.NotAfter, now);
        if (state.NotAfter <= now)
            findings.Add(WebCertificateFinding.Expired);
        else if (days < warningDays)
            findings.Add(WebCertificateFinding.ExpiresSoon);
        return findings;
    }
}
