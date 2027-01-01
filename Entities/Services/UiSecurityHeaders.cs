namespace Entities.Services;

/// <summary>
///     Security headers of every UI response. No page is displayed inside a frame of another site (clickjacking on "Arm", "Confirm"…),
///     and no page loads, runs or contacts anything outside wilco (<see cref="ContentPolicy" />). Page addresses (datacenter, VM, search)
///     are not sent to sites opened from the UI (Proxmox, Guacamole…), and browser sensors, useless here, are turned off.
/// </summary>
public static class UiSecurityHeaders
{
    /// <summary>
    ///     Everything comes from wilco itself. Scripts: files only, never written in a page (put them in <c>wwwroot/js</c>). Styles: also in
    ///     the page (theme, sizes computed for the charts). Images and fonts: also carried by the page (theme preview, screen of a VM).
    ///     No <c>form-action</c>: the sign-in form leads to the identity provider.
    /// </summary>
    public const string ContentPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; "
        + "connect-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'";

    public static readonly IReadOnlyList<KeyValuePair<string, string>> All =
    [
        new("X-Frame-Options", "DENY"),
        new("Content-Security-Policy", ContentPolicy),
        new("X-Content-Type-Options", "nosniff"),
        new("Referrer-Policy", "same-origin"),
        new("Permissions-Policy", "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()")
    ];
}
