namespace Entities.Services;

/// <summary>
///     Security headers of every UI response. No page is displayed inside a frame of another site (clickjacking on "Arm", "Confirm"…);
///     no full CSP: Blazor Server needs its scripts, only the frame-ancestors directive, which does not depend on them. Page addresses
///     (datacenter, VM, search) are not sent to sites opened from the UI (Proxmox, Guacamole…), and browser sensors, useless here, are
///     turned off.
/// </summary>
public static class UiSecurityHeaders
{
    public static readonly IReadOnlyList<KeyValuePair<string, string>> All =
    [
        new("X-Frame-Options", "DENY"),
        new("Content-Security-Policy", "frame-ancestors 'none'"),
        new("X-Content-Type-Options", "nosniff"),
        new("Referrer-Policy", "same-origin"),
        new("Permissions-Policy", "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()")
    ];
}
