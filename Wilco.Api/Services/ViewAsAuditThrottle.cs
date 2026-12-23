using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     "View as" traced once per person and per person viewed, per "securite.voir-comme.regroupement" window: starting through
///     the interface (<c>StartAsync</c>) opens the window, a read by the header alone (token included) opens one if there is none.
/// </summary>
public sealed class ViewAsAuditThrottle(ISettingsService settings, TimeProvider time)
{
    private readonly RefusalAuditGate _Gate = new();

    /// <summary>Should this "view as" read be audited? True for the first one of the window.</summary>
    public bool Admit(string callerId, string target) =>
        _Gate.Admit($"{callerId}|{target}", time.GetUtcNow(), TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(ApiTokenSettings.ViewAsGroupMinutes)))) is not null;
}
